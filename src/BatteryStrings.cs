// 迈从鼠标电量查看器
// 协议逆向自 MCHOSE 官方网页驱动 (https://www.mchose.com.cn/#/connectDevice)
// 支持协议:
//   1) "E5" 族:  Feature Report 0x11, 命令 0x06 (设备信息, 含电量/充电状态/连接模式), 字节取反编码
//   2) "LC" 族:  Feature Report 0x06, 命令 0x87 (有线电量查询)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Timer = System.Windows.Forms.Timer;

internal static class Native
{
    [DllImport("hid.dll")]
    public static extern void HidD_GetHidGuid(out Guid guid);

    [StructLayout(LayoutKind.Sequential)]
    public struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [DllImport("hid.dll")]
    public static extern bool HidD_GetAttributes(IntPtr h, ref HIDD_ATTRIBUTES attr);

    [DllImport("hid.dll", CharSet = CharSet.Unicode)]
    public static extern bool HidD_GetProductString(IntPtr h, IntPtr buffer, int bufferLength);

    [DllImport("hid.dll", CharSet = CharSet.Unicode)]
    public static extern bool HidD_GetSerialNumberString(IntPtr h, IntPtr buffer, int bufferLength);

    [DllImport("hid.dll")]
    public static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr preparsed);

    [DllImport("hid.dll")]
    public static extern bool HidD_FreePreparsedData(IntPtr preparsed);

    [StructLayout(LayoutKind.Sequential)]
    public struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")]
    public static extern int HidP_GetCaps(IntPtr preparsed, ref HIDP_CAPS caps);

    [DllImport("hid.dll", SetLastError = true)]
    public static extern bool HidD_SetFeature(IntPtr h, byte[] buffer, int length);

    [DllImport("hid.dll", SetLastError = true)]
    public static extern bool HidD_GetFeature(IntPtr h, byte[] buffer, int length);

    [DllImport("hid.dll", SetLastError = true)]
    public static extern bool HidD_SetOutputReport(IntPtr h, byte[] buffer, int length);

    public const int DIGCF_PRESENT = 0x02;
    public const int DIGCF_DEVICEINTERFACE = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", SetLastError = true)]
    public static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, int flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    public static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData,
        ref Guid interfaceClassGuid, int memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData,
        int deviceInterfaceDetailDataSize, out int requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll")]
    public static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVINFO_DATA
    {
        public int cbSize;
        public Guid ClassGuid;
        public int DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDevicePropertyW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SetupDiGetDeviceProperty(IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData, ref DEVPROPKEY propertyKey, out uint propertyType,
        byte[] propertyBuffer, uint propertyBufferSize, out uint requiredSize, uint flags);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr CreateFile(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool WriteFile(IntPtr hFile, byte[] lpBuffer, uint nNumberOfBytesToWrite,
        out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool ReadFile(IntPtr hFile, [Out] byte[] lpBuffer, uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CancelIoEx(IntPtr hFile, IntPtr lpOverlapped);

    [DllImport("kernel32.dll")]
    public static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool AttachConsole(int dwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool DestroyIcon(IntPtr hIcon);

    // Overlapped 读: 让 ReadFile 带超时, 而不是每次读都新建一个线程(那会泄漏线程和内核事件句柄)
    [StructLayout(LayoutKind.Sequential)]
    public struct OVERLAPPED
    {
        public IntPtr Internal;
        public IntPtr InternalHigh;
        public int Offset;
        public int OffsetHigh;
        public IntPtr hEvent;
    }

    public const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    public const int ERROR_IO_PENDING = 997;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr CreateEvent(IntPtr attrs, bool manualReset, bool initialState, IntPtr name);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForSingleObject(IntPtr h, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForMultipleObjects(uint count, IntPtr[] handles, bool waitAll, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool ResetEvent(IntPtr hEvent);

    public const uint WAIT_OBJECT_0 = 0;
    public const uint WAIT_TIMEOUT = 0x102;

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetOverlappedResult(IntPtr h, IntPtr overlapped, out uint transferred, bool wait);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool ReadFile(IntPtr hFile, IntPtr buffer, uint numberOfBytesToRead,
        out uint numberOfBytesRead, IntPtr overlapped);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DEV_BROADCAST_DEVICEINTERFACE
    {
        public int dbcc_size;
        public int dbcc_devicetype;
        public int dbcc_reserved;
        public Guid dbcc_classguid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 1)]
        public string dbcc_name;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr RegisterDeviceNotification(IntPtr hRecipient,
        ref DEV_BROADCAST_DEVICEINTERFACE notificationFilter, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterDeviceNotification(IntPtr handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern int RegisterWindowMessage(string message);

    public const int WM_DEVICECHANGE = 0x0219;
    public const int DBT_DEVNODES_CHANGED = 0x0007;
    public const int DBT_DEVICEARRIVAL = 0x8000;
    public const int DBT_DEVICEQUERYREMOVE = 0x8001;
    public const int DBT_DEVICEREMOVEPENDING = 0x8003;
    public const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
    public const int DBT_DEVTYP_DEVICEINTERFACE = 0x0005;

    public const uint GENERIC_READ = 0x80000000;
    public const uint GENERIC_WRITE = 0x40000000;
    public const uint FILE_SHARE_READ = 0x01;
    public const uint FILE_SHARE_WRITE = 0x02;
    public const uint OPEN_EXISTING = 3;
    public static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);
}

internal class HidInterfaceInfo
{
    public string Path;
    public ushort Vid;
    public ushort Pid;
    public string Product = "";
    public ushort Usage;
    public ushort UsagePage;
    public ushort FeatureLen;
    public ushort InputLen;
    public ushort OutputLen;
    public string DeviceId = "";
    public string ContainerId = "";
    public string SerialNumber = "";

    // 物理设备身份优先级：容器 ID > 有意义的序列号 > 经验证的接口路径。
    // 后两者都带厂商/产品号，避免不同型号仅凭同一字符串碰撞。
    public string ResolveDeviceId()
    {
        if (!string.IsNullOrEmpty(DeviceId)) return DeviceId;
        if (!string.IsNullOrEmpty(ContainerId)) return "container:" + ContainerId.ToLowerInvariant();
        if (IsReliableSerial(SerialNumber))
            return "serial:" + Vid.ToString("X4") + ":" + Pid.ToString("X4") + ":" + SerialNumber;
        return "path:" + (Path ?? "").ToLowerInvariant();
    }

    private static bool IsReliableSerial(string serial)
    {
        if (string.IsNullOrEmpty(serial) || serial.Length < 4) return false;
        if (serial == "0123456789") return false; // 许多 HID 固件复用的占位值，不能作为物理身份
        bool allSame = true;
        for (int i = 1; i < serial.Length; i++) if (serial[i] != serial[0]) { allSame = false; break; }
        return !allSame;
    }
}

internal class ListenerEndpoint
{
    public string Path = "";
    public ushort InputLen;
}

internal class BatteryResult
{
    public bool Ok;
    public string Protocol = "";
    public string Product = "";
    public ushort Vid;
    public ushort Pid;          // 设备回报里的 PID (无线时为鼠标本身)
    public int Battery = -1;    // 0-100, -1 未知
    public int ChargeStatus;    // 原始值
    public bool Full;
    public int ConnectMode = -1; // E5: 0=有线 1=2.4G (2=蓝牙?)
    public bool MouseOffline;    // 接收器在线但鼠标未连接
    public uint FwRaw;
    public string Error = "";
    public string ExceptionType = "";
    public string ExceptionRaw = ""; // 设备查询捕获到的异常原文，供 JSONL 诊断记录使用
    public string DeviceLabel = "";
    public string Path = "";     // 可用的 HID 接口路径
    public int InputLen = 64;    // 输入报告长度
    public int OutputLen = 64;
    public int FeatureLen = 64;
    public int UsagePage = 0xFF00;
    public string DeviceId = "";
    public string ContainerId = "";
    public string SerialNumber = "";
    public List<ListenerEndpoint> Endpoints = new List<ListenerEndpoint>(); // 确认可读电量的监听接口
}

internal static class Mchose
{
    // MCHOSE 相关 VID: 0x3837=14391(主), 0x41E4=16868(部分设备)
    public static readonly ushort[] VendorIds = { 0x3837, 0x41E4 };

    private static string QueryContainerId(IntPtr set, IntPtr devInfoPtr)
    {
        try
        {
            if (set == IntPtr.Zero || set == Native.INVALID_HANDLE_VALUE || devInfoPtr == IntPtr.Zero) return "";
            var devInfo = (Native.SP_DEVINFO_DATA)Marshal.PtrToStructure(devInfoPtr, typeof(Native.SP_DEVINFO_DATA));
            var key = new Native.DEVPROPKEY();
            key.fmtid = new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c");
            key.pid = 2; // DEVPKEY_Device_ContainerId
            byte[] buffer = new byte[16];
            uint type, required;
            if (!Native.SetupDiGetDeviceProperty(set, ref devInfo, ref key, out type, buffer,
                (uint)buffer.Length, out required, 0)) return "";
            if (type != 13 || required < 16) return "";
            var guid = new Guid(buffer);
            return guid == Guid.Empty ? "" : guid.ToString("N");
        }
        catch { return ""; }
    }

    public static List<HidInterfaceInfo> Enumerate()
    {
        var list = new List<HidInterfaceInfo>();
        Guid hidGuid;
        Native.HidD_GetHidGuid(out hidGuid);
        IntPtr set = Native.SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero,
            Native.DIGCF_PRESENT | Native.DIGCF_DEVICEINTERFACE);
        if (set == Native.INVALID_HANDLE_VALUE) return list;
        try
        {
            var ifData = new Native.SP_DEVICE_INTERFACE_DATA();
            ifData.cbSize = Marshal.SizeOf(typeof(Native.SP_DEVICE_INTERFACE_DATA));
            for (int i = 0; ; i++)
            {
                if (!Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref ifData)) break;
                int req;
                Native.SetupDiGetDeviceInterfaceDetail(set, ref ifData, IntPtr.Zero, 0, out req, IntPtr.Zero);
                if (req <= 0) continue;
                IntPtr detail = Marshal.AllocHGlobal(req);
                IntPtr devInfoPtr = IntPtr.Zero;
                try
                {
                    var devInfo = new Native.SP_DEVINFO_DATA();
                    devInfo.cbSize = Marshal.SizeOf(typeof(Native.SP_DEVINFO_DATA));
                    devInfoPtr = Marshal.AllocHGlobal(devInfo.cbSize);
                    Marshal.StructureToPtr(devInfo, devInfoPtr, false);
                    // SP_DEVICE_INTERFACE_DETAIL_DATA cbSize: 8 (x64) / 6 (x86, Unicode)
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!Native.SetupDiGetDeviceInterfaceDetail(set, ref ifData, detail, req, out req, devInfoPtr))
                        continue;
                    string path = Marshal.PtrToStringUni(detail + 4);
                    if (string.IsNullOrEmpty(path)) continue;
                    string containerId = QueryContainerId(set, devInfoPtr);

                    IntPtr h = Native.CreateFile(path, Native.GENERIC_READ | Native.GENERIC_WRITE,
                        Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
                    if (h == Native.INVALID_HANDLE_VALUE)
                    {
                        // 部分接口只能只读打开
                        h = Native.CreateFile(path, 0, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
                            IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
                        if (h == Native.INVALID_HANDLE_VALUE) continue;
                        Native.CloseHandle(h);
                        continue; // 无法读写打开, 跳过
                    }
                    try
                    {
                        var attr = new Native.HIDD_ATTRIBUTES();
                        attr.Size = Marshal.SizeOf(typeof(Native.HIDD_ATTRIBUTES));
                        if (!Native.HidD_GetAttributes(h, ref attr)) continue;
                        if (!VendorIds.Contains(attr.VendorID)) continue;

                        IntPtr pp;
                        if (!Native.HidD_GetPreparsedData(h, out pp)) continue;
                        var caps = new Native.HIDP_CAPS();
                        int st = Native.HidP_GetCaps(pp, ref caps);
                        Native.HidD_FreePreparsedData(pp);
                        if (st != 0x110000 /* HIDP_STATUS_SUCCESS */) continue;
                        if (caps.UsagePage < 0xFF00) continue; // 只看厂商自定义页

                        string product = "";
                        string serial = "";
                        IntPtr buf = Marshal.AllocHGlobal(512);
                        try
                        {
                            if (Native.HidD_GetProductString(h, buf, 256))
                                product = Marshal.PtrToStringUni(buf) ?? "";
                            if (Native.HidD_GetSerialNumberString(h, buf, 512))
                                serial = (Marshal.PtrToStringUni(buf) ?? "").Trim('\0', ' ');
                        }
                        finally { Marshal.FreeHGlobal(buf); }

                        var info = new HidInterfaceInfo
                        {
                            Path = path,
                            Vid = attr.VendorID,
                            Pid = attr.ProductID,
                            Product = product,
                            Usage = caps.Usage,
                            UsagePage = caps.UsagePage,
                            FeatureLen = caps.FeatureReportByteLength,
                            InputLen = caps.InputReportByteLength,
                            OutputLen = caps.OutputReportByteLength
                        };
                        info.ContainerId = containerId ?? "";
                        info.SerialNumber = serial ?? "";
                        info.DeviceId = info.ResolveDeviceId();
                        list.Add(info);
                    }
                    finally { Native.CloseHandle(h); }
                }
                finally
                {
                    if (devInfoPtr != IntPtr.Zero) Marshal.FreeHGlobal(devInfoPtr);
                    Marshal.FreeHGlobal(detail);
                }
            }
        }
        finally { Native.SetupDiDestroyDeviceInfoList(set); }
        return list;
    }

    private static IntPtr Open(string path)
    {
        return Native.CreateFile(path, Native.GENERIC_READ | Native.GENERIC_WRITE,
            Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
    }

    // 读取用的重叠(Overlapped)句柄: 控制命令仍走同步句柄, 只有收数据用异步读
    private static IntPtr OpenOverlapped(string path)
    {
        return Native.CreateFile(path, Native.GENERIC_READ | Native.GENERIC_WRITE,
            Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING,
            Native.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
    }

    // 新一代鼠标 (A5 V3 / A7 V3 / K7 V2 / K5 Ultra / R7 等, "MC" 协议):
    // 输出报告 reportId=0x4D: [4D 01 01 00 cmdLo cmdHi 00 00 xor] 64 字节
    // 输入报告: [4D 01 len cmdLo cmdHi biz seq payload...], deviceInfo(0x0900) 的
    // payload: vid(2) pid(2) ... [10]=connectStatus [11]=chargeStatus [12]=battery
    private static readonly ushort[] McWirelessPids = { 4116, 4120, 4124, 4118, 4125 };

    // PDF 03 页首轮试验值：普通读取 1–1.5 秒；设备忙重试 2 次；限制单设备整轮预算。
    public static int McReadTimeoutMs = 1200;
    public static int McDeviceBudgetMs = 3000;
    public static int McBusyMaxRetries = 2;

    // 带超时的读取: 用 Overlapped I/O + 事件等待实现。
    // 原实现每次 ReadFile 都 new 一个线程(以及一个完成事件), 线程/事件句柄要等 GC 回收,
    // 长期运行后句柄和内存只增不减 —— 这就是程序跑几小时后崩掉的根源之一。
    // 无论 ReadFile 立即返回还是以 ERROR_IO_PENDING 走异步完成，都回传实际传输字节数。
    // 调用者不得再用缓冲区容量代替设备真正写回的帧长度。
    internal static bool ReadWithTimeout(IntPtr h, byte[] buf, int ms, out int bytesRead)
    {
        bytesRead = 0;
        IntPtr ev = Native.CreateEvent(IntPtr.Zero, true, false, IntPtr.Zero);
        if (ev == IntPtr.Zero) return false;
        IntPtr ov = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Native.OVERLAPPED)));
        GCHandle pin = default(GCHandle);
        try
        {
            var o = new Native.OVERLAPPED();
            o.hEvent = ev;
            Marshal.StructureToPtr(o, ov, false);
            pin = GCHandle.Alloc(buf, GCHandleType.Pinned); // 异步 I/O 期间数组不能被 GC 移动
            uint n;
            if (Native.ReadFile(h, pin.AddrOfPinnedObject(), (uint)buf.Length, out n, ov))
            {
                bytesRead = unchecked((int)n);
                return true; // 立即完成
            }
            if (Marshal.GetLastWin32Error() != Native.ERROR_IO_PENDING) return false;
            if (Native.WaitForSingleObject(ev, (uint)ms) != 0)
            {
                Native.CancelIoEx(h, IntPtr.Zero);
                uint dummy;
                Native.GetOverlappedResult(h, ov, out dummy, true);
                return false;
            }
            bool ok = Native.GetOverlappedResult(h, ov, out n, false);
            if (ok) bytesRead = unchecked((int)n);
            return ok;
        }
        catch { return false; }
        finally
        {
            if (pin.IsAllocated) pin.Free();
            Marshal.FreeHGlobal(ov);
            Native.CloseHandle(ev);
        }
    }

    public static List<string> McDebug = new List<string>();
    public static List<HidInterfaceInfo> LastInterfaces = new List<HidInterfaceInfo>();

    private static string Hex(byte[] b, int n)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < Math.Min(n, b.Length); i++) sb.Append(b[i].ToString("X2") + " ");
        return sb.ToString().TrimEnd();
    }

    public static BatteryResult TryMc(HidInterfaceInfo dev)
    {
        var r = new BatteryResult { Protocol = "MC" };
        if (dev.OutputLen < 9) { r.Error = "输出报告长度不足: " + dev.OutputLen + "，至少需要 9"; return r; }
        if (dev.InputLen < 21) { r.Error = "输入报告长度不足: " + dev.InputLen + "，至少需要 21"; return r; }
        IntPtr h = Open(dev.Path);
        if (h == Native.INVALID_HANDLE_VALUE) { r.Error = "打开失败"; return r; }
        IntPtr hRead = OpenOverlapped(dev.Path);
        if (hRead == Native.INVALID_HANDLE_VALUE)
        {
            Native.CloseHandle(h);
            r.Error = "打开读取句柄失败";
            return r;
        }
        try
        {
            for (int attempt = 0; attempt <= McBusyMaxRetries; attempt++)
            {
                if (attempt > 0) System.Threading.Thread.Sleep(30);
                byte[] w = new byte[dev.OutputLen];
                w[0] = 0x4D; w[1] = 0x01; w[2] = 0x01; w[3] = 0x00;
                w[4] = 0x00; w[5] = 0x09; // commandId 0x0900 = deviceInfo
                byte x = 0;
                for (int i = 2; i <= 7; i++) x ^= w[i];
                w[8] = x;
                uint written;
                bool sent = Native.WriteFile(h, w, (uint)w.Length, out written, IntPtr.Zero);
                McDebug.Add("WriteFile -> " + sent + " (" + written + "/" + w.Length + "): " + Hex(w, 16));
                if (!sent)
                {
                    // 部分设备只接受控制通道 SET_REPORT
                    byte[] w2 = (byte[])w.Clone();
                    sent = Native.HidD_SetOutputReport(h, w2, w2.Length);
                    McDebug.Add("SetOutputReport -> " + sent);
                    if (!sent) { r.Error = "发送命令失败"; return r; }
                }

                var sw = System.Diagnostics.Stopwatch.StartNew();
                bool busy = false;
                while (sw.ElapsedMilliseconds < McDeviceBudgetMs)
                {
                    byte[] rb = new byte[dev.InputLen];
                    int bytesRead;
                    int remaining = (int)Math.Max(0, McDeviceBudgetMs - sw.ElapsedMilliseconds);
                    int waitMs = Math.Max(50, Math.Min(McReadTimeoutMs, remaining));
                    if (!ReadWithTimeout(hRead, rb, waitMs, out bytesRead))
                    { r.Error = "读取响应超时"; return r; }
                    McDebug.Add("RX(" + bytesRead + "): " + Hex(rb, Math.Min(bytesRead, 24)));
                    string parseError;
                    McFrameKind kind = ParseMcDeviceInfo(rb, bytesRead, r, out parseError);
                    if (kind == McFrameKind.Ignore) continue; // 其它上报, 继续等
                    if (kind == McFrameKind.Busy) { McDebug.Add("设备忙(0xFF), 重试"); busy = true; break; }
                    if (kind != McFrameKind.Valid) { r.Error = parseError; return r; }
                    return r;
                }
                if (!busy) { r.Error = "读取响应超时"; return r; }
                if (sw.ElapsedMilliseconds >= McDeviceBudgetMs - 30) break;
            }
            r.Error = "设备忙, 重试耗尽或设备预算耗尽";
            return r;
        }
        catch (Exception ex) { r.Error = ex.Message; r.ExceptionType = ex.GetType().FullName; r.ExceptionRaw = ex.ToString(); return r; }
        finally { Native.CloseHandle(hRead); Native.CloseHandle(h); }
    }

    internal enum McFrameKind { Valid, Ignore, Busy, Invalid }

    // MC deviceInfo 帧最后访问 payload[12]（绝对下标 20），所以只有实际收到至少
    // 21 字节时才允许解释任何协议字段。先验实际长度，再验报告 ID、命令、厂商与连接状态。
    internal static McFrameKind ParseMcDeviceInfo(byte[] report, int bytesRead, BatteryResult result, out string error)
    {
        error = null;
        int available = report == null ? 0 : Math.Min(bytesRead, report.Length);
        if (available < 21)
        {
            error = "MC 响应过短: 实际 " + Math.Max(0, available) + " 字节，至少需要 21 字节";
            return McFrameKind.Invalid;
        }
        if (report[0] != 0x4D || report[4] != 0x00 || report[5] != 0x09)
            return McFrameKind.Ignore;
        if (report[8] == 0xFF)
            return McFrameKind.Busy;

        ushort vid = (ushort)(report[8] | (report[9] << 8));
        ushort pid = (ushort)(report[10] | (report[11] << 8));
        if (!VendorIds.Contains(vid))
        {
            error = "响应 VID 不符: " + vid.ToString("X4");
            return McFrameKind.Invalid;
        }
        int connectStatus = report[18];
        result.Vid = vid;
        result.Pid = pid;
        result.ConnectMode = McWirelessPids.Contains(pid) ? 1 : 0;
        result.ChargeStatus = report[19];
        result.Battery = report[20];
        result.Full = result.ChargeStatus == 2;
        result.MouseOffline = result.Battery == 0 || result.Battery > 100 || connectStatus == 0;
        result.Ok = true;
        return McFrameKind.Valid;
    }

    // E5 族: sendFeatureReport(0x11, [~0x06, ~0x00 ...]) -> receiveFeatureReport(0x11)
    // 响应字节取反后: u16 vid, u16 pid, u32 fw, 1字节连接, u8 battery, u8 chargeStatus
    internal static BatteryResult DecodeE5(byte[] rb, BatteryResult r)
    {
        if (rb == null || rb.Length < 13 || rb[0] != 0x11) { r.Error = "报告长度或 ID 异常"; return r; }
        if (rb[1] != 0xF9) { r.Error = "响应命令字不匹配"; return r; }

        byte[] p = new byte[rb.Length - 2];
        for (int i = 0; i < p.Length; i++) p[i] = (byte)(rb[2 + i] ^ 0xFF);

        ushort vid = (ushort)(p[0] | (p[1] << 8));
        ushort pid = (ushort)(p[2] | (p[3] << 8));
        if (!VendorIds.Contains(vid)) { r.Error = "响应 VID 不符: " + vid.ToString("X4"); return r; }

        r.Vid = vid;
        r.Pid = pid;
        r.FwRaw = (uint)(p[4] | (p[5] << 8) | (p[6] << 16) | (p[7] << 24));
        r.ConnectMode = (p[8] >> 5) & 0x7;
        r.Battery = p[9];
        r.ChargeStatus = p[10];
        r.Full = r.ChargeStatus == 2;
        if (pid == 0 || r.Battery == 0 || r.Battery > 100) r.MouseOffline = true;
        r.Ok = true;
        return r;
    }

    public static BatteryResult TryE5(HidInterfaceInfo dev)
    {
        var r = new BatteryResult { Protocol = "E5" };
        if (dev.FeatureLen < 21) { r.Error = "feature 长度不足"; return r; }
        IntPtr h = Open(dev.Path);
        if (h == Native.INVALID_HANDLE_VALUE) { r.Error = "打开失败"; return r; }
        try
        {
            byte[] w = new byte[dev.FeatureLen];
            for (int i = 0; i < w.Length; i++) w[i] = 0xFF;
            w[0] = 0x11;      // reportId
            w[1] = 0xF9;      // ~0x06
            if (!Native.HidD_SetFeature(h, w, w.Length)) { r.Error = "SetFeature 失败"; return r; }

            byte[] rb = new byte[dev.FeatureLen];
            rb[0] = 0x11;
            if (!Native.HidD_GetFeature(h, rb, rb.Length)) { r.Error = "GetFeature 失败"; return r; }
            return DecodeE5(rb, r);
        }
        catch (Exception ex) { r.Error = ex.Message; r.ExceptionType = ex.GetType().FullName; r.ExceptionRaw = ex.ToString(); return r; }
        finally { Native.CloseHandle(h); }
    }

    // LC 族有线: sendFeatureReport(0x06, [0x87,00,00,01,00,02,00, 0...]) -> receiveFeatureReport(0x06)
    // 响应: [0]=06 [1]=87 ... [8]=battery [9]= full(高4位)|charge(低4位)
    internal static BatteryResult DecodeLc(byte[] rb, BatteryResult r, HidInterfaceInfo dev)
    {
        if (rb == null || rb.Length < 10 || rb[0] != 0x06) { r.Error = "报告长度或 ID 异常"; return r; }
        if (rb[1] != 0x87) { r.Error = "响应命令字不匹配"; return r; }

        r.Battery = rb[8];
        r.Full = (rb[9] >> 4) != 0;
        r.ChargeStatus = rb[9] & 0xF;
        r.ConnectMode = 0;
        r.Vid = dev.Vid;
        r.Pid = dev.Pid;
        if (r.Battery > 100) { r.Error = "电量值异常"; return r; }
        r.Ok = true;
        return r;
    }

    public static BatteryResult TryLcWired(HidInterfaceInfo dev)
    {
        var r = new BatteryResult { Protocol = "LC" };
        if (dev.FeatureLen < 520) { r.Error = "feature 长度不足"; return r; }
        IntPtr h = Open(dev.Path);
        if (h == Native.INVALID_HANDLE_VALUE) { r.Error = "打开失败"; return r; }
        try
        {
            byte[] w = new byte[dev.FeatureLen];
            w[0] = 0x06; w[1] = 0x87; w[4] = 0x01; w[6] = 0x02;
            if (!Native.HidD_SetFeature(h, w, w.Length)) { r.Error = "SetFeature 失败"; return r; }

            byte[] rb = new byte[dev.FeatureLen];
            rb[0] = 0x06;
            if (!Native.HidD_GetFeature(h, rb, rb.Length)) { r.Error = "GetFeature 失败"; return r; }
            return DecodeLc(rb, r, dev);
        }
        catch (Exception ex) { r.Error = ex.Message; r.ExceptionType = ex.GetType().FullName; r.ExceptionRaw = ex.ToString(); return r; }
        finally { Native.CloseHandle(h); }
    }

    // 抓包模式: 监听所有迈从接口的输入报告, 记录到日志
    public static void Sniff(int secs, Action<string> log)
    {
        var ifaces = Enumerate();
        var handles = new List<IntPtr>();
        var lck = new object();
        var stop = DateTime.Now.AddSeconds(secs);
        foreach (var dev in ifaces)
        {
            if (dev.InputLen < 9) continue;
            var th = new System.Threading.Thread(() =>
            {
                IntPtr h = Open(dev.Path);
                if (h == Native.INVALID_HANDLE_VALUE) return;
                lock (lck) handles.Add(h);
                try
                {
                    while (DateTime.Now < stop)
                    {
                        byte[] buf = new byte[dev.InputLen];
                        uint n;
                        if (!Native.ReadFile(h, buf, (uint)buf.Length, out n, IntPtr.Zero)) break;
                        var sb = new StringBuilder();
                        sb.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ')
                          .Append(dev.Product).Append('/').Append(dev.UsagePage.ToString("X4")).Append(": ");
                        for (int i = 0; i < buf.Length; i++) sb.Append(buf[i].ToString("X2"));
                        log(sb.ToString());
                    }
                }
                catch { }
                finally { Native.CloseHandle(h); }
            });
            th.IsBackground = true;
            th.Start();
        }
        System.Threading.Thread.Sleep(secs * 1000);
        lock (lck) foreach (var h in handles) Native.CancelIoEx(h, IntPtr.Zero);
        System.Threading.Thread.Sleep(800);
    }

    private static int scanSequence;
    public static int LastScanId { get { return Volatile.Read(ref scanSequence); } }
    public static int LastExceptions = 0;
    public static List<string> LastDeviceExceptions = new List<string>();
    public static List<BatteryResult> LastAttempts = new List<BatteryResult>();

    public static List<BatteryResult> Scan(out List<string> debug)
    {
        return Scan(out debug, "direct");
    }

    public static List<BatteryResult> Scan(out List<string> debug, string trigger)
    {
        return ScanCore(out debug, trigger, Enumerate);
    }

    // 枚举器可注入，测试可让它在 begin 后抛异常，验证原始异常文本与资源计数确实落盘。
    internal static List<BatteryResult> ScanCore(out List<string> debug, string trigger,
        Func<List<HidInterfaceInfo>> enumerator)
    {
        int id = Interlocked.Increment(ref scanSequence);
        return ScanCoreWithId(out debug, trigger, enumerator, id, true);
    }

    // 辅助扫描进程使用调用方分配的扫描编号；不重复写 app/error 日志，由父进程统一记账。
    internal static List<BatteryResult> ScanCoreForWorker(out List<string> debug, string trigger,
        Func<List<HidInterfaceInfo>> enumerator, int scanId)
    {
        Volatile.Write(ref scanSequence, scanId);
        return ScanCoreWithId(out debug, trigger, enumerator, scanId, false);
    }

    private static List<BatteryResult> ScanCoreWithId(out List<string> debug, string trigger,
        Func<List<HidInterfaceInfo>> enumerator, int scanId, bool emitLog)
    {
        debug = new List<string>();
        LastExceptions = 0;
        LastAttempts = new List<BatteryResult>();
        if (string.IsNullOrEmpty(trigger)) trigger = "direct";
        var resourcesBefore = ResourceCounts.Capture();
        var sw = Stopwatch.StartNew();
        var exceptions = new List<string>();
        int exceptionCount = 0;
        if (emitLog)
            AppLog.Write("scan_start", "scanId", scanId, "trigger", trigger,
                "pid", DiagNative.GetCurrentProcessId(), "resources", resourcesBefore);
        string outcome = "error";
        List<BatteryResult> results = null;
        var attempts = new List<BatteryResult>();
        try
        {
            McDebug.Clear();
            results = new List<BatteryResult>();
            var ifaces = enumerator();
            debug.Add("发现迈从 HID 接口 " + ifaces.Count + " 个");
            // 底座(MagDock)没有电池且查询必超时, 直接跳过, 避免每次扫描白等 3 秒
            if (ifaces.Any(d => d.Product != null && d.Product.IndexOf("dock", StringComparison.OrdinalIgnoreCase) < 0))
                ifaces = ifaces.Where(d => d.Product == null || d.Product.IndexOf("dock", StringComparison.OrdinalIgnoreCase) < 0).ToList();
            var seenDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dev in ifaces)
            {
                string key = dev.Vid.ToString("X4") + ":" + dev.Pid.ToString("X4") + ":" + dev.Product;
                string deviceId = dev.ResolveDeviceId();
                debug.Add(string.Format("  {0} VID={1:X4} PID={2:X4} UsagePage={3:X4} In={4} Out={5} Feature={6} DeviceId={7}",
                    string.IsNullOrEmpty(dev.Product) ? "(无名称)" : dev.Product,
                    dev.Vid, dev.Pid, dev.UsagePage, dev.InputLen, dev.OutputLen, dev.FeatureLen, deviceId));
                if (seenDevices.Contains(deviceId)) continue; // 同一物理设备已读成功，不把它的另一个接口当成第二只鼠标
                BatteryResult r = TryMc(dev);
                string err = "MC:" + r.Error;
                if (!r.Ok && !string.IsNullOrEmpty(r.ExceptionRaw))
                {
                    exceptions.Add("MC:" + r.ExceptionRaw);
                    exceptionCount++;
                    if (emitLog) RecordDeviceException(scanId, key, r);
                }
                if (!r.Ok) { r = TryE5(dev); err += " | E5:" + r.Error; }
                if (!r.Ok && !string.IsNullOrEmpty(r.ExceptionRaw))
                {
                    exceptions.Add("E5:" + r.ExceptionRaw);
                    exceptionCount++;
                    if (emitLog) RecordDeviceException(scanId, key, r);
                }
                if (!r.Ok) { r = TryLcWired(dev); err += " | LC:" + r.Error; }
                if (!r.Ok && !string.IsNullOrEmpty(r.ExceptionRaw))
                {
                    exceptions.Add("LC:" + r.ExceptionRaw);
                    exceptionCount++;
                    if (emitLog) RecordDeviceException(scanId, key, r);
                }
                if (r.Ok)
                {
                    FillDeviceMetadata(r, dev, key);
                    results.Add(r);
                    seenDevices.Add(deviceId);
                }
                else
                {
                    // 失败尝试也必须保留物理身份和接口信息：部分扫描要靠它标“读取错误”，
                    // 不能把原来存在的设备误当作消失。
                    FillDeviceMetadata(r, dev, key);
                    debug.Add("    -> 查询未成功: " + err);
                }
                attempts.Add(r);
            }
            LastInterfaces = ifaces;
            LastAttempts = attempts;
            outcome = results.Count > 0 ? "ok" : "empty";
            return results;
        }
        catch (Exception ex)
        {
            exceptions.Add(ex.ToString());
            exceptionCount++;
            // 原始异常必须原样（含堆栈）记录；是否继续抛由调用者决定。
            outcome = "error";
            if (emitLog)
                AppLog.Error("scan_exception", "fingerprint", ex.GetType().FullName + "|" + trigger,
                    "scanId", scanId, "trigger", trigger, "exceptionType", ex.GetType().FullName,
                    "exceptionMessage", ex.Message, "exceptionRaw", ex.ToString(),
                    "resources", ResourceCounts.Capture());
            throw;
        }
        finally
        {
            sw.Stop();
            LastExceptions = exceptionCount;
            LastDeviceExceptions = new List<string>(exceptions);
            LastAttempts = attempts;
            var resourcesAfter = ResourceCounts.Capture();
            var devices = new List<Dictionary<string, object>>();
            if (results != null)
            {
                foreach (var r in results)
                {
                    var d = new Dictionary<string, object>();
                    d["deviceId"] = r.DeviceId;
                    d["protocol"] = r.Protocol;
                    d["battery"] = r.Battery;
                    d["chargeStatus"] = r.ChargeStatus;
                    d["full"] = r.Full;
                    d["offline"] = r.MouseOffline;
                    d["vid"] = r.Vid;
                    d["pid"] = r.Pid;
                    devices.Add(d);
                }
            }
            var fields = new List<object>
            {
                "scanId", scanId, "trigger", trigger,
                "elapsedMs", sw.ElapsedMilliseconds, "outcome", outcome,
                "resultCount", results == null ? 0 : results.Count,
                "interfaceCount", LastInterfaces == null ? 0 : LastInterfaces.Count,
                "exceptionCount", exceptionCount, "devices", devices,
                "resources", resourcesAfter, "logFailedWrites", AppLog.FailedWrites
            };
            // PDF 05 页：十六进制收发明细默认关闭，仅在显式诊断环境变量下写入 app.log。
            if (Environment.GetEnvironmentVariable("BATTERYSTRINGS_DEBUG_HEX") == "1")
            {
                fields.Add("debug");
                fields.Add(debug);
                fields.Add("mcDebug");
                fields.Add(McDebug);
            }
            if (emitLog) AppLog.Write("scan_end", fields.ToArray());
        }
    }

    private static void RecordDeviceException(int scanId, string deviceKey, BatteryResult r)
    {
        AppLog.Error("device_exception", "fingerprint", (r.ExceptionType ?? "Exception") + "|" + r.Path,
            "scanId", scanId, "device", deviceKey, "protocol", r.Protocol,
            "exceptionType", r.ExceptionType, "exceptionMessage", r.Error,
            "exceptionRaw", r.ExceptionRaw, "resources", ResourceCounts.Capture());
    }

    internal static void FillDeviceMetadata(BatteryResult r, HidInterfaceInfo dev, string label)
    {
        r.DeviceId = dev.ResolveDeviceId();
        r.ContainerId = dev.ContainerId ?? "";
        r.SerialNumber = dev.SerialNumber ?? "";
        r.Product = dev.Product ?? "";
        r.DeviceLabel = label ?? "";
        r.Path = dev.Path ?? "";
        r.InputLen = dev.InputLen;
        r.OutputLen = dev.OutputLen;
        r.FeatureLen = dev.FeatureLen;
        r.UsagePage = dev.UsagePage;
        if (r.Endpoints == null) r.Endpoints = new List<ListenerEndpoint>();
        if (r.Ok)
        {
            bool exists = false;
            foreach (var ep in r.Endpoints)
                if (string.Equals(ep.Path, dev.Path, StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
            if (!exists) r.Endpoints.Add(new ListenerEndpoint { Path = dev.Path, InputLen = dev.InputLen });
        }
    }
}

internal class BufferedPanel : Panel
{
    public BufferedPanel() { DoubleBuffered = true; }
}

internal sealed class DeviceChoice
{
    public string DeviceId = "";
    public string Label = "";
    public override string ToString() { return Label; }
}

internal class MainForm : Form
{
    private static Color BgColor { get { return Theme.Bg; } }
    private static Color CardColor { get { return Theme.Card; } }
    private static Color TxtMain { get { return Theme.TextMain; } }
    private static Color TxtSub { get { return Theme.TextSub; } }
    private static Color Accent { get { return Theme.Accent; } }

    private readonly Timer animation = new Timer { Interval = 16 };
    private readonly Stopwatch animationClock = new Stopwatch();
    private int animationStart = -1, shownPercent = -1;
    private int trayStatus;
    private bool exitRequested;
    private bool resident;
    private readonly Button btnDetails = new Button();
    private readonly ToolTip tips = new ToolTip();
    private readonly ToolStripMenuItem startupItem = new ToolStripMenuItem("开机自启");
    private readonly ToolStripMenuItem residentItem = new ToolStripMenuItem("常驻托盘");
    private readonly Label lblDeviceName = new Label();
    private readonly Label lblDeviceSub = new Label();
    private readonly BufferedPanel batteryPanel = new BufferedPanel();
    private readonly Label lblStatus = new Label();
    private readonly Label lblDetail = new Label();
    private readonly Button btnRefresh = new Button();
    private readonly CheckBox chkAuto = new CheckBox();
    private readonly ComboBox cboDevice = new ComboBox();
    private readonly NotifyIcon tray = new NotifyIcon();
    private readonly ChargeProbe chargeProbe = new ChargeProbe();
    private bool targetedChange;
    private readonly DeviceRegistry registry = new DeviceRegistry();
    private readonly AppSettingsStore settingsStore;
    private readonly AppSettings settings;
    private readonly BatteryNotificationManager notificationManager;
    private readonly BatteryHistoryStore historyStore;
    private readonly BatteryHistoryRecorder historyRecorder;
    private int pct = -1;
    private bool charging;
    private bool full;
    private readonly bool startHidden;
    private readonly ScanTimings scanTimings = new ScanTimings();
    private readonly ScanCoordinator scanCoordinator;
    private readonly System.Threading.Timer resumeTimer;
    private readonly System.Threading.Timer deviceChangeTimer;
    private readonly DeviceListenerManager listenerManager;
    private static readonly int TaskbarCreatedMessage = Native.RegisterWindowMessage("TaskbarCreated");
    private IntPtr deviceNotificationHandle = IntPtr.Zero;
    private bool suspended;
    private volatile bool closing;
    private bool updatingCombo;
    private bool pendingStartupHide;
    private bool restoringWindow;
    private string lastComboSignature = "";
    private string lastRenderedSignature = "";

    // 只为扫描确认能读出电量的接口建立监听；每个实例自己管理生命周期和退出确认。

    private void StartListenersFromRegistry()
    {
        // 只为当前注册表中确认成功的物理设备接口建立监听；每个信号带 DeviceId 和连接代数。
        // 未启用实时监听时保持扫描调度不变，只不创建 HID 监听。
        if (!settings.realTimeListener) { listenerManager.Stop(); return; }
        listenerManager.Start(ListenerSelection.ConfirmedStates(registry.OrderedDevices()));
    }

    private void StopListeners()
    {
        // UI 线程只做禁止新读取/取消在途操作；工作线程确认取消完成后再释放资源并退出。
        listenerManager.Stop();
    }

    private void OnListenerSignal(ListenerSignal signal)
    {
        if (closing) return;
        try
        {
            if (IsHandleCreated && !IsDisposed)
                BeginInvoke(new Action(delegate { HandleListenerSignalOnUi(signal); }));
        }
        catch { }
    }

    private void HandleListenerSignalOnUi(ListenerSignal signal)
    {
        // 排入 UI 队列的回调到执行时再次验证来源代数，旧监听的迟到推送/刷新一律丢弃。
        if (closing || suspended || signal == null || !listenerManager.IsActiveGeneration(signal.ListenerGeneration)) return;
        if (signal.IsPush)
        {
            var prior = registry.Find(signal.DeviceId);
            bool transition = prior != null && signal.Charging.HasValue &&
                (prior.Charging != signal.Charging.Value || prior.MouseOffline);
            bool batteryChanged = prior != null && signal.Battery.HasValue && prior.Battery != signal.Battery.Value;
            bool applied = registry.ApplyPush(signal.DeviceId, signal.Battery, signal.Charging,
                DateTime.UtcNow, signal.ListenerGeneration);
            if (!applied) return;
            ProcessNotifications(notificationManager.EvaluateDevice(prior));
            RecordHistory(registry.OrderedDevices());
            if (string.Equals(registry.SelectedDeviceId, signal.DeviceId, StringComparison.OrdinalIgnoreCase))
                RenderSelected();
            if (!transition && !batteryChanged && signal.Battery.HasValue) return;
            if (signal.Charging.HasValue && !signal.Battery.HasValue && !transition &&
                prior != null && prior.IsBatteryVisible && !prior.ReadError) return;
            if (chkAuto.Checked) chargeProbe.Arm(DateTime.UtcNow);
            UpdateAutoIntervalAndReschedule();
            // Explicit charging edges already rendered. Give firmware time to settle before querying.
            if (!transition || !chkAuto.Checked || prior == null || !prior.IsBatteryVisible) RequestScan("valid-push", true, false);
            AppLog.Write("push_applied", "deviceId", signal.DeviceId, "charging", signal.Charging,
                "transition", transition, "battery", signal.Battery);
        }
        else
        {
            if (chkAuto.Checked) chargeProbe.Arm(DateTime.UtcNow);
            RequestScan("listener-refresh", true, false);
        }
    }

    internal static Font MakeFont(float size, FontStyle style)
    {
        string[] names = { "Segoe UI Variable Display", "Microsoft YaHei UI", "Segoe UI" };
        foreach (var n in names)
        {
            try
            {
                using (var test = new FontFamily(n))
                    return new Font(n, size, style, GraphicsUnit.Point);
            }
            catch { }
        }
        return new Font(FontFamily.GenericSansSerif, size, style);
    }

    public MainForm(bool startHidden) : this(startHidden, AppSettingsStore.LoadDefault()) { }

    internal MainForm(bool startHidden, AppSettingsStore appSettingsStore)
    {
        this.startHidden = startHidden;
        settingsStore = appSettingsStore ?? AppSettingsStore.InMemory();
        settings = settingsStore.Settings;
        Theme.Apply(settings.theme);
        notificationManager = new BatteryNotificationManager(settings);
        string historyPath = settingsStore.IsInMemory || string.IsNullOrEmpty(settingsStore.SettingsPath)
            ? null : System.IO.Path.Combine(System.IO.Path.GetDirectoryName(settingsStore.SettingsPath), "history.json");
        historyStore = string.IsNullOrEmpty(historyPath) ? BatteryHistoryStore.InMemory() : BatteryHistoryStore.Load(historyPath);
        historyRecorder = new BatteryHistoryRecorder(historyStore);
        listenerManager = new DeviceListenerManager(OnListenerSignal);
        scanCoordinator = new ScanCoordinator(new ProcessScanExecutor(Application.ExecutablePath, scanTimings),
            scanTimings, OnScanCompleted, delegate { return listenerManager.ActiveCount; });
        resumeTimer = new System.Threading.Timer(OnResumeTimer, null, Timeout.Infinite, Timeout.Infinite);
        deviceChangeTimer = new System.Threading.Timer(OnDeviceChangeTimer, null, Timeout.Infinite, Timeout.Infinite);
        Text = "鼠标电量 · " + BuildInfo.Number;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        AutoScaleDimensions = new SizeF(96,96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(416, 292);
        BackColor = BgColor;
        ForeColor = TxtMain;
        Font = MakeFont(9F, FontStyle.Regular);

        lblDeviceName.Text = "正在检测…";
        lblDeviceName.Font = MakeFont(13F, FontStyle.Bold);
        lblDeviceName.ForeColor = TxtMain;
        lblDeviceName.AutoSize = false;
        lblDeviceName.AutoEllipsis = true;
        lblDeviceName.Size = new Size(368,28);
        lblDeviceName.Location = new Point(24, 18);
        Controls.Add(lblDeviceName);

        lblDeviceSub.Font = MakeFont(8F, FontStyle.Regular);
        lblDeviceSub.ForeColor = TxtSub;
        lblDeviceSub.AutoSize = false;
        lblDeviceSub.AutoEllipsis = true;
        lblDeviceSub.Size = new Size(368,22);
        lblDeviceSub.Location = new Point(24, 46);
        Controls.Add(lblDeviceSub);

        cboDevice.DropDownStyle = ComboBoxStyle.DropDownList;
        cboDevice.SetBounds(24, 74, 368, 26);
        cboDevice.BackColor = CardColor;
        cboDevice.ForeColor = TxtMain;
        cboDevice.FlatStyle = FlatStyle.Flat;
        cboDevice.Visible = false;
        cboDevice.SelectedIndexChanged += OnDeviceSelectionChanged;
        Controls.Add(cboDevice);

        batteryPanel.SetBounds(24, 76, 368, 104);
        batteryPanel.BackColor = BgColor;
        batteryPanel.Paint += BatteryPanelPaint;
        Controls.Add(batteryPanel);

        lblStatus.AutoSize = false;
        lblStatus.TextAlign = ContentAlignment.MiddleCenter;
        lblStatus.SetBounds(24, 188, 368, 24);
        lblStatus.AutoEllipsis = true;
        lblStatus.Font = MakeFont(10F, FontStyle.Regular);
        lblStatus.ForeColor = TxtMain;
        Controls.Add(lblStatus);

        lblDetail.AutoSize = false;
        lblDetail.TextAlign = ContentAlignment.MiddleCenter;
        lblDetail.SetBounds(24, 219, 240, 20);
        lblDetail.AutoEllipsis = true;
        lblDetail.TextAlign = ContentAlignment.MiddleLeft;
        lblDetail.ForeColor = TxtSub;
        lblDetail.Font = MakeFont(8F, FontStyle.Regular);
        Controls.Add(lblDetail);

        btnRefresh.Text = "立即刷新";
        btnRefresh.SetBounds(276, 212, 116, 34);
        btnRefresh.FlatStyle = FlatStyle.Flat;
        btnRefresh.FlatAppearance.BorderSize = 0;
        btnRefresh.BackColor = Accent;
        btnRefresh.ForeColor = Theme.AccentText;
        btnRefresh.Font = MakeFont(9F, FontStyle.Bold);
        btnRefresh.Cursor = Cursors.Hand;
        btnRefresh.Click += (s, e) =>
        {
            var current = registry.Selected;
            bool fullNeeded = current == null || current.ReadError;
            RequestScan("ui-manual", true, fullNeeded);
        };
        Controls.Add(btnRefresh);

        chkAuto.Text = "智能自动刷新";
        chkAuto.Checked = settings.smartRefresh;
        chkAuto.AutoSize = true;
        chkAuto.Location = new Point(24, 258);
        chkAuto.ForeColor = TxtSub;
        chkAuto.CheckedChanged += OnAutoCheckedChanged;
        Controls.Add(chkAuto);

        btnDetails.Text = "设备详情";
        btnDetails.SetBounds(276,252,116,30);
        btnDetails.FlatStyle = FlatStyle.Flat;
        btnDetails.FlatAppearance.BorderColor = Theme.Border;
        btnDetails.BackColor = CardColor;
        btnDetails.ForeColor = TxtMain;
        btnDetails.Click += (s,e) => ShowDetails();
        Controls.Add(btnDetails);

        resident = settings.closeToTray;
        tray.ContextMenuStrip = new ContextMenuStrip();
        startupItem.Checked = StartupEnabled();
        startupItem.Click += (s,e) => ToggleStartup();
        residentItem.Checked = resident;
        residentItem.Click += (s,e) => ToggleResident();
        tray.ContextMenuStrip.Items.Add("打开窗口", null, (s,e) => RestoreWindow());
        tray.ContextMenuStrip.Items.Add(startupItem);
        tray.ContextMenuStrip.Items.Add(residentItem);
        tray.ContextMenuStrip.Items.Add("设备详情", null, (s,e) => ShowDetails());
        tray.ContextMenuStrip.Items.Add("设置", null, (s,e) => OpenSettings());
        tray.ContextMenuStrip.Items.Add(new ToolStripSeparator());
        tray.ContextMenuStrip.Items.Add("退出", null, (s,e) => { exitRequested = true; Close(); });
        animation.Tick += (s,e) =>
        {
            double t = Math.Min(1,animationClock.Elapsed.TotalMilliseconds/200.0);
            shownPercent = (int)Math.Round(animationStart+(pct-animationStart)*(1-Math.Pow(1-t,3)));
            batteryPanel.Invalidate();
            if (t>=1) animation.Stop();
        };
        tray.DoubleClick += (s, e) => RestoreWindow();
        tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ToggleWindowFromTray(); };
        tray.BalloonTipClicked += (s, e) => RestoreWindow();
        tray.Visible = true;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        Load += (s, e) =>
        {
            // 开机自启（--tray）：Load 内直接 Hide() 会被随后的首次显示覆盖，改为首次显示完成后再隐藏。
            if (startHidden) pendingStartupHide = true;
            UpdateAutoIntervalAndReschedule();
            if (!suspended) RequestScan("startup", true, true);
        };
        Shown += (s, e) =>
        {
            if (!pendingStartupHide) return;
            pendingStartupHide = false;
            Hide();
        };
        Resize += delegate(object s, EventArgs e)
        {
            if (!restoringWindow && WindowState == FormWindowState.Minimized) Hide();
            UpdateAutoIntervalAndReschedule();
        };
        VisibleChanged += (s, e) => { if (!Visible) { animation.Stop(); shownPercent=pct; } UpdateAutoIntervalAndReschedule(); };
        FormClosing += OnFormClosing;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int pref = 2; // DWMWCP_ROUND — Win11 圆角窗口
            Native.DwmSetWindowAttribute(Handle, 33, ref pref, 4);
        }
        catch { }
        RegisterHidNotifications();
    }

    private void RegisterHidNotifications()
    {
        try
        {
            if (deviceNotificationHandle != IntPtr.Zero) return;
            Guid hidGuid;
            Native.HidD_GetHidGuid(out hidGuid);
            var filter = new Native.DEV_BROADCAST_DEVICEINTERFACE();
            filter.dbcc_size = Marshal.SizeOf(typeof(Native.DEV_BROADCAST_DEVICEINTERFACE));
            filter.dbcc_devicetype = Native.DBT_DEVTYP_DEVICEINTERFACE;
            filter.dbcc_classguid = hidGuid;
            filter.dbcc_name = "";
            deviceNotificationHandle = Native.RegisterDeviceNotification(Handle, ref filter, 0);
            AppLog.Write("device_notification_registered", "success", deviceNotificationHandle != IntPtr.Zero,
                "win32Error", deviceNotificationHandle == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0);
        }
        catch (Exception ex)
        {
            AppLog.Error("device_notification_exception", "fingerprint", ex.GetType().FullName,
                "exceptionType", ex.GetType().FullName, "exceptionMessage", ex.Message,
                "exceptionRaw", ex.ToString(), "resources", ResourceCounts.Capture());
        }
    }

    private void PostToUi(Action action)
    {
        try
        {
            if (!closing && IsHandleCreated && !IsDisposed) BeginInvoke(action);
        }
        catch { }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (closing) return;
        if (e.Mode == PowerModes.Suspend) PostToUi(HandleSuspend);
        else if (e.Mode == PowerModes.Resume) PostToUi(ScheduleResume);
    }

    private void HandleSuspend()
    {
        if (closing || suspended) return;
        suspended = true;
        targetedChange = false; chargeProbe.Stop();
        try { resumeTimer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
        try { deviceChangeTimer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
        listenerManager.Stop();
        scanCoordinator.Pause();
        AppLog.Write("power_suspend", "listenersStopping", listenerManager.RetiringCount,
            "scanPaused", true, "resources", ResourceCounts.Capture());
    }

    private void ScheduleResume()
    {
        if (closing) return;
        // 无论是否收到 Suspend，Resume 都按“暂停过”处理，保证重新枚举与重建监听代数。
        suspended = true;
        try { deviceChangeTimer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
        try { resumeTimer.Change(2000, Timeout.Infinite); } catch { }
        AppLog.Write("power_resume_scheduled", "delayMs", 2000);
    }

    private void OnResumeTimer(object state)
    {
        PostToUi(HandleResumeReady);
    }

    private void HandleResumeReady()
    {
        if (closing || !suspended) return;
        suspended = false;
        scanCoordinator.Resume(true);
        scanCoordinator.SetAutoEnabled(chkAuto.Checked);
        AppLog.Write("power_resume", "reEnumerate", true, "resources", ResourceCounts.Capture());
        RequestScan("resume", true, true);
    }

    private void OnDeviceChangeTimer(object state)
    {
        PostToUi(delegate
        {
            if (closing || suspended) return;
            if (targetedChange && chkAuto.Checked) chargeProbe.Arm(DateTime.UtcNow);
            targetedChange = false;
            RequestScan("device-change", true, true);
        });
    }

    private void ScheduleDeviceRefresh(int delayMs, string reason)
    {
        if (closing || suspended) return;
        if (reason == "devnodes-changed" && targetedChange) return;
        if (reason != "devnodes-changed") targetedChange = true;
        try { deviceChangeTimer.Change(delayMs, Timeout.Infinite); }
        catch { return; }
        AppLog.Write("device_change_scheduled", "delayMs", delayMs, "reason", reason);
    }

    private static bool IsMchoseHidPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        string lower = path.ToLowerInvariant();
        return lower.IndexOf("vid_3837", StringComparison.Ordinal) >= 0 ||
               lower.IndexOf("vid_41e4", StringComparison.Ordinal) >= 0;
    }

    private void HandleDeviceChangeMessage(int eventType, IntPtr lParam)
    {
        string path = null;
        try
        {
            bool interfaceEvent = eventType == Native.DBT_DEVICEARRIVAL ||
                eventType == Native.DBT_DEVICEQUERYREMOVE || eventType == Native.DBT_DEVICEREMOVEPENDING ||
                eventType == Native.DBT_DEVICEREMOVECOMPLETE;
            if (interfaceEvent && lParam != IntPtr.Zero &&
                Marshal.ReadInt32(lParam, 4) == Native.DBT_DEVTYP_DEVICEINTERFACE)
                path = Marshal.PtrToStringUni(IntPtr.Add(lParam, 28));
        }
        catch { }

        if (!string.IsNullOrEmpty(path))
        {
            bool removal = eventType == Native.DBT_DEVICEREMOVECOMPLETE ||
                eventType == Native.DBT_DEVICEQUERYREMOVE || eventType == Native.DBT_DEVICEREMOVEPENDING;
            if (removal)
            {
                bool ours = IsMchoseHidPath(path);
                bool stopped = listenerManager.StopPath(path);
                if (stopped)
                {
                    lblDetail.Text = "设备已断开，正在重新检测…";
                    ScheduleDeviceRefresh(150, "removal-listener-stopped");
                }
                else if (ours) ScheduleDeviceRefresh(150, "removal-mchose");
            }
            else if (eventType == Native.DBT_DEVICEARRIVAL && IsMchoseHidPath(path))
            {
                // 150 ms 合并窗口：多次到达消息只重置同一个 One-shot 定时器。
                ScheduleDeviceRefresh(150, "arrival-mchose");
            }
        }
        else if (eventType == Native.DBT_DEVNODES_CHANGED)
        {
            ScheduleDeviceRefresh(600, "devnodes-changed");
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (TaskbarCreatedMessage != 0 && m.Msg == TaskbarCreatedMessage)
        {
            RecoverTrayIcon();
        }
        else if (m.Msg == Native.WM_DEVICECHANGE)
        {
            HandleDeviceChangeMessage(m.WParam.ToInt32(), m.LParam);
        }
        base.WndProc(ref m);
    }

    private void RecoverTrayIcon()
    {
        if (closing) return;
        try
        {
            // 同一个 NotifyIcon 先移除再显示，避免 Explorer 重启后重复注册托盘图标。
            tray.Visible = false;
            tray.Icon = MakeIcon(pct, charging, full, trayStatus);
            if (lblDeviceName.Text == "未检测到鼠标")
                tray.Text = TrayText.Build("鼠标电量", -1, "未检测到设备");
            else
                tray.Text = TrayText.Build(lblDeviceName.Text, pct,
                    string.IsNullOrEmpty(lblStatus.Text) ? "正在检测" : lblStatus.Text);
            tray.Visible = true;
            AppLog.Write("tray_recovered", "cachedIcons", IconCacheCount, "resources", ResourceCounts.Capture());
        }
        catch (Exception ex)
        {
            AppLog.Error("tray_recover_exception", "fingerprint", ex.GetType().FullName,
                "exceptionType", ex.GetType().FullName, "exceptionMessage", ex.Message,
                "exceptionRaw", ex.ToString(), "resources", ResourceCounts.Capture());
        }
    }

    private void OnFormClosing(object sender, FormClosingEventArgs e)
    {
        if (closing) return;
        if (e.CloseReason == CloseReason.UserClosing && resident && !exitRequested && Visible)
        {
            e.Cancel = true; Hide(); return;
        }
        closing = true;
        animation.Stop(); animation.Dispose(); tips.Dispose();
        AppLog.Write("app_closing", "reason", e.CloseReason, "resources", ResourceCounts.Capture());
        // 退出次序（PDF 05 页）：停止任务/监听 → 隐藏并释放托盘与菜单 → 清图标缓存/取消事件。
        try { scanCoordinator.Pause(); } catch { }
        try { listenerManager.Stop(); } catch { }
        try { resumeTimer.Change(Timeout.Infinite, Timeout.Infinite); resumeTimer.Dispose(); } catch { }
        try { deviceChangeTimer.Change(Timeout.Infinite, Timeout.Infinite); deviceChangeTimer.Dispose(); } catch { }
        try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
        try
        {
            if (deviceNotificationHandle != IntPtr.Zero)
                Native.UnregisterDeviceNotification(deviceNotificationHandle);
            deviceNotificationHandle = IntPtr.Zero;
        }
        catch { }
        try
        {
            tray.Visible = false;
            var menu = tray.ContextMenuStrip;
            tray.ContextMenuStrip = null;
            tray.Dispose();
            if (menu != null) menu.Dispose();
        }
        catch { }
        ClearIconCache();
        AppLog.Write("app_resources_released", "resources", ResourceCounts.Capture());
    }

    // 测试可注入开机自启读写，避免触碰真实注册表。
    internal Func<bool> StartupEnabledProvider = null;
    internal Func<bool, bool, bool> StartupRegistrationWriter = null;
    internal string LastSettingsError = "";

    private void ToggleResident()
    {
        bool next = !resident;
        settings.closeToTray = next;
        if (!settingsStore.Save())
        {
            settings.closeToTray = resident;
            MessageBox.Show(settingsStore.LastError, "无法保存托盘设置");
            return;
        }
        resident = next;
        residentItem.Checked = resident;
    }

    private string StartupCommand()
    {
        return "\"" + Application.ExecutablePath + "\"" + (settings.startupHidden ? " --tray" : "");
    }

    internal bool StartupEnabled()
    {
        if (StartupEnabledProvider != null) return StartupEnabledProvider();
        try { using(var k=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
            return k!=null && string.Equals(k.GetValue("BatteryStrings") as string,StartupCommand(),StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    // enabled=true 时写入 Run 项（按 startupHidden 决定是否带 --tray）；false 时删除。
    private bool SetStartupRegistration(bool enabled, bool hidden)
    {
        if (StartupRegistrationWriter != null) return StartupRegistrationWriter(enabled, hidden);
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
            {
                if (enabled) k.SetValue("BatteryStrings", "\"" + Application.ExecutablePath + "\"" + (hidden ? " --tray" : ""));
                else k.DeleteValue("BatteryStrings", false);
            }
            startupItem.Checked = StartupEnabled();
            return true;
        }
        catch (Exception ex)
        {
            LastSettingsError = "无法修改开机自启：" + ex.Message;
            return false;
        }
    }

    private void ToggleStartup()
    {
        LastSettingsError = "";
        if (!SetStartupRegistration(!StartupEnabled(), settings.startupHidden))
            MessageBox.Show(LastSettingsError, "无法修改开机自启");
    }

    internal void ApplyTheme()
    {
        Theme.Apply(settings.theme);
        BackColor = BgColor;
        ForeColor = TxtMain;
        lblDeviceName.ForeColor = TxtMain;
        lblDeviceSub.ForeColor = TxtSub;
        cboDevice.BackColor = CardColor;
        cboDevice.ForeColor = TxtMain;
        batteryPanel.BackColor = BgColor;
        lblDetail.ForeColor = TxtSub;
        btnRefresh.BackColor = Accent;
        btnRefresh.ForeColor = Theme.AccentText;
        chkAuto.ForeColor = TxtSub;
        btnDetails.BackColor = CardColor;
        btnDetails.ForeColor = TxtMain;
        btnDetails.FlatAppearance.BorderColor = Theme.Border;
        batteryPanel.Invalidate();
        RenderSelected();
    }

    internal AppSettings SettingsSnapshot()
    {
        return settings.Clone();
    }

    // 设置面板点击“确定”时一次性应用：先落盘 JSON，再同步开机自启与运行状态；失败回滚内存配置。
    internal bool ApplySettings(AppSettings draft, bool startupEnabled, out string error)
    {
        error = "";
        if (draft == null) { error = "设置无效"; return false; }
        AppSettings backup = settings.Clone();
        settings.ApplyFrom(draft);
        if (!settingsStore.Save())
        {
            settings.ApplyFrom(backup);
            error = "无法保存设置：" + settingsStore.LastError;
            return false;
        }
        LastSettingsError = "";
        if (!SetStartupRegistration(startupEnabled, settings.startupHidden))
        {
            settings.ApplyFrom(backup);
            settingsStore.Save();
            error = LastSettingsError;
            return false;
        }
        resident = settings.closeToTray;
        residentItem.Checked = resident;
        startupItem.Checked = StartupEnabled();
        if (chkAuto.Checked != settings.smartRefresh) chkAuto.Checked = settings.smartRefresh;
        else if (!settings.smartRefresh) chargeProbe.Stop();
        if (!settings.realTimeListener) StopListeners();
        else StartListenersFromRegistry();
        ApplyTheme();
        UpdateAutoIntervalAndReschedule();
        RenderSelected();
        AppLog.Write("settings_applied", "smartRefresh", settings.smartRefresh,
            "realTimeListener", settings.realTimeListener, "closeToTray", settings.closeToTray,
            "customRefreshSeconds", settings.customRefreshSeconds, "theme", settings.theme);
        return true;
    }

    internal void OpenSettings()
    {
        if (closing) return;
        using (var form = new SettingsForm(this))
        {
            if (Visible) form.ShowDialog(this);
            else form.ShowDialog();
        }
    }

    private void ToggleWindowFromTray()
    {
        if (closing) return;
        float scale = LayoutScale();
        bool usable = Visible && WindowState != FormWindowState.Minimized &&
            ClientSize.Width >= (int)(380 * scale) && ClientSize.Height >= (int)(250 * scale);
        if (usable) Hide();
        else RestoreWindow();
    }

    internal string BuildDiagnosticText()
    {
        DateTime nextRetry = DateTime.MinValue;
        try { nextRetry = scanCoordinator.NextAutoScanUtc; } catch { }
        var ctx = new DiagnosticContext();
        ctx.Device = registry.Selected;
        ctx.Settings = settings;
        ctx.SettingsPath = settingsStore.SettingsPath ?? "";
        ctx.LogDirectory = AppLog.DirectoryPath ?? "";
        ctx.NextRetryUtc = nextRetry;
        ctx.AutoEnabled = chkAuto.Checked;
        ctx.InFlight = scanCoordinator.InFlight;
        ctx.NormalFailureStreak = scanCoordinator.NormalFailureStreak;
        ctx.TimeoutFailureStreak = scanCoordinator.TimeoutFailureStreak;
        ctx.FastFailureStreak = scanCoordinator.FastFailureStreak;
        ctx.ListenerActive = listenerManager.ActiveCount;
        ctx.ListenerRetiring = listenerManager.RetiringCount;
        ctx.HistoryEntryCount = historyStore.Count;
        ctx.NowLocal = DateTime.Now;
        return DiagnosticReport.Build(ctx);
    }

    internal void ShowDetails()
    {
        string info = BuildDiagnosticText();
        using(var dialog=new Form { Text="设备详情",StartPosition=FormStartPosition.CenterScreen,ClientSize=new Size(440,470),BackColor=BgColor,ForeColor=TxtMain,Font=Font,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,AutoScaleMode=AutoScaleMode.Dpi })
        {
            var box=new TextBox { Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,Text=info, Dock=DockStyle.Fill,BackColor=CardColor,ForeColor=TxtMain };
            var copy=new Button { Text="复制诊断信息",Dock=DockStyle.Bottom,Height=36 };
            copy.Click+=(s,e)=>{try{Clipboard.SetText(box.Text);copy.Text="已复制";}catch(Exception ex){MessageBox.Show(ex.Message);}};
            dialog.Controls.Add(box);dialog.Controls.Add(copy);dialog.ShowDialog(Visible ? this : null);
        }
    }

    private float LayoutScale()
    {
        // 正常显示时以实际客户区宽度换算缩放（兼容 100% / 125% / 150% 布局）。
        // 最小化或隐藏时 ClientSize 会变成 0，此时退回系统 DPI，避免按 0 缩放把窗口折叠成最小尺寸。
        int width = ClientSize.Width;
        if (width >= 200) return width / 416f;
        try
        {
            int dpi = DeviceDpi;
            if (dpi > 0) return dpi / 96f;
        }
        catch { }
        return 1f;
    }

    private void LayoutDevice(bool multi)
    {
        float scale = LayoutScale();
        int shift = multi ? 32 : 0;
        Action<Control,int,int,int,int> bounds=(c,x,y,w,h)=>c.SetBounds((int)(x*scale),(int)(y*scale),(int)(w*scale),(int)(h*scale));
        bounds(batteryPanel,24,76+shift,368,104);
        bounds(lblStatus,24,188+shift,368,24);
        bounds(lblDetail,24,219+shift,240,20);
        bounds(btnRefresh,276,212+shift,116,34);
        bounds(chkAuto,24,258+shift,220,24);
        bounds(btnDetails,276,252+shift,116,30);
        Size target = new Size((int)Math.Round(416 * scale), (int)Math.Round((292 + shift) * scale));
        if (ClientSize != target) ClientSize = target;
    }

    private void AnimateBattery()
    {
        if(!Visible || pct<0 || shownPercent<0) { animation.Stop(); shownPercent=pct; }
        else if(shownPercent!=pct) { animationStart=shownPercent; animationClock.Restart(); animation.Start(); }
        batteryPanel.Invalidate();
    }

    private void RestoreWindow()
    {
        if (closing) return;
        restoringWindow = true;
        try
        {
            // 先退出最小化再显示，避免隐藏状态下的最小化窗口触发 Resize → Hide 而无法显示。
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            if (!Visible) Show();
            WindowState = FormWindowState.Normal;
            // 最小化/隐藏期间布局可能无法落到还原后的窗口上（或已被折叠），恢复时统一按当前 DPI 与设备数量重套布局。
            LayoutDevice(registry.Count > 1);
            EnsureWindowVisibleOnScreen();
            Activate();
        }
        finally { restoringWindow = false; }
        if (chkAuto.Checked && !suspended && !scanCoordinator.InFlight)
            RequestScan("window-open", false, false);
    }

    private void EnsureWindowVisibleOnScreen()
    {
        try
        {
            var area = Screen.FromControl(this).WorkingArea;
            var title = new Rectangle(Left, Top, Math.Max(120, Width), Math.Min(48, Height));
            if (area.IntersectsWith(title)) return;
            Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
            Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
        }
        catch { }
    }

    // 仿 Win11 原生电量图标: 圆角电池框 + 右侧电极 + 按电量填充, 充电时画闪电
    private static void DrawBattery(Graphics g, RectangleF body, int percent, bool isCharging, bool isFull,
        float penWidth, Color outline, Color fill, Color boltColor, bool compactFill = false)
    {
        using (var pen = new Pen(outline, penWidth))
        {
            float r = body.Height * 0.25f;
            using (var path = RoundedRect(body, r))
                g.DrawPath(pen, path);
            // 电极帽
            float capW = body.Height * 0.14f;
            float capH = body.Height * 0.36f;
            var cap = new RectangleF(body.Right + penWidth * 0.3f, body.Top + (body.Height - capH) / 2, capW, capH);
            using (var capPath = RoundedRect(cap, capW * 0.4f))
            using (var capBrush = new SolidBrush(outline))
                g.FillPath(capBrush, capPath);
        }
        if (percent > 0)
        {
            float inset = compactFill ? penWidth * 0.5f + 2.75f : penWidth + body.Height * 0.12f;
            float maxW = body.Width - inset * 2;
            var inner = new RectangleF(body.X + inset, body.Y + inset,
                Math.Max(compactFill ? 1.2f : body.Height * 0.12f, maxW * Math.Min(100, percent) / 100f), body.Height - inset * 2);
            using (var path = RoundedRect(inner, (body.Height - inset * 2) * 0.3f))
            using (var br = new SolidBrush(fill))
                g.FillPath(br, path);
        }
        if (isCharging && !isFull)
            DrawBolt(g, body, body.Height * 0.9f, boltColor);
        else if (isFull)
            using(var pen=new Pen(boltColor,3)) {
                float x=body.X+body.Width/2,y=body.Y+body.Height/2;
                g.DrawLines(pen,new[]{new PointF(x-8,y),new PointF(x-2,y+6),new PointF(x+10,y-7)});
            }
    }

    private static void DrawBolt(Graphics g, RectangleF body, float size, Color color)
    {
        float cx = body.X + body.Width / 2;
        float cy = body.Y + body.Height / 2;
        float w = size * 0.55f, h = size;
        PointF[] pts =
        {
            new PointF(cx + w * 0.18f, cy - h / 2),
            new PointF(cx - w * 0.38f, cy + h * 0.08f),
            new PointF(cx - w * 0.02f, cy + h * 0.08f),
            new PointF(cx - w * 0.18f, cy + h / 2),
            new PointF(cx + w * 0.38f, cy - h * 0.08f),
            new PointF(cx + w * 0.02f, cy - h * 0.08f),
        };
        using (var br = new SolidBrush(color))
            g.FillPolygon(br, pts);
    }

    private static System.Drawing.Drawing2D.GraphicsPath RoundedRect(RectangleF b, float r)
    {
        var path = new System.Drawing.Drawing2D.GraphicsPath();
        float d = r * 2;
        if (d > b.Width) d = b.Width;
        if (d > b.Height) d = b.Height;
        path.AddArc(b.X, b.Y, d, d, 180, 90);
        path.AddArc(b.Right - d, b.Y, d, d, 270, 90);
        path.AddArc(b.Right - d, b.Bottom - d, d, d, 0, 90);
        path.AddArc(b.X, b.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static Color LevelColor(int percent)
    {
        if (percent >= 60) return Color.FromArgb(74,222,128);
        if (percent >= 31) return Color.FromArgb(45,212,191);
        if (percent >= 16) return Color.FromArgb(251,191,36);
        if (percent >= 6) return Color.FromArgb(251,146,60);
        return Color.FromArgb(255,82,82);
    }

    public static Icon MakeIconPublic(int percent, bool isCharging, bool isFull)
    {
        return MakeIcon(percent, isCharging, isFull);
    }

    // 托盘图标缓存: 每个 (电量/充电/充满) 组合只创建一次。
    // 旧实现每次刷新都 Bitmap.GetHicon() 且从不解 放, 每 5 秒泄漏约 3 个 GDI/USER 句柄,
    // 4~5 小时撑满每进程 10000 的 GDI 配额后, 图标创建抛异常, 进程直接退出。
    private static readonly Dictionary<string, Icon> IconCache = new Dictionary<string, Icon>();

    internal static int IconCacheCount
    {
        get { lock (IconCache) return IconCache.Count; }
    }

    internal static void ClearIconCache()
    {
        lock (IconCache)
        {
            foreach (var icon in IconCache.Values)
            {
                try { if (icon != null) icon.Dispose(); } catch { }
            }
            IconCache.Clear();
        }
    }

    // 托盘图标: 参照 Win11 电池样式 — 深色描边 + 实心填充 + 充电闪电
    private static Icon MakeIcon(int percent, bool isCharging, bool isFull, int status = 0)
    {
        string key = status + "|" + percent.ToString() + "|" + (isCharging ? "1" : "0") + "|" + (isFull ? "1" : "0");
        lock (IconCache)
        {
            Icon hit;
            if (IconCache.TryGetValue(key, out hit) && hit != null) return hit;
        }

        const int S = 64; // 高分辨率绘制, 系统缩放更平滑
        var bmp = new Bitmap(S, S);
        try
        {
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            const float zoom = 1.04f; // 沿原比例整体放大，右侧电极仍完整留在 64px 画布内
            using (var transform = new System.Drawing.Drawing2D.Matrix(zoom,0,0,zoom,0,32*(1-zoom)))
                g.Transform = transform;
            var body = new RectangleF(4, 15, 51, 32);
            Color dark = Color.FromArgb(30, 30, 40);
            Color outline = percent >= 0 ? dark : Color.FromArgb(140, 140, 140);
            Color fill = percent < 0 ? Color.Transparent
                : isFull ? Color.FromArgb(34,197,94)
                : isCharging ? Accent : LevelColor(percent);
            // 先画一圈白色衬底, 保证深色描边在深色托盘上也清晰
            using (var halo = new Pen(Color.FromArgb(200, 255, 255, 255), 8f))
            using (var path = RoundedRect(body, body.Height * 0.25f))
                g.DrawPath(halo, path);
            DrawBattery(g, body, Math.Max(0, percent), isCharging, isFull, 4.5f, outline, fill, dark, true);
            if (percent < 0 && status != 2)
            {
                using(var mark = new Pen(Color.FromArgb(139,149,165), 4f))
                    g.DrawLine(mark, 18, 39, 42, 23);
            }
            else if (status == 2)
            {
                using(var mark = new Pen(Color.FromArgb(250,204,21), 5f))
                    g.DrawLine(mark, 29, 21, 29, 33);
                using(var dot = new SolidBrush(Color.FromArgb(250,204,21)))
                    g.FillEllipse(dot, 26.5f, 36, 5, 5);
            }
        }
        IntPtr hIcon = bmp.GetHicon();
        Icon icon;
        try { icon = (Icon)Icon.FromHandle(hIcon).Clone(); } // Clone 拥有独立副本
        finally { Native.DestroyIcon(hIcon); }                // 原始 HICON 必须销毁, 否则泄漏
        lock (IconCache)
        {
            Icon old;
            if (IconCache.TryGetValue(key, out old) && old != null) { icon.Dispose(); return old; }
            if (IconCache.Count >= 420) // -1..100 共 102 个值 × 充电/充满 2×2，最多 408 个组合
            {
                foreach (var v in IconCache.Values) v.Dispose();
                IconCache.Clear();
            }
            IconCache[key] = icon;
        }
        return icon;
        }
        finally { bmp.Dispose(); }
    }

    private void BatteryPanelPaint(object sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.Clear(BgColor);
        float scale=batteryPanel.Width/368f;
        g.ScaleTransform(scale,scale);

        // 圆角卡片背景
        var card = new RectangleF(0.5f, 0.5f, 368 - 1, 104 - 1);
        using (var path = RoundedRect(card, 14))
        using (var br = new SolidBrush(CardColor))
            { g.FillPath(br, path); using(var border=new Pen(Theme.Border)) g.DrawPath(border,path); }

        var body = new RectangleF(24, 33, 122, 38);
        Color outline = pct >= 0 ? Color.FromArgb(210, 210, 210) : Color.FromArgb(90, 90, 90);
        Color fill = pct >= 0 ? (charging ? Accent : LevelColor(pct)) : Color.Transparent;
        DrawBattery(g, body, Math.Max(0, shownPercent), charging, full, 2.5f, outline, fill, Color.FromArgb(30, 30, 30));

        // 大百分比
        string txt = pct >= 0 ? pct.ToString() : "--";
        using (var f = new Font("Segoe UI Semibold",32F,FontStyle.Regular))
        using (var br = new SolidBrush(pct >= 0 ? (charging ? Accent : full ? Color.FromArgb(34,197,94) : pct<=15?LevelColor(pct):TxtMain) : TxtSub))
        {
            var size = g.MeasureString(txt, f);
            using(var unit=new Font("Segoe UI Semibold",18F))
            {
                float right=344;
                float unitWidth=pct>=0?g.MeasureString("%",unit).Width:0;
                g.DrawString(txt,f,br,right-size.Width-unitWidth,(104-size.Height)/2);
                if(pct>=0)g.DrawString("%",unit,br,right-unitWidth,45);
            }
        }
    }

    private void RecordHistory(IEnumerable<DeviceState> devices)
    {
        if (!settings.historyEnabled || devices == null) return;
        DateTime now = DateTime.UtcNow;
        try
        {
            foreach (DeviceState d in devices)
            {
                if (historyRecorder.Observe(d, now))
                    AppLog.Write("history_recorded", "deviceId", d.DeviceId, "battery", d.Battery, "kind", d.Kind.ToString());
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("history_record_failed", "fingerprint", ex.GetType().FullName,
                "exceptionType", ex.GetType().FullName, "exceptionMessage", ex.Message);
        }
    }

    internal List<BatteryHistoryEntry> HistoryEntriesSnapshot()
    {
        return historyStore.Snapshot();
    }

    internal string HistorySelectedDeviceId()
    {
        return registry.SelectedDeviceId;
    }

    internal int HistoryCurrentBattery(string deviceId)
    {
        DeviceState d = registry.Find(deviceId);
        return d != null && d.IsBatteryVisible ? d.Battery : -1;
    }

    internal void ShowHistory()
    {
        if (closing) return;
        using (var form = new HistoryForm(this))
        {
            if (Visible) form.ShowDialog(this);
            else form.ShowDialog();
        }
    }

    private void ProcessNotifications(BatteryNotificationBatch batch)
    {
        if (batch == null) return;
        // 先持久化再显示，避免通知已弹出但状态尚未落盘；保存失败会留下诊断记录。
        if (batch.StateChanged && !settingsStore.Save())
            AppLog.Error("notification_state_save_failed", "fingerprint", "notification-state-save",
                "message", settingsStore.LastError);
        foreach (BatteryNotification notification in batch.Notifications)
        {
            try
            {
                ToolTipIcon icon = notification.Level == BatteryNotificationLevel.Low5 ? ToolTipIcon.Error
                    : notification.Level == BatteryNotificationLevel.Low10 ? ToolTipIcon.Warning : ToolTipIcon.Info;
                tray.ShowBalloonTip(8000, notification.Title, notification.Text, icon);
                AppLog.Write("battery_notification", "deviceId", notification.DeviceId,
                    "level", notification.Level.ToString(), "battery", notification.Battery);
            }
            catch (Exception ex)
            {
                AppLog.Error("battery_notification_failed", "fingerprint", ex.GetType().FullName,
                    "exceptionType", ex.GetType().FullName, "exceptionMessage", ex.Message,
                    "deviceId", notification.DeviceId, "level", notification.Level.ToString());
            }
        }
    }

    private void RequestScan(string trigger, bool priority, bool forceFull)
    {
        if (closing) return;
        scanCoordinator.Request(trigger, priority, forceFull);
    }

    private void OnAutoCheckedChanged(object sender, EventArgs e)
    {
        if (closing) return;
        settings.smartRefresh = chkAuto.Checked;
        settingsStore.Save();
        if (!chkAuto.Checked) chargeProbe.Stop();
        scanCoordinator.SetAutoEnabled(chkAuto.Checked && !suspended);
        UpdateAutoIntervalAndReschedule();
    }

    private void OnScanCompleted(ScanCompletion completion)
    {
        try
        {
            if (closing || IsDisposed || !IsHandleCreated) return;
            BeginInvoke(new Action(delegate { ApplyScanCompletion(completion); }));
        }
        catch { }
    }

    private void ApplyScanCompletion(ScanCompletion completion)
    {
        if (closing) return;
        if (!completion.Succeeded || completion.Stale)
        {
            // 失败/过期结果不更新设备，但刷新重试时间等提示。
            RenderSelected();
            return;
        }
        chargeProbe.Completed(completion.Trigger);
        if (completion.EmptyRetryScheduled)
        {
            // 一次短暂空结果不立刻清空列表；协调器已安排唯一的 2 秒延迟补扫。
            AppLog.Write("scan_empty_retry_hold", "scanId", completion.ScanId,
                "trigger", completion.Trigger, "registryCount", registry.Count,
                "delayMs", scanTimings.EmptyRetryDelayMs);
            return;
        }
        var report = registry.ApplyScan(completion.Results, completion.Attempts, completion.FullScan,
            completion.ScanId, completion.ScanStartedUtc, DateTime.UtcNow);
        ProcessNotifications(notificationManager.Evaluate(registry.OrderedDevices()));
        RecordHistory(registry.OrderedDevices());
        scanCoordinator.SetKnownTargets(registry.KnownScanInterfaces());
        StartListenersFromRegistry();
        if (report.ListChanged || report.SelectionChanged) RebuildDeviceCombo();
        RenderSelected();
        UpdateAutoIntervalAndReschedule();
        AppLog.Write("registry_apply", "scanId", completion.ScanId, "mode", completion.FullScan ? "full" : "fast",
            "attempts", completion.Attempts.Count, "results", completion.Results.Count,
            "added", report.Added, "updated", report.Updated, "removed", report.Removed,
            "failed", report.Failed, "staleSkipped", report.StaleSkipped,
            "listChanged", report.ListChanged, "selectionChanged", report.SelectionChanged,
            "selectedDeviceId", report.SelectedDeviceId);
    }

    private void RebuildDeviceCombo()
    {
        var devices = registry.OrderedDevices();
        var parts = new List<string>();
        foreach (var d in devices) parts.Add(d.DeviceId + "|" + d.DisplayLabel);
        string signature = string.Join("\n", parts.ToArray());
        if (signature == lastComboSignature)
        {
            cboDevice.Visible = devices.Count > 1; LayoutDevice(devices.Count > 1);
            return;
        }
        updatingCombo = true;
        try
        {
            cboDevice.BeginUpdate();
            cboDevice.Items.Clear();
            foreach (var d in devices)
                cboDevice.Items.Add(new DeviceChoice { DeviceId = d.DeviceId, Label = d.DisplayLabel });
            if (registry.Selected != null)
            {
                for (int i = 0; i < cboDevice.Items.Count; i++)
                {
                    var choice = cboDevice.Items[i] as DeviceChoice;
                    if (choice != null && string.Equals(choice.DeviceId, registry.SelectedDeviceId, StringComparison.OrdinalIgnoreCase))
                    { cboDevice.SelectedIndex = i; break; }
                }
            }
            cboDevice.Visible = devices.Count > 1; LayoutDevice(devices.Count > 1);
            cboDevice.EndUpdate();
        }
        finally { updatingCombo = false; }
        lastComboSignature = signature;
    }

    private void OnDeviceSelectionChanged(object sender, EventArgs e)
    {
        if (updatingCombo || closing) return;
        var choice = cboDevice.SelectedItem as DeviceChoice;
        if (choice == null) return;
        if (registry.Select(choice.DeviceId))
        {
            RenderSelected();
            UpdateAutoIntervalAndReschedule();
        }
    }

    private static void SetTextIfChanged(Control control, string text)
    {
        if (control.Text != text) control.Text = text;
    }

    private int ComputeAutoIntervalMs()
    {
        var d = registry.Selected;
        bool windowOpen = Visible && WindowState == FormWindowState.Normal;
        int customMs = settings.customRefreshSeconds > 0 ? settings.customRefreshSeconds * 1000 : 0;
        int regular = RefreshPolicy.Choose(windowOpen, d != null, d == null ? -1 : d.Battery,
            d != null && d.Kind == DeviceStatusKind.Charging, d != null && d.MouseOffline, customMs);
        return d == null || customMs > 0 ? regular : chargeProbe.Interval(regular, DateTime.UtcNow);
    }

    private void UpdateAutoIntervalAndReschedule()
    {
        if (closing) return;
        scanCoordinator.SetRecommendedIntervalMs(ComputeAutoIntervalMs());
        scanCoordinator.RescheduleAuto();
    }

    // 所有窗口/托盘显示都从 registry.Selected 读取；不依赖下拉框是否可见，也不会被别的设备推送覆盖。
    private void RenderSelected()
    {
        var d = registry.Selected;
        DateTime nextRetry = DateTime.MinValue;
        try { nextRetry = scanCoordinator.NextAutoScanUtc; } catch { }
        StatusPresentation view = StatusPresenter.Build(d, nextRetry, chkAuto.Checked);

        SetTextIfChanged(lblDeviceName, view.DeviceName);
        SetTextIfChanged(lblDeviceSub, view.DeviceSub);
        tips.SetToolTip(lblDeviceName, view.DeviceName);
        SetTextIfChanged(lblStatus, view.Status);
        SetTextIfChanged(lblDetail, view.Detail);
        SetTextIfChanged(btnRefresh, view.RefreshButtonText);
        Color statusColor = view.Tone == StatusTone.Accent ? Accent
            : view.Tone == StatusTone.Alert ? Theme.Alert
            : view.Tone == StatusTone.Subtle ? TxtSub : TxtMain;
        if (lblStatus.ForeColor != statusColor) lblStatus.ForeColor = statusColor;

        pct = d != null && d.IsBatteryVisible ? d.Battery : -1;
        charging = d != null && d.IsChargingForDisplay;
        full = d != null && d.IsFullForDisplay;

        string trayText = TrayText.Build(view.TrayDeviceName, pct, view.TrayState);
        if (tray.Text != trayText) tray.Text = trayText;
        trayStatus = view.TrayStatus;
        var icon = MakeIcon(pct, charging, full, trayStatus);
        if (!ReferenceEquals(tray.Icon, icon)) tray.Icon = icon;

        // 电量、充电、满电、选中设备都没变时，不重复重绘电池面板。
        string visualSig = (d == null ? "<none>" : d.DeviceId) + "|" + view.DeviceName + "|" + pct + "|" + charging + "|" + full + "|" + view.Status;
        if (visualSig != lastRenderedSignature)
        {
            lastRenderedSignature = visualSig;
            AnimateBattery();
        }
    }

}

// 崩溃入口只做受保护的异常格式化，然后交给 AppLog 的 crash.log（LocalAppData → TEMP 回退）。
// 路径计算、文件追加或两处目录都不可写时都不会再次向 UI/AppDomain 异常处理器抛出。
internal static class CrashLog
{
    public static void Write(string tag, object ex)
    {
        string raw = "", type = "", message = "";
        try
        {
            raw = ex == null ? "" : ex.ToString();
            var exception = ex as Exception;
            if (exception != null) { type = exception.GetType().FullName; message = exception.Message; }
            else if (ex != null) type = ex.GetType().FullName;
        }
        catch { raw = "<exception.ToString() failed>"; }
        // 构造原始文本、取资源数和写盘全在 AppLog 内部保护；两处目录都失败也只丢弃日志。
        AppLog.Crash("crash", "tag", tag, "exceptionType", type, "exceptionMessage", message,
            "exceptionRaw", raw, "resources", ResourceCounts.Capture());
    }
}

internal static class Program
{
    private static void ConfigureLogging(string[] args)
    {
        string dir = null, fallback = null;
        try
        {
            dir = Environment.GetEnvironmentVariable("BATTERYSTRINGS_LOG_DIR");
            fallback = Environment.GetEnvironmentVariable("BATTERYSTRINGS_LOG_FALLBACK_DIR");
        }
        catch { }
        int li = Array.IndexOf(args, "--log-dir");
        if (li >= 0 && li + 1 < args.Length) dir = args[li + 1];
        int fi = Array.IndexOf(args, "--log-fallback-dir");
        if (fi >= 0 && fi + 1 < args.Length) fallback = args[fi + 1];
        AppLog.Configure(dir, fallback);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        ConfigureLogging(args);
        if (args.Any(a => a == "--scan-worker")) return ScanWorkerEntry.Run();
        AppLog.Write("app_start", "pid", DiagNative.GetCurrentProcessId(), "logDir", AppLog.DirectoryPath,
            "exe", Application.ExecutablePath, "args", args, "resources", ResourceCounts.Capture());
        if (args.Any(a => a == "--version"))
        {
            Native.AttachConsole(-1);
            Console.WriteLine();
            Console.WriteLine("BatteryStrings " + BuildInfo.Number + " (" + BuildInfo.ReleaseDate + ")");
            return 0;
        }
        if (args.Any(a => a == "--sniff"))
        {
            Native.AttachConsole(-1);
            int secs = 120;
            int si = Array.IndexOf(args, "--sniff");
            if (si >= 0 && si + 1 < args.Length) int.TryParse(args[si + 1], out secs);
            Console.WriteLine();
            using (var fs = new System.IO.StreamWriter("sniff_log.txt", false, Encoding.UTF8))
            {
                Mchose.Sniff(secs, line => { lock (fs) { fs.WriteLine(line); fs.Flush(); } });
            }
            Console.WriteLine("抓包结束, 已写入 sniff_log.txt");
            return 0;
        }
        if (args.Any(a => a == "--saveicon"))
        {
            // 调试用: 导出当前托盘图标到 icon_dump.png
            List<string> dbg;
            var res = Mchose.Scan(out dbg);
            int p = res.Count > 0 && !res[0].MouseOffline ? res[0].Battery : -1;
            bool chg = res.Count > 0 && res[0].ChargeStatus == 1;
            using (var icon = MainForm.MakeIconPublic(p, chg, false))
            using (var bmp = icon.ToBitmap())
                bmp.Save("icon_dump.png", System.Drawing.Imaging.ImageFormat.Png);
            return 0;
        }
        if (args.Any(a => a == "--cli" || a == "-c"))
        {
            Native.AttachConsole(-1);
            Console.WriteLine();
            Console.WriteLine("BatteryStrings " + BuildInfo.Number + " (" + BuildInfo.ReleaseDate + ")");
            List<string> debug;
            var results = Mchose.Scan(out debug, "cli");
            foreach (var line in debug) Console.WriteLine(line);
            foreach (var line in Mchose.McDebug) Console.WriteLine("    [mc] " + line);
            if (results.Count == 0)
            {
                Console.WriteLine("未检测到迈从鼠标设备。");
                AppLog.Write("app_exit", "mode", "cli", "exitCode", 1);
                AppLog.FlushErrorSummary();
                return 1;
            }
            foreach (var r in results)
            {
                Console.WriteLine("----------------------------------------");
                Console.WriteLine("设备:     " + r.DeviceLabel);
                Console.WriteLine("协议:     " + r.Protocol);
                if (r.MouseOffline)
                    Console.WriteLine("状态:     接收器在线，鼠标未连接");
                else
                    Console.WriteLine(string.Format("电量:     {0}%  充电状态={1} 充满={2} 连接模式={3} 固件=0x{4:X8}",
                        r.Battery, r.ChargeStatus, r.Full, r.ConnectMode, r.FwRaw));
            }
            AppLog.Write("app_exit", "mode", "cli", "exitCode", 0);
            AppLog.FlushErrorSummary();
            return 0;
        }
        bool hidden = args.Any(a => a == "--tray");
        string instanceName = "MchoseBattery.SingleInstance";
        int testInstanceIndex = Array.IndexOf(args, "--test-instance");
        if (testInstanceIndex >= 0 && testInstanceIndex + 1 < args.Length)
            instanceName += "." + args[testInstanceIndex + 1]; // 仅自动化冒烟用，正常启动仍保持单实例互斥
        bool created;
        using (var mutex = new System.Threading.Mutex(true, instanceName, out created))
        {
            if (!created) return 0; // 已在运行, 直接退出避免重复托盘图标
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (s, e) => CrashLog.Write("UI", e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => CrashLog.Write("AppDomain", e.ExceptionObject);
            Application.Run(new MainForm(hidden));
            AppLog.Write("app_exit", "mode", "gui", "exitCode", 0);
            AppLog.FlushErrorSummary();
            GC.KeepAlive(mutex);
        }
        return 0;
    }
}


