using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

internal sealed class ListenerSignal
{
    public int ListenerGeneration;
    public int GroupGeneration;
    public bool IsPush;
    public int? Battery;
    public bool? Charging;
    public string Path = "";
    public string DeviceId = "";
}

// PDF 04 页（问题 02）：每个监听器显式拥有路径、连接代数、SafeFileHandle、取消令牌、
// 工作线程与退出信号。只有确认完成取消并取得重叠读结果后，工作线程才释放资源并退出。
internal sealed class DeviceListener
{
    public readonly string Path;
    public readonly int Generation;
    public readonly int GroupGeneration;
    public readonly HidInterfaceInfo Info;
    public readonly CancellationTokenSource Cancellation = new CancellationTokenSource();
    public Thread Worker;
    public SafeFileHandle Handle;
    public WaitHandle ExitSignal;

    internal IntPtr IoEvent;
    internal IntPtr OverlappedPtr;
    internal GCHandle PinnedBuffer;
    internal byte[] Buffer;
    internal IntPtr RawHandle = new IntPtr(-1);

    private readonly DeviceListenerManager manager;
    private string failureText = "";
    private Thread reaper;
    private int stopRequested;
    private int exited;
    private long startedAt;
    public volatile bool CleanupConfirmed;

    public bool StopRequested { get { return Volatile.Read(ref stopRequested) != 0; } }
    public bool IsExited { get { return Volatile.Read(ref exited) != 0; } }
    internal double StartedAtMs { get { return startedAt * 1000.0 / Stopwatch.Frequency; } }

    internal DeviceListener(DeviceListenerManager manager, HidInterfaceInfo info, int generation, int groupGeneration)
    {
        this.manager = manager;
        Info = info;
        Path = info.Path;
        Generation = generation;
        GroupGeneration = groupGeneration;
        ExitSignal = Cancellation.Token.WaitHandle;
    }

    public void RequestStop()
    {
        // 先立起停止标志，任何“检查后、进入 ReadFile 前”的窗口都会在下一行看到它，
        // 并且取消令牌句柄已置位，有限等待会立即醒来取消精确 OVERLAPPED。
        Interlocked.Exchange(ref stopRequested, 1);
        try { Cancellation.Cancel(); } catch (ObjectDisposedException) { }
    }

    internal void Start()
    {
        Worker = new Thread(WorkerMain);
        Worker.IsBackground = true;
        Worker.Name = "DeviceListener-" + Generation;
        startedAt = Stopwatch.GetTimestamp();
        // 由收尾线程 Join 后再从管理器移除：保证“线程已退出”先于“失去跟踪”，
        // 同时避免 UI 线程等待 Join。
        reaper = new Thread(delegate()
        {
            while (true) { try { Worker.Join(); break; } catch (ThreadInterruptedException) { } }
            manager.OnWorkerExited(this, failureText);
            try { Cancellation.Dispose(); } catch { }
        });
        reaper.IsBackground = true;
        reaper.Name = "DeviceListenerReaper-" + Generation;
        // Join on an unstarted thread throws. Never retire a listener before its first read.
        Worker.Start();
        reaper.Start();
    }

    private void WorkerMain()
    {
        string failure = "";
        try
        {
            RawHandle = Native.CreateFile(Path, Native.GENERIC_READ | Native.GENERIC_WRITE,
                Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING,
                Native.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (RawHandle == Native.INVALID_HANDLE_VALUE)
            {
                failure = "CreateFile failed: " + Marshal.GetLastWin32Error();
                return;
            }
            Handle = new SafeFileHandle(RawHandle, true);
            Buffer = new byte[Math.Max(1, (int)Info.InputLen)];
            PinnedBuffer = GCHandle.Alloc(Buffer, GCHandleType.Pinned);
            IoEvent = Native.CreateEvent(IntPtr.Zero, true, false, IntPtr.Zero);
            if (IoEvent == IntPtr.Zero) throw new InvalidOperationException("CreateEvent failed");
            OverlappedPtr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Native.OVERLAPPED)));
            ResetOverlapped();

            while (!StopRequested)
            {
                int got;
                ReadStatus status = ReadOnce(out got);
                if (status == ReadStatus.Stop || status == ReadStatus.Failed) break;
                if (status != ReadStatus.Ok || got <= 0) continue;
                if (StopRequested) break;
                ProcessFrame(got);
            }
        }
        catch (Exception ex)
        {
            failure = ex.ToString();
            AppLog.Error("listener_exception", "fingerprint", ex.GetType().FullName + "|" + Path,
                "listenerGeneration", Generation, "groupGeneration", GroupGeneration, "path", Path,
                "exceptionType", ex.GetType().FullName, "exceptionMessage", ex.Message,
                "exceptionRaw", ex.ToString(), "resources", ResourceCounts.Capture());
        }
        finally
        {
            // 到这里 ReadOnce 已返回，说明没有仍然挂起的重叠读，才允许释放固定缓冲区/OVERLAPPED/事件/句柄。
            try
            {
                if (IoEvent != IntPtr.Zero) Native.CloseHandle(IoEvent);
                if (PinnedBuffer.IsAllocated) PinnedBuffer.Free();
                if (OverlappedPtr != IntPtr.Zero) Marshal.FreeHGlobal(OverlappedPtr);
                if (Handle != null) Handle.Dispose();
                else if (RawHandle != Native.INVALID_HANDLE_VALUE) Native.CloseHandle(RawHandle);
                CleanupConfirmed = true;
            }
            catch (Exception ex)
            {
                failure = string.IsNullOrEmpty(failure) ? ex.ToString() : failure + Environment.NewLine + ex;
            }
            RawHandle = Native.INVALID_HANDLE_VALUE;
            Interlocked.Exchange(ref exited, 1);
            failureText = failure ?? "";
        }
    }

    private enum ReadStatus { Ok, Stop, Failed }

    private void ResetOverlapped()
    {
        var ov = new Native.OVERLAPPED();
        ov.hEvent = IoEvent;
        Marshal.StructureToPtr(ov, OverlappedPtr, false);
    }

    private ReadStatus ReadOnce(out int bytesRead)
    {
        bytesRead = 0;
        if (StopRequested) return ReadStatus.Stop;
        Array.Clear(Buffer, 0, Buffer.Length);
        Native.ResetEvent(IoEvent);
        ResetOverlapped();
        uint n;
        if (Native.ReadFile(RawHandle, PinnedBuffer.AddrOfPinnedObject(), (uint)Buffer.Length, out n, OverlappedPtr))
        {
            bytesRead = unchecked((int)n);
            return StopRequested ? ReadStatus.Stop : ReadStatus.Ok;
        }
        int err = Marshal.GetLastWin32Error();
        if (err != Native.ERROR_IO_PENDING) return ReadStatus.Failed;
        var waits = new IntPtr[] { IoEvent, ExitSignal.SafeWaitHandle.DangerousGetHandle() };
        while (true)
        {
            if (StopRequested) return CancelPendingAndWait();
            uint w = Native.WaitForMultipleObjects(2, waits, false, 200);
            if (w == Native.WAIT_OBJECT_0)
            {
                uint got;
                if (!Native.GetOverlappedResult(RawHandle, OverlappedPtr, out got, false)) return ReadStatus.Failed;
                bytesRead = unchecked((int)got);
                return StopRequested ? ReadStatus.Stop : ReadStatus.Ok;
            }
            if (w == Native.WAIT_OBJECT_0 + 1 || w == Native.WAIT_TIMEOUT) continue;
            return CancelPendingAndWait();
        }
    }

    private ReadStatus CancelPendingAndWait()
    {
        // 不调用 GetOverlappedResult(..., true) 无限等待。有限等待完成事件；未确认完成前不释放内存和句柄。
        while (true)
        {
            Native.CancelIoEx(RawHandle, OverlappedPtr);
            uint w = Native.WaitForSingleObject(IoEvent, 100);
            if (w == Native.WAIT_OBJECT_0)
            {
                uint ignored;
                Native.GetOverlappedResult(RawHandle, OverlappedPtr, out ignored, false);
                return ReadStatus.Stop;
            }
        }
    }

    // A7 V3 Ultra+ FF01 (captured on 2026-12-21). This subtype carries no percentage.
    internal static bool? DecodeChargeEdge(HidInterfaceInfo info, byte[] frame, int count)
    {
        if (info == null || info.Vid != 0x3837 || info.UsagePage != 0xFF01 ||
            frame == null || count < 22 || count > frame.Length ||
            frame[0] != 0x4D || frame[1] != 1 || frame[2] != 1 || frame[3] != 0x0D ||
            frame[4] != 0 || frame[5] != 6 || frame[9] != 2) return null;
        if (frame[20] == 1 && frame[21] == 9) return true;
        if (frame[20] == 0 && frame[21] == 8) return false;
        return null;
    }

    internal void ProcessFrame(int got)
    {
        // 每个分支按最后访问的下标校验实际收到长度 got，而不是缓冲容量 Buffer.Length。
        if (got <= 0) return;
        bool allZero = true;
        for (int k = 0; k < got; k++) if (Buffer[k] != 0) { allZero = false; break; }
        if (allZero) return;
        if (got < 6) return; // 需读取 [4]/[5] 识别命令
        if (Buffer[0] != 0x4D) return;
        if (Buffer[4] == 0x00 && Buffer[5] == 0x09) return; // 本程序查询的响应
        if (Buffer[4] == 0x00 && Buffer[5] == 0x06)
        {
            if (got < 20) return; // 0x0600 电量/充电推送最后访问 [19]
            if (Buffer[9] != 0)
            {
                bool? edge = DecodeChargeEdge(Info, Buffer, got);
                if (edge.HasValue) manager.Raise(this, true, null, edge);
                return;
            }
            int? batt = Buffer[11] >= 1 && Buffer[11] <= 100 ? (int?)Buffer[11] : null;
            bool? chg = null;
            if (Buffer[18] == 1 && Buffer[19] == 9) chg = true;
            else if (Buffer[18] == 0 && Buffer[19] == 8) chg = false;
            if (batt == null && chg == null)
            {
                // Zero can also be padding. Query the protocol before declaring offline.
                if (Buffer[11] == 0) manager.Raise(this, false, null, null);
                return;
            }
            manager.Raise(this, true, batt, chg);
            return;
        }
        manager.Raise(this, false, null, null);
    }
}

internal sealed class DeviceListenerManager
{
    private readonly object sync = new object();
    private readonly Action<ListenerSignal> signalHandler;
    private readonly List<DeviceListener> active = new List<DeviceListener>();
    private readonly List<DeviceListener> retiring = new List<DeviceListener>();
    private int nextListenerGeneration;
    private int groupGeneration;

    public DeviceListenerManager(Action<ListenerSignal> signalHandler)
    {
        this.signalHandler = signalHandler;
    }

    public int ActiveCount { get { lock (sync) return active.Count; } }
    public int RetiringCount { get { lock (sync) return retiring.Count; } }
    public int GroupGeneration { get { lock (sync) return groupGeneration; } }

    public List<DeviceListener> SnapshotActive()
    {
        lock (sync) return new List<DeviceListener>(active);
    }

    public bool IsActiveGeneration(int listenerGeneration)
    {
        lock (sync)
        {
            foreach (var l in active)
                if (l.Generation == listenerGeneration && !l.StopRequested) return true;
            return false;
        }
    }

    public bool Start(IEnumerable<HidInterfaceInfo> ifaces)
    {
        var wanted = new List<HidInterfaceInfo>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ifaces != null)
        {
            foreach (var d in ifaces)
                if (d != null && !string.IsNullOrEmpty(d.Path) && d.InputLen >= 20 && paths.Add(d.Path))
                    wanted.Add(d);
        }
        wanted = wanted.OrderBy(d => d.Path, StringComparer.Ordinal).ToList();
        var old = new List<DeviceListener>();
        var created = new List<DeviceListener>();
        int group;
        bool unchanged = false;
        lock (sync)
        {
            if (active.Count == wanted.Count && active.Count > 0)
            {
                bool same = true;
                var sortedActive = active.OrderBy(l => l.Path, StringComparer.Ordinal).ToList();
                for (int i = 0; i < sortedActive.Count; i++)
                    if (!string.Equals(sortedActive[i].Path, wanted[i].Path, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(sortedActive[i].Info.DeviceId, wanted[i].DeviceId, StringComparison.OrdinalIgnoreCase)) { same = false; break; }
                if (same) unchanged = true;
            }
            if (unchanged) return false;
            old.AddRange(active);
            retiring.AddRange(active);
            active.Clear();
            group = ++groupGeneration;
            foreach (var dev in wanted)
            {
                var l = new DeviceListener(this, dev, Interlocked.Increment(ref nextListenerGeneration), group);
                active.Add(l);
                created.Add(l);
            }
        }
        foreach (var l in old) l.RequestStop();
        AppLog.Write("listener_set_start", "groupGeneration", group, "oldCount", old.Count,
            "newCount", created.Count, "paths", created.Select(l => l.Path).ToArray());
        foreach (var l in created) l.Start();
        return true;
    }

    public void Stop()
    {
        var old = new List<DeviceListener>();
        int group;
        lock (sync)
        {
            group = ++groupGeneration;
            old.AddRange(active);
            retiring.AddRange(active);
            active.Clear();
        }
        foreach (var l in old) l.RequestStop();
        if (old.Count > 0)
            AppLog.Write("listener_set_stop", "groupGeneration", group, "stoppingCount", old.Count,
                "retiringCount", RetiringCount);
    }

    public bool StopPath(string path)
    {
        DeviceListener target = null;
        int group;
        lock (sync)
        {
            foreach (var l in active)
                if (string.Equals(l.Path, path, StringComparison.OrdinalIgnoreCase)) { target = l; break; }
            if (target == null) return false;
            group = ++groupGeneration;
            active.Remove(target);
            retiring.Add(target);
        }
        target.RequestStop();
        AppLog.Write("listener_stop_path", "groupGeneration", group, "listenerGeneration", target.Generation, "path", path);
        return true;
    }

    internal void Raise(DeviceListener source, bool push, int? battery, bool? charging)
    {
        ListenerSignal signal = null;
        lock (sync)
        {
            if (!active.Contains(source) || source.StopRequested) return;
            signal = new ListenerSignal();
            signal.ListenerGeneration = source.Generation;
            signal.GroupGeneration = source.GroupGeneration;
            signal.IsPush = push;
            signal.Battery = battery;
            signal.Charging = charging;
            signal.Path = source.Path;
            signal.DeviceId = source.Info.DeviceId ?? "";
        }
        try { if (signalHandler != null) signalHandler(signal); }
        catch (Exception ex)
        {
            AppLog.Error("listener_callback_exception", "fingerprint", ex.GetType().FullName,
                "exceptionType", ex.GetType().FullName, "exceptionMessage", ex.Message,
                "exceptionRaw", ex.ToString(), "resources", ResourceCounts.Capture());
        }
    }

    internal void OnWorkerExited(DeviceListener listener, string failure)
    {
        int remainingActive, remainingRetiring;
        lock (sync)
        {
            active.Remove(listener);
            retiring.Remove(listener);
            remainingActive = active.Count;
            remainingRetiring = retiring.Count;
        }
        double elapsedMs = 0;
        try { elapsedMs = Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency - listener.StartedAtMs; } catch { }
        AppLog.Write("listener_exit", "listenerGeneration", listener.Generation,
            "groupGeneration", listener.GroupGeneration, "path", listener.Path,
            "elapsedMs", (long)elapsedMs, "cleanupConfirmed", listener.CleanupConfirmed,
            "hasFailure", !string.IsNullOrEmpty(failure), "remainingActive", remainingActive,
            "remainingRetiring", remainingRetiring, "resources", ResourceCounts.Capture());
        if (!string.IsNullOrEmpty(failure))
            AppLog.Error("listener_exit_failure", "fingerprint", "listener|" + listener.Path,
                "listenerGeneration", listener.Generation, "path", listener.Path,
                "exceptionRaw", failure, "resources", ResourceCounts.Capture());
    }

    public bool WaitForAllExited(int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds <= timeoutMs)
        {
            lock (sync) if (active.Count == 0 && retiring.Count == 0) return true;
            Thread.Sleep(20);
        }
        lock (sync) return active.Count == 0 && retiring.Count == 0;
    }
}

internal static class ListenerSelection
{
    public static List<HidInterfaceInfo> ConfirmedStates(IEnumerable<DeviceState> states)
    {
        var wanted = new List<HidInterfaceInfo>();
        if (states == null) return wanted;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in states)
        {
            if (s == null || string.IsNullOrEmpty(s.DeviceId)) continue;
            if (s.Endpoints != null)
            {
                foreach (var ep in s.Endpoints)
                {
                    if (ep == null || string.IsNullOrEmpty(ep.Path) || ep.InputLen < 20 || !paths.Add(ep.Path)) continue;
                    var src = s.SourceInterface ?? new HidInterfaceInfo();
                    wanted.Add(new HidInterfaceInfo
                    {
                        Path = ep.Path, Product = s.Product, Vid = s.Vid, Pid = s.Pid,
                        InputLen = ep.InputLen, OutputLen = src.OutputLen, FeatureLen = src.FeatureLen,
                        UsagePage = src.UsagePage, DeviceId = s.DeviceId,
                        ContainerId = src.ContainerId, SerialNumber = src.SerialNumber
                    });
                }
            }
        }
        return wanted;
    }

    // 只有本次扫描成功确认可读电量的接口才进入监听；失败协议探测/只读接口不会被挂监听。
    public static List<HidInterfaceInfo> Confirmed(IEnumerable<BatteryResult> results)
    {
        var wanted = new List<HidInterfaceInfo>();
        if (results == null) return wanted;
        foreach (var r in results)
        {
            if (r == null || !r.Ok || string.IsNullOrEmpty(r.Path) || r.InputLen < 20) continue;
            var endpoints = new List<ListenerEndpoint>();
            if (r.Endpoints != null && r.Endpoints.Count > 0) endpoints.AddRange(r.Endpoints);
            else endpoints.Add(new ListenerEndpoint { Path = r.Path, InputLen = (ushort)Math.Min(65535, r.InputLen) });
            foreach (var ep in endpoints)
            {
                if (ep == null || string.IsNullOrEmpty(ep.Path) || ep.InputLen < 20) continue;
                wanted.Add(new HidInterfaceInfo
                {
                    Path = ep.Path, Product = r.Product, Vid = r.Vid, Pid = r.Pid,
                    InputLen = ep.InputLen, OutputLen = (ushort)Math.Min(65535, Math.Max(0, r.OutputLen)),
                    FeatureLen = (ushort)Math.Min(65535, Math.Max(0, r.FeatureLen)),
                    UsagePage = (ushort)Math.Min(65535, Math.Max(0, r.UsagePage)),
                    DeviceId = r.DeviceId, ContainerId = r.ContainerId, SerialNumber = r.SerialNumber
                });
            }
        }
        return wanted;
    }
}
