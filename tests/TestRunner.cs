using System.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace BatteryStrings.Tests
{
    internal static class TestRunner
    {
        private static int passed;
        private static readonly List<string> failures = new List<string>();

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception("ASSERT: " + message);
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                passed++;
                Console.WriteLine("PASS  " + name);
            }
            catch (Exception ex)
            {
                failures.Add(name + ": " + ex);
                Console.WriteLine("FAIL  " + name + " -> " + ex.Message);
            }
        }

        private static Dictionary<string, object> Json(string line)
        {
            var ser = new JavaScriptSerializer();
            ser.MaxJsonLength = 8 * 1024 * 1024;
            return (Dictionary<string, object>)ser.DeserializeObject(line);
        }

        private static List<Dictionary<string, object>> ReadEvents(string dir)
        {
            var result = new List<Dictionary<string, object>>();
            if (!Directory.Exists(dir)) return result;
            foreach (string file in Directory.GetFiles(dir, "*.log*"))
            {
                foreach (string line in File.ReadAllLines(file, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    result.Add(Json(line));
                }
            }
            return result;
        }

        private static string NewTempDir(string tag)
        {
            string dir = Path.Combine(Path.GetTempPath(), "BatteryStrings-tests-" + tag + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static List<Dictionary<string, object>> ReadEventsFromFile(string file)
        {
            var result = new List<Dictionary<string, object>>();
            if (!File.Exists(file)) return result;
            foreach (string line in File.ReadAllLines(file, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                result.Add(Json(line));
            }
            return result;
        }

        private static void DeleteTreeBestEffort(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }

        private static byte[] McFrame(int length, byte battery, byte connectStatus)
        {
            byte[] b = new byte[length];
            if (length > 0) b[0] = 0x4D;
            if (length > 1) b[1] = 0x01;
            if (length > 2) b[2] = 0x01;
            if (length > 4) b[4] = 0x00;
            if (length > 5) b[5] = 0x09;
            if (length > 8) b[8] = 0x37;
            if (length > 9) b[9] = 0x38;
            if (length > 10) b[10] = 0x24; // PID 0x1024 = 4132, wired
            if (length > 11) b[11] = 0x10;
            if (length > 18) b[18] = connectStatus;
            if (length > 19) b[19] = 0;
            if (length > 20) b[20] = battery;
            return b;
        }

        private static BatteryResult MakeResult(string id, string product, int battery, bool full,
            int chargeStatus, string protocol, int connectMode, string path)
        {
            var r = new BatteryResult();
            r.Ok = true; r.DeviceId = id; r.Product = product; r.Protocol = protocol;
            r.Vid = 0x3837; r.Pid = 0x1018; r.Battery = battery; r.ChargeStatus = chargeStatus;
            r.Full = full;
            r.ConnectMode = connectMode; r.MouseOffline = (protocol == "MC" || protocol == "E5") && battery == 0;
            r.Path = path; r.InputLen = 64; r.OutputLen = 64; r.FeatureLen = 64; r.UsagePage = 0xFF01;
            r.DeviceLabel = product; r.FwRaw = 0x01020304;
            r.Endpoints.Add(new ListenerEndpoint { Path = path, InputLen = 64 });
            return r;
        }

        private static BatteryResult MakeFailedAttempt(string id, string product, string path, string error)
        {
            var r = new BatteryResult();
            r.Ok = false; r.DeviceId = id; r.Product = product; r.Protocol = "MC";
            r.Vid = 0x3837; r.Pid = 0x1018; r.Battery = -1; r.ConnectMode = -1;
            r.Error = error; r.Path = path; r.InputLen = 64; r.OutputLen = 64; r.FeatureLen = 64; r.UsagePage = 0xFF01;
            r.DeviceLabel = product;
            return r;
        }

        private static void RunMcOverPipe(int replyLength, byte battery, bool closeWithoutReply,
            out BatteryResult result, out long elapsedMs)
        {
            using (var pipe = new SimulatedPipeDevice(2))
            {
                var dev = new HidInterfaceInfo
                {
                    Path = pipe.ClientPath, Product = "SIM-MC", Vid = 0x3837, Pid = 0x1024,
                    InputLen = 64, OutputLen = 64, FeatureLen = 64, UsagePage = 0xFF01
                };
                BatteryResult local = null;
                var th = new Thread(delegate() { local = Mchose.TryMc(dev); });
                th.IsBackground = true;
                var sw = new System.Diagnostics.Stopwatch();
                th.Start();
                sw.Start();
                Assert(pipe.WaitForConnections(2, 2000), "fake MC device did not receive both client handles (replyLength=" + replyLength + ", accepted=" + pipe.AcceptedCount + ")");
                byte[] command = pipe.ReadClientBytes(0, 64);
                Assert(command.Length == 64 && command[0] == 0x4D && command[5] == 0x09, "MC command not observed by fake device");
                if (closeWithoutReply) pipe.Dispose();
                else Assert(pipe.TryWriteToClient(1, McFrame(replyLength, battery, 1)), "failed to send fake MC reply");
                Assert(th.Join(2500), "TryMc did not return after fake reply");
                sw.Stop();
                elapsedMs = sw.ElapsedMilliseconds;
                result = local;
                Assert(result != null, "TryMc did not produce a result");
            }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }
            Console.WriteLine("BatteryStrings " + BuildInfo.Number + " test runner");

            Run("build number is present and exposed by assembly metadata", delegate
            {
                Assert(!string.IsNullOrEmpty(BuildInfo.Number), "BuildInfo.Number is empty");
                Assert(BuildInfo.Number == "1.2.0-beta.3", "unexpected build number: " + BuildInfo.Number);
                var asm = typeof(BuildInfo).Assembly;
                var info = (System.Reflection.AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(
                    asm, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
                Assert(info != null && info.InformationalVersion == BuildInfo.Number, "assembly informational version mismatch");
            });

            Run("scan logs build, increasing scan id, elapsed time, exceptions and resource counts", delegate
            {
                string dir = NewTempDir("log-basic");
                try
                {
                    AppLog.Configure(dir);
                    int firstBefore = Mchose.LastScanId;
                    List<string> dbg;
                    var r1 = Mchose.ScanCore(out dbg, "test-empty", delegate { return new List<HidInterfaceInfo>(); });
                    Assert(r1.Count == 0, "empty enumerator must produce no devices");
                    Assert(Mchose.LastScanId == firstBefore + 1, "scan id must increment by one");
                    int first = Mchose.LastScanId;
                    var r2 = Mchose.ScanCore(out dbg, "test-empty-2", delegate { return new List<HidInterfaceInfo>(); });
                    Assert(Mchose.LastScanId == first + 1, "second scan id must increment");
                    var events = ReadEvents(dir);
                    Assert(events.Count == 4, "expected two start/end pairs, got " + events.Count);
                    foreach (var e in events)
                    {
                        Assert((string)e["build"] == BuildInfo.Number, "every record must carry build");
                        Assert(!string.IsNullOrEmpty((string)e["ts"]), "every record must carry timestamp");
                        Assert(Convert.ToInt64(e["uptimeMs"]) >= 0, "every record must carry uptimeMs");
                        Assert(Convert.ToInt32(e["pid"]) > 0, "every record must carry pid");
                    }
                    Assert((string)events[0]["event"] == "scan_start" && (string)events[1]["event"] == "scan_end", "event order");
                    Assert(Convert.ToInt32(events[0]["scanId"]) == first && Convert.ToInt32(events[1]["scanId"]) == first, "scanId on start/end");
                    Assert((string)events[1]["outcome"] == "empty", "empty scan outcome");
                    Assert(Convert.ToInt64(events[1]["elapsedMs"]) >= 0, "elapsedMs must be present and non-negative");
                    Assert(Convert.ToInt32(events[2]["scanId"]) == first + 1, "second scan id on start");
                    var res = (Dictionary<string, object>)events[0]["resources"];
                    foreach (string key in new[] { "gdi", "user", "handles", "threads", "privateMemoryBytes", "workingSetBytes", "managedHeapBytes" })
                        Assert(res.ContainsKey(key), "resource snapshot missing " + key);
                    Assert(Convert.ToInt32(res["threads"]) >= 1, "thread count should be positive");
                    Assert(Convert.ToInt32(res["handles"]) > 0, "process handle count should be positive");
                    Assert(Convert.ToInt64(res["managedHeapBytes"]) > 0, "managed heap count should be positive");
                    Assert(Convert.ToInt64(res["privateMemoryBytes"]) > 0, "private memory count should be positive");
                }
                finally
                {
                    AppLog.Configure(null);
                    DeleteTreeBestEffort(dir);
                }
            });

            Run("unexpected scan exception preserves raw exception text and stack in log", delegate
            {
                string dir = NewTempDir("log-raw");
                try
                {
                    AppLog.Configure(dir);
                    const string marker = "RAW-EXCEPTION-SENTINEL-7f3b";
                    Exception thrown = null;
                    List<string> dbg;
                    try
                    {
                        Mchose.ScanCore(out dbg, "test-throw", delegate
                        {
                            throw new InvalidOperationException(marker);
                        });
                    }
                    catch (Exception ex) { thrown = ex; }
                    Assert(thrown is InvalidOperationException && thrown.Message == marker, "original exception must propagate unchanged");
                    var events = ReadEvents(dir);
                    Dictionary<string, object> end = null;
                    Dictionary<string, object> rawError = null;
                    foreach (var e in events) if ((string)e["event"] == "scan_end") end = e;
                    foreach (var e in events) if ((string)e["event"] == "scan_exception") rawError = e;
                    Assert(end != null, "scan_end record missing");
                    Assert(rawError != null, "scan_exception record missing from error.log");
                    Assert((string)end["outcome"] == "error", "error outcome missing");
                    Assert(Convert.ToInt64(end["elapsedMs"]) >= 0, "elapsed time missing on error");
                    Assert(Convert.ToInt32(end["exceptionCount"]) == 1, "one exception expected");
                    string raw = (string)rawError["exceptionRaw"];
                    Assert(raw.Contains("System.InvalidOperationException: " + marker), "raw exception type/message missing: " + raw);
                    Assert(raw.Contains("Mchose.ScanCore"), "raw exception stack missing: " + raw);
                    Assert((string)rawError["exceptionType"] == "System.InvalidOperationException", "exception type missing");
                    Assert((string)rawError["exceptionMessage"] == marker, "exception message missing");
                    Assert(end.ContainsKey("resources"), "resources missing on exception path");
                    Assert(File.Exists(Path.Combine(dir, "app.log")) && File.Exists(Path.Combine(dir, "error.log")), "app/error log files must be separate");
                    Assert(!File.Exists(Path.Combine(dir, "crash.log")), "non-crash error must not go to crash.log");
                }
                finally
                {
                    AppLog.Configure(null);
                    DeleteTreeBestEffort(dir);
                }
            });

            Run("unwritable primary log falls back to fallback directory, both unwritable fails open", delegate
            {
                string root = NewTempDir("log-file-blocker");
                try
                {
                    string blocker = Path.Combine(root, "not-a-directory");
                    File.WriteAllText(blocker, "x");
                    string fallback = Path.Combine(root, "fallback");
                    AppLog.Configure(blocker, fallback);
                    long primaryBefore = AppLog.PrimaryFailures;
                    long before = AppLog.FailedWrites;
                    bool fallbackOk = AppLog.Write("fail-open-probe", "value", 1);
                    Assert(fallbackOk, "fallback write should succeed");
                    Assert(AppLog.PrimaryFailures == primaryBefore + 1, "primary failure counter must increase");
                    Assert(AppLog.FailedWrites == before, "successful fallback is not a failed write");
                    var fallbackEvents = ReadEvents(fallback);
                    Assert(fallbackEvents.Count == 1 && (string)fallbackEvents[0]["event"] == "fail-open-probe", "event missing in fallback app.log");
                    string blocker2 = Path.Combine(root, "not-a-directory-2");
                    File.WriteAllText(blocker2, "x");
                    AppLog.Configure(blocker, blocker2);
                    before = AppLog.FailedWrites;
                    bool ok = AppLog.Write("fail-open-probe", "value", 1);
                    Assert(!ok, "both unwritable must report failure");
                    Assert(AppLog.FailedWrites == before + 1, "failed write counter must increase");
                    List<string> dbg;
                    var found = Mchose.ScanCore(out dbg, "test-unwritable", delegate { return new List<HidInterfaceInfo>(); });
                    Assert(found != null, "scan must still return when logging is unavailable");
                    Assert(AppLog.FailedWrites > before + 1, "scan must have attempted logging without throwing");
                }
                finally
                {
                    AppLog.Configure(null);
                    DeleteTreeBestEffort(root);
                }
            });

            Run("ACL-read-only log directory fails open and scan still completes", delegate
            {
                string root = NewTempDir("log-acl");
                string denied = Path.Combine(root, "denied");
                Directory.CreateDirectory(denied);
                DirectorySecurity original = Directory.GetAccessControl(denied);
                FileSystemAccessRule denyRule = null;
                try
                {
                    SecurityIdentifier sid = WindowsIdentity.GetCurrent().User;
                    denyRule = new FileSystemAccessRule(sid, FileSystemRights.Write | FileSystemRights.CreateFiles |
                        FileSystemRights.CreateDirectories | FileSystemRights.AppendData, AccessControlType.Deny);
                    var secured = Directory.GetAccessControl(denied);
                    secured.AddAccessRule(denyRule);
                    Directory.SetAccessControl(denied, secured);
                    bool actuallyDenied = false;
                    try { File.WriteAllText(Path.Combine(denied, "probe.txt"), "probe"); }
                    catch (UnauthorizedAccessException) { actuallyDenied = true; }
                    Assert(actuallyDenied, "test setup failed: directory is still writable");
                    string fallback = Path.Combine(root, "fallback");
                    AppLog.Configure(denied, fallback);
                    long before = AppLog.FailedWrites;
                    long primaryBefore = AppLog.PrimaryFailures;
                    List<string> dbg;
                    var found = Mchose.ScanCore(out dbg, "test-acl-unwritable", delegate { return new List<HidInterfaceInfo>(); });
                    Assert(found != null && found.Count == 0, "scan result must not depend on log availability");
                    Assert(AppLog.FailedWrites == before, "fallback writes should succeed without throwing");
                    Assert(AppLog.PrimaryFailures >= primaryBefore + 2, "primary start/end attempts should fail and fall back");
                    var fallbackEvents = ReadEvents(fallback);
                    int starts = 0, ends = 0;
                    foreach (var e in fallbackEvents)
                    {
                        if ((string)e["event"] == "scan_start") starts++;
                        if ((string)e["event"] == "scan_end") ends++;
                    }
                    Assert(starts == 1 && ends == 1, "fallback must contain complete start/end scan records");
                }
                finally
                {
                    try { Directory.SetAccessControl(denied, original); } catch { }
                    AppLog.Configure(null);
                    DeleteTreeBestEffort(root);
                }
            });

            Run("app/error/crash are separate; error bursts aggregate and flush counts", delegate
            {
                string dir = NewTempDir("log-separate");
                try
                {
                    AppLog.Configure(dir);
                    Assert(AppLog.Write("app-probe", "v", 1), "app write");
                    string marker = "AGG-" + Guid.NewGuid().ToString("N");
                    for (int i = 0; i < 3; i++)
                        Assert(AppLog.Error("error-probe", "fingerprint", marker, "exceptionRaw", "raw-" + marker), "error call must fail open");
                    Assert(AppLog.Crash("crash-probe", "exceptionRaw", "raw-crash"), "crash write");
                    AppLog.FlushErrorSummary();
                    var app = ReadEventsFromFile(Path.Combine(dir, "app.log"));
                    var err = ReadEventsFromFile(Path.Combine(dir, "error.log"));
                    var crash = ReadEventsFromFile(Path.Combine(dir, "crash.log"));
                    Assert(app.Count == 1 && (string)app[0]["event"] == "app-probe", "app.log routing");
                    Assert(crash.Count == 1 && (string)crash[0]["event"] == "crash-probe", "crash.log routing");
                    int firstSeen = 0, summary = 0;
                    foreach (var e in err)
                    {
                        if ((string)e["event"] == "error-probe") firstSeen++;
                        if ((string)e["event"] == "error_summary" && (string)e["fingerprint"] == marker)
                        {
                            summary++;
                            Assert(Convert.ToInt32(e["occurrences"]) == 3, "error summary must carry aggregated count 3");
                        }
                    }
                    Assert(firstSeen == 1, "three identical errors should emit only the first immediate entry, got " + firstSeen);
                    Assert(summary == 1, "aggregated error summary missing");
                }
                finally
                {
                    AppLog.Configure(null);
                    DeleteTreeBestEffort(dir);
                }
            });

            Run("logs rotate at configured size and retain bounded files", delegate
            {
                string dir = NewTempDir("log-rotate");
                int oldMax = AppLog.MaxFileBytes;
                try
                {
                    AppLog.Configure(dir);
                    AppLog.MaxFileBytes = 450;
                    for (int i = 0; i < 10; i++)
                        Assert(AppLog.Write("rotation-probe", "index", i, "padding", "0123456789abcdefghijklmnopqrstuvwxyz"), "rotation write");
                    string current = Path.Combine(dir, "app.log");
                    Assert(File.Exists(current), "current app.log missing");
                    Assert(File.Exists(current + ".1"), "rotation did not create app.log.1");
                    Assert(new FileInfo(current).Length <= AppLog.MaxFileBytes, "current log exceeds max bytes");
                    Assert(!File.Exists(current + ".6"), "rotation must keep at most MaxRotations copies");
                    foreach (string f in Directory.GetFiles(dir, "app.log*"))
                        Assert(new FileInfo(f).Length <= AppLog.MaxFileBytes, "rotated file exceeds max: " + f);
                    int lines = 0;
                    foreach (string f in Directory.GetFiles(dir, "app.log*"))
                        lines += File.ReadAllLines(f, Encoding.UTF8).Length;
                    Assert(lines == 10, "rotation must preserve all retained lines, got " + lines);
                }
                finally
                {
                    AppLog.MaxFileBytes = oldMax;
                    AppLog.Configure(null);
                    DeleteTreeBestEffort(dir);
                }
            });

            Run("structured device dictionaries serialize as valid JSON", delegate
            {
                string dir = NewTempDir("log-nested");
                try
                {
                    AppLog.Configure(dir);
                    var devices = new List<Dictionary<string, object>>();
                    var d = new Dictionary<string, object>();
                    d["protocol"] = "MC"; d["battery"] = 94; d["chargeStatus"] = 0; d["offline"] = false;
                    devices.Add(d);
                    Assert(AppLog.Write("nested-probe", "devices", devices), "nested log write");
                    var events = ReadEvents(dir);
                    Assert(events.Count == 1, "nested record count");
                    var arr = (object[])events[0]["devices"];
                    Assert(arr.Length == 1, "device summary count");
                    var first = (Dictionary<string, object>)arr[0];
                    Assert((string)first["protocol"] == "MC" && Convert.ToInt32(first["battery"]) == 94, "nested values");
                }
                finally
                {
                    AppLog.Configure(null);
                    DeleteTreeBestEffort(dir);
                }
            });

            Run("MC parser rejects every 0..20 byte short packet without touching battery", delegate
            {
                for (int len = 0; len <= 20; len++)
                {
                    // 故意给足 64 字节后备容量；必须按 bytesRead 而不是数组容量拒绝短包。
                    byte[] backing = McFrame(64, 87, 1);
                    var r = new BatteryResult();
                    string err;
                    Mchose.McFrameKind kind = Mchose.ParseMcDeviceInfo(backing, len, r, out err);
                    Assert(kind == Mchose.McFrameKind.Invalid, "length " + len + " must be invalid");
                    Assert(!r.Ok && r.Battery == -1, "length " + len + " must not report battery");
                    Assert(err != null && err.Contains("响应过短") && err.Contains("实际 " + len + " 字节"),
                        "length " + len + " error should identify actual bytes, got: " + err);
                }
            });

            Run("MC parser accepts 21 byte and valid long reports, checks ID/cmd/vendor/connection", delegate
            {
                var r21 = new BatteryResult(); string err;
                Assert(Mchose.ParseMcDeviceInfo(McFrame(21, 87, 1), 21, r21, out err) == Mchose.McFrameKind.Valid, "21-byte frame must parse");
                Assert(r21.Ok && r21.Battery == 87 && r21.Vid == 0x3837 && !r21.MouseOffline, "21-byte values");
                var rLong = new BatteryResult();
                Assert(Mchose.ParseMcDeviceInfo(McFrame(64, 42, 1), 64, rLong, out err) == Mchose.McFrameKind.Valid, "64-byte frame must parse");
                Assert(rLong.Ok && rLong.Battery == 42, "64-byte values");
                var ignored = new BatteryResult();
                byte[] wrongId = McFrame(64, 55, 1); wrongId[0] = 0x4E;
                Assert(Mchose.ParseMcDeviceInfo(wrongId, 64, ignored, out err) == Mchose.McFrameKind.Ignore, "wrong report id must be ignored");
                byte[] wrongCmd = McFrame(64, 55, 1); wrongCmd[5] = 0x08;
                Assert(Mchose.ParseMcDeviceInfo(wrongCmd, 64, ignored, out err) == Mchose.McFrameKind.Ignore, "wrong command must be ignored");
                var busy = new BatteryResult(); byte[] busyFrame = McFrame(64, 55, 1); busyFrame[8] = 0xFF;
                Assert(Mchose.ParseMcDeviceInfo(busyFrame, 64, busy, out err) == Mchose.McFrameKind.Busy, "busy frame must be Busy");
                Assert(!busy.Ok && busy.Battery == -1, "busy frame must not report battery");
                var badVid = new BatteryResult(); byte[] badVendor = McFrame(64, 55, 1); badVendor[8] = 0x99;
                Assert(Mchose.ParseMcDeviceInfo(badVendor, 64, badVid, out err) == Mchose.McFrameKind.Invalid, "bad VID must be invalid");
                Assert(!badVid.Ok && err.Contains("VID"), "bad VID error");
                var offline = new BatteryResult();
                Assert(Mchose.ParseMcDeviceInfo(McFrame(21, 87, 0), 21, offline, out err) == Mchose.McFrameKind.Valid, "offline frame still decodes");
                Assert(offline.Ok && offline.MouseOffline, "connection status 0 must mark MouseOffline");
            });

            Run("TryMc preserves output >= 9 check and rejects input < 21 before opening", delegate
            {
                var rOut = Mchose.TryMc(new HidInterfaceInfo { OutputLen = 8, InputLen = 64, Path = "must-not-open" });
                Assert(!rOut.Ok && rOut.Error.Contains("输出报告长度不足"), "output separator boundary must remain 9: " + rOut.Error);
                var rIn = Mchose.TryMc(new HidInterfaceInfo { OutputLen = 64, InputLen = 20, Path = "must-not-open" });
                Assert(!rIn.Ok && rIn.Error.Contains("输入报告长度不足") && rIn.Error.Contains("21"), "input below 21 must fail cleanly: " + rIn.Error);
                Assert(string.IsNullOrEmpty(rIn.ExceptionRaw), "input length rejection must not throw or depend on catch");
            });

            Run("ReadWithTimeout returns actual bytes on both immediate and pending-overlapped completion", delegate
            {
                using (var pipe = new SimulatedPipeDevice(1))
                {
                    IntPtr h = Native.CreateFile(pipe.ClientPath, Native.GENERIC_READ | Native.GENERIC_WRITE,
                        Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING,
                        Native.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
                    Assert(h != Native.INVALID_HANDLE_VALUE && pipe.WaitForConnections(1, 1200), "immediate pipe setup");
                    try
                    {
                        byte[] preloaded = new byte[] { 1, 2, 3, 4, 5, 6, 7 };
                        pipe.GetServer(0).Write(preloaded, 0, preloaded.Length);
                        pipe.GetServer(0).Flush();
                        byte[] buf = new byte[64];
                        int got;
                        bool ok = Mchose.ReadWithTimeout(h, buf, 1500, out got);
                        Assert(ok && got == 7, "immediate completion must report 7 bytes, ok=" + ok + " got=" + got);
                    }
                    finally { Native.CloseHandle(h); }
                }
                using (var pipe = new SimulatedPipeDevice(1))
                {
                    IntPtr h = Native.CreateFile(pipe.ClientPath, Native.GENERIC_READ | Native.GENERIC_WRITE,
                        Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING,
                        Native.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
                    Assert(h != Native.INVALID_HANDLE_VALUE && pipe.WaitForConnections(1, 1200), "async pipe setup");
                    try
                    {
                        byte[] buf = new byte[64];
                        int[] got = { 0 };
                        bool[] ok = { false };
                        var th = new Thread(delegate() { ok[0] = Mchose.ReadWithTimeout(h, buf, 1500, out got[0]); });
                        th.IsBackground = true;
                        th.Start();
                        Thread.Sleep(120);
                        byte[] delayed = new byte[] { 9, 8, 7, 6, 5, 4, 3, 2, 1 };
                        pipe.GetServer(0).Write(delayed, 0, delayed.Length);
                        pipe.GetServer(0).Flush();
                        Assert(th.Join(1600), "pending overlapped read did not complete");
                        Assert(ok[0] && got[0] == 9, "async completion must report 9 bytes, ok=" + ok[0] + " got=" + got[0]);
                    }
                    finally { Native.CloseHandle(h); }
                }
            });

            Run("TryMc over simulated pipe: 19 and 20 byte replies are short, never battery", delegate
            {
                foreach (int len in new[] { 19, 20 })
                {
                    BatteryResult r; long ms;
                    RunMcOverPipe(len, 87, false, out r, out ms);
                    Assert(!r.Ok && r.Battery == -1, len + "-byte reply must not report battery");
                    Assert(r.Error.Contains("响应过短") && r.Error.Contains("实际 " + len), len + "-byte error: " + r.Error);
                    Assert(ms < 1500, len + "-byte reply should be rejected promptly, took " + ms + "ms");
                }
            });

            Run("TryMc over simulated pipe: 21 and valid long replies decode expected battery", delegate
            {
                foreach (int len in new[] { 21, 64 })
                {
                    BatteryResult r; long ms;
                    RunMcOverPipe(len, 87, false, out r, out ms);
                    Assert(r.Ok && r.Battery == 87 && r.Vid == 0x3837 && !r.MouseOffline, len + "-byte reply values: " + r.Error);
                    Assert(string.IsNullOrEmpty(r.ExceptionRaw), len + "-byte reply must not hit an exception");
                }
            });

            Run("TryMc over simulated pipe: EOF before any byte does not crash or report battery", delegate
            {
                BatteryResult r; long ms;
                RunMcOverPipe(0, 0, true, out r, out ms);
                Assert(!r.Ok && r.Battery == -1, "zero-byte EOF must not report battery");
                Assert(!string.IsNullOrEmpty(r.Error), "zero-byte EOF should yield an error");
                Assert(string.IsNullOrEmpty(r.ExceptionRaw), "zero-byte EOF must not be an unhandled parse exception");
            });

            Run("ScanCoordinator allows one active scan and one coalesced pending; success resets scheduler", delegate
            {
                string dir = NewTempDir("coord-single");
                AppLog.Configure(dir);
                var gate = new ManualResetEvent(false);
                var started = new ManualResetEvent(false);
                int completions = 0;
                ScanCompletion first = null, second = null;
                var firstDone = new ManualResetEvent(false);
                var secondDone = new ManualResetEvent(false);
                var exec = new DelegateScanExecutor();
                exec.Body = delegate(int id, string trigger, CancellationToken ct, Action<long> warn, ScanPlan plan)
                {
                    started.Set();
                    gate.WaitOne(3000);
                    var r = new ScanExecutionResult { Status = "ok", ProcessExited = true, ExceptionCount = 0, FullScan = plan.FullScan };
                    r.Results.Add(new BatteryResult { Ok = true, Battery = 77, Protocol = "MC" });
                    return r;
                };
                var timings = new ScanTimings { WarnMs = 5000, HardTimeoutMs = 6000, RecoveryInitialMs = 5000, RecoveryMaxMs = 10000 };
                ScanCoordinator coord = null;
                coord = new ScanCoordinator(exec, timings, delegate(ScanCompletion c)
                {
                    int n = Interlocked.Increment(ref completions);
                    if (n == 1) { first = c; firstDone.Set(); }
                    else if (n == 2) { second = c; secondDone.Set(); }
                }, null);
                try
                {
                    coord.SetRecommendedIntervalMs(60000);
                    Assert(coord.Request("auto-1", false, true), "first request should start");
                    Assert(started.WaitOne(1500), "executor did not start");
                    for (int i = 0; i < 20; i++) Assert(!coord.Request("auto-spam-" + i, false), "in-flight background request must only coalesce");
                    Assert(exec.Calls == 1, "20 queued requests must not start extra executors, calls=" + exec.Calls);
                    gate.Set();
                    Assert(firstDone.WaitOne(2500), "first completion missing");
                    Assert(secondDone.WaitOne(2500), "one coalesced pending scan should run after first completes");
                    Assert(exec.Calls == 2, "expected original + one coalesced scan, calls=" + exec.Calls);
                    Assert(first.Succeeded && !first.Stale && first.FullScan, "first scan should apply normally");
                    Assert(second.Succeeded && second.Results.Count == 1 && second.Results[0].Battery == 77, "second result should succeed");
                    Assert(coord.NormalFailureStreak == 0 && coord.TimeoutFailureStreak == 0, "success must reset failure streaks");
                }
                finally
                {
                    coord.Pause();
                    AppLog.Configure(null);
                    DeleteTreeBestEffort(dir);
                }
            });

            Run("ScanCoordinator applies 2/5/10/30/60-style normal failure delays and manual bypass", delegate
            {
                string dir = NewTempDir("coord-normal-backoff");
                AppLog.Configure(dir);
                var done = new ManualResetEvent(false);
                var exec = new DelegateScanExecutor();
                exec.Body = delegate { return new ScanExecutionResult { Status = "error", ProcessExited = true, ErrorRaw = "synthetic normal failure" }; };
                int[] delays = { 100, 200, 400, 800, 1600 };
                var timings = new ScanTimings { WarnMs = 1000, HardTimeoutMs = 2000, NormalFailureDelaysMs = delays, RecoveryInitialMs = 120, RecoveryMaxMs = 240 };
                ScanCoordinator coord = null;
                coord = new ScanCoordinator(exec, timings, delegate { done.Set(); }, null);
                try
                {
                    coord.SetAutoEnabled(false);
                    for (int i = 0; i < delays.Length; i++)
                    {
                        done.Reset();
                        Assert(coord.Request("manual-" + i, true, false), "manual request " + i);
                        Assert(done.WaitOne(1500), "failure completion " + i);
                        Assert(coord.NormalFailureStreak == i + 1, "normal failure streak at " + i);
                        double remaining = (coord.NextAutoAllowedUtc - DateTime.UtcNow).TotalMilliseconds;
                        Assert(remaining > 0 && remaining <= delays[i] + 80, "normal delay at streak " + (i + 1) + " expected <= " + delays[i] + ", got " + remaining);
                    }
                    Assert(exec.Calls == 5 && coord.TimeoutFailureStreak == 0, "five normal failures recorded");
                }
                finally { coord.Pause(); AppLog.Configure(null); DeleteTreeBestEffort(dir); }
            });

            Run("ScanCoordinator timeout recovery grows 15-to-60-style; manual bypass; pause cancels without replacement", delegate
            {
                string dir = NewTempDir("coord-timeout-pause");
                AppLog.Configure(dir);
                var done = new ManualResetEvent(false);
                var exec = new DelegateScanExecutor();
                exec.Body = delegate { return new ScanExecutionResult { Status = "timeout", ProcessExited = true, ErrorRaw = "synthetic timeout" }; };
                var timings = new ScanTimings { WarnMs = 100, HardTimeoutMs = 500, RecoveryInitialMs = 120, RecoveryMaxMs = 240 };
                ScanCoordinator coord = null;
                coord = new ScanCoordinator(exec, timings, delegate { done.Set(); }, null);
                try
                {
                    coord.SetAutoEnabled(false);
                    Assert(coord.Request("initial-timeout", true, true), "first request");
                    Assert(done.WaitOne(1500), "timeout completion missing");
                    done.Reset();
                    Assert(!coord.Request("auto-disabled", false), "background request must not run while auto is off");
                    Assert(exec.Calls == 1, "disabled auto must not launch new work");
                    Assert(coord.TimeoutFailureStreak == 1, "timeout failure count");
                    long remaining = (long)(coord.NextAutoAllowedUtc - DateTime.UtcNow).TotalMilliseconds;
                    Assert(remaining > 0 && remaining <= 200, "first timeout recovery bounded, remaining=" + remaining);
                    Assert(coord.Request("manual", true, true), "manual refresh must bypass backoff");
                    Assert(done.WaitOne(1500), "manual completion missing");
                    Assert(exec.Calls == 2 && coord.TimeoutFailureStreak == 2, "manual timeout increments timeout streak");
                    remaining = (long)(coord.NextAutoAllowedUtc - DateTime.UtcNow).TotalMilliseconds;
                    Assert(remaining > 0 && remaining <= 320, "second timeout recovery bounded, remaining=" + remaining);
                }
                finally { coord.Pause(); AppLog.Configure(null); DeleteTreeBestEffort(dir); }

                var started = new ManualResetEvent(false);
                var canceledDone = new ManualResetEvent(false);
                var exec2 = new DelegateScanExecutor();
                exec2.Body = delegate(int id, string trigger, CancellationToken ct, Action<long> warn, ScanPlan plan)
                {
                    started.Set();
                    ct.WaitHandle.WaitOne(2500);
                    return new ScanExecutionResult { Status = ct.IsCancellationRequested ? "canceled" : "timeout", ProcessExited = true };
                };
                ScanCompletion canceled = null;
                ScanCoordinator coord2 = null;
                coord2 = new ScanCoordinator(exec2, new ScanTimings { WarnMs = 5000, HardTimeoutMs = 6000 }, delegate(ScanCompletion c)
                {
                    canceled = c; canceledDone.Set();
                }, null);
                Assert(coord2.Request("auto", false), "request for pause test");
                Assert(started.WaitOne(1000), "executor did not start for pause test");
                coord2.Pause();
                Assert(canceledDone.WaitOne(1500), "pause must complete canceled run");
                Assert(canceled.Status == "canceled" && !canceled.Succeeded, "canceled completion must be marked and never applied");
                Assert(!coord2.InFlight && exec2.Calls == 1, "pause must not enqueue replacement work");
            });

            Run("ProcessScanExecutor isolates worker: normal, hard timeout with warning, and cancellation", delegate
            {
                string worker = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FakeScanWorker.exe");
                Assert(File.Exists(worker), "FakeScanWorker.exe missing next to test runner: " + worker);
                string oldMode = Environment.GetEnvironmentVariable("FAKE_SCAN_MODE");
                try
                {
                    Environment.SetEnvironmentVariable("FAKE_SCAN_MODE", "ok");
                    var timings = new ScanTimings { WarnMs = 100, HardTimeoutMs = 400 };
                    var executor = new ProcessScanExecutor(worker, timings);
                    var ok = executor.Execute(501, "unit-ok", CancellationToken.None, null, new ScanPlan());
                    Assert(ok.Status == "ok" && ok.Results.Count == 1 && ok.Results[0].Battery == 77, "fake worker normal result: " + ok.Status + " " + ok.ErrorRaw);
                    Assert(ok.ProcessExited && string.IsNullOrEmpty(ok.ErrorRaw), "normal worker must exit cleanly");

                    Environment.SetEnvironmentVariable("FAKE_SCAN_MODE", "hang");
                    int warnings = 0;
                    var timeout = executor.Execute(502, "unit-timeout", CancellationToken.None, delegate(long age) { warnings++; }, new ScanPlan());
                    Assert(timeout.Status == "timeout" && timeout.ProcessExited && timeout.WarningIssued, "hung worker must be warned and killed");
                    Assert(warnings == 1, "warning callback should fire once, got " + warnings);
                    Assert(timeout.ParentElapsedMs < 2500, "hard timeout took too long: " + timeout.ParentElapsedMs);

                    var longTimings = new ScanTimings { WarnMs = 5000, HardTimeoutMs = 5000 };
                    var cancelExec = new ProcessScanExecutor(worker, longTimings);
                    ScanExecutionResult canceled = null;
                    var cts = new CancellationTokenSource();
                    var th = new Thread(delegate() { canceled = cancelExec.Execute(503, "unit-cancel", cts.Token, null, new ScanPlan()); });
                    th.IsBackground = true;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    th.Start();
                    Thread.Sleep(180);
                    cts.Cancel();
                    Assert(th.Join(2000), "canceled worker executor did not return");
                    sw.Stop();
                    Assert(canceled != null && canceled.Status == "canceled" && canceled.ProcessExited, "cancellation must kill and confirm worker exit");
                    Assert(sw.ElapsedMilliseconds < 2500, "cancellation took too long: " + sw.ElapsedMilliseconds);
                }
                finally { Environment.SetEnvironmentVariable("FAKE_SCAN_MODE", oldMode); }
            });

            Run("DeviceListenerManager overlaps reads, validates actual lengths, confirms cleanup and rejects old generation", delegate
            {
                var sink = new SignalSink();
                var manager = new DeviceListenerManager(sink.Add);
                using (var pipe = new SimulatedPipeDevice(1))
                {
                    var info = new HidInterfaceInfo { Path = pipe.ClientPath, Product = "SIM-LISTENER", InputLen = 64, DeviceId = "container:listener-device" };
                    Assert(manager.Start(new[] { info }), "listener set should start");
                    Assert(pipe.WaitForConnections(1, 1500), "listener did not connect to simulated device");
                    DeviceListener listener = null;
                    var wait = System.Diagnostics.Stopwatch.StartNew();
                    while (wait.ElapsedMilliseconds < 1500)
                    {
                        var snapshot = manager.SnapshotActive();
                        if (snapshot.Count == 1 && snapshot[0].Handle != null) { listener = snapshot[0]; break; }
                        Thread.Sleep(10);
                    }
                    Assert(listener != null, "active listener and SafeFileHandle not captured");
                    Assert(listener.Worker != null && listener.Worker.IsAlive, "listener worker thread not running");
                    int oldGeneration = listener.Generation;

                    byte[] short19 = new byte[19];
                    short19[0] = 0x4D; short19[1] = 1; short19[4] = 0; short19[5] = 6;
                    short19[9] = 0; short19[11] = 66; short19[18] = 0;
                    Assert(pipe.TryWriteToClient(0, short19), "write 19-byte listener frame");
                    Thread.Sleep(180);
                    Assert(sink.Count == 0, "19-byte 0x0600 frame must not produce push or refresh");

                    byte[] push20 = new byte[20];
                    Array.Copy(short19, push20, 19); push20[19] = 8;
                    Assert(pipe.TryWriteToClient(0, push20), "write 20-byte listener frame");
                    Assert(sink.WaitForCount(1, 1200), "20-byte valid 0x0600 frame should produce one push");
                    var s1 = sink.Snapshot()[0];
                    Assert(s1.IsPush && s1.Battery == 66 && s1.Charging == false && s1.ListenerGeneration == oldGeneration && s1.DeviceId == "container:listener-device", "push should carry actual battery/charge, generation and physical DeviceId");

                    byte[] refresh6 = new byte[6];
                    refresh6[0] = 0x4D; refresh6[1] = 1; refresh6[4] = 0; refresh6[5] = 7;
                    Assert(pipe.TryWriteToClient(0, refresh6), "write 6-byte generic frame");
                    Assert(sink.WaitForCount(2, 1200), "generic 6-byte frame should trigger refresh signal");
                    Assert(!sink.Snapshot()[1].IsPush, "generic frame signal should be refresh");

                    push20[11]=0; push20[18]=0; push20[19]=0;
                    Assert(pipe.TryWriteToClient(0,push20) && sink.WaitForCount(3,1200) && !sink.Snapshot()[2].IsPush,"ambiguous zero requests verification");
                    push20[18]=1; push20[19]=9;
                    Assert(pipe.TryWriteToClient(0,push20) && sink.WaitForCount(4,1200),"charge frame");
                    Assert(sink.Snapshot()[3].Charging==true && sink.Snapshot()[3].Battery==null,"charge edge without fake battery");
                    var stopSw = System.Diagnostics.Stopwatch.StartNew();
                    manager.Stop();
                    stopSw.Stop();
                    Assert(stopSw.ElapsedMilliseconds < 150, "UI-side Stop should only signal/cancel, took " + stopSw.ElapsedMilliseconds + "ms");
                    Assert(listener.StopRequested, "stop flag must be set synchronously");
                    Assert(manager.WaitForAllExited(2000), "listener thread did not exit after overlapped cancel");
                    Assert(listener.IsExited && listener.CleanupConfirmed && listener.Handle.IsClosed, "buffer/OVERLAPPED/event/handle cleanup not confirmed");
                    Assert(!listener.Worker.IsAlive, "old worker thread still alive");
                    Assert(manager.ActiveCount == 0 && manager.RetiringCount == 0, "listener must be removed only after confirmed exit");
                    Assert(!manager.IsActiveGeneration(oldGeneration), "old generation must no longer be accepted");
                    Assert(sink.Count == 4, "no callback may be raised after stop");
                }
            });

            Run("repeated simulated attach/detach leaves zero active or retiring listeners", delegate
            {
                var sink = new SignalSink();
                var manager = new DeviceListenerManager(sink.Add);
                for (int i = 0; i < 12; i++)
                {
                    using (var pipe = new SimulatedPipeDevice(1))
                    {
                        var info = new HidInterfaceInfo { Path = pipe.ClientPath, Product = "SIM-CYCLE", InputLen = 64 };
                        Assert(manager.Start(new[] { info }), "cycle start " + i);
                        Assert(pipe.WaitForConnections(1, 1200), "cycle connect " + i);
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        while (sw.ElapsedMilliseconds < 1000)
                        {
                            var s = manager.SnapshotActive();
                            if (s.Count == 1 && s[0].Handle != null) break;
                            Thread.Sleep(5);
                        }
                        var live = manager.SnapshotActive();
                        Assert(live.Count == 1 && live[0].Worker.IsAlive && live[0].Handle != null, "premature retirement " + i);
                        byte[] edge = new byte[20]; edge[0]=0x4d; edge[5]=6; edge[18]=1; edge[19]=9;
                        if (i >= 2) Assert(pipe.TryWriteToClient(0, edge) && sink.WaitForCount(i-1,1000), "lost first push "+i);
                        manager.Stop();
                        Assert(manager.WaitForAllExited(1800), "cycle listener exit " + i);
                        Assert(live[0].CleanupConfirmed && !live[0].Worker.IsAlive,"worker not reaped "+i);
                        Assert(manager.ActiveCount == 0 && manager.RetiringCount == 0, "cycle counts " + i);
                    }
                }
                Assert(sink.Count == 10, "two silent cycles and ten first pushes");
            });

            Run("only scan-confirmed battery interfaces are selected for listening", delegate
            {
                var ok = new BatteryResult { Ok = true, Path = "confirmed-path", InputLen = 64, Product = "OK" };
                var failed = new BatteryResult { Ok = false, Path = "failed-path", InputLen = 64, Product = "BAD" };
                var tooShort = new BatteryResult { Ok = true, Path = "short-path", InputLen = 19, Product = "SHORT" };
                var selected = ListenerSelection.Confirmed(new[] { ok, failed, tooShort });
                Assert(selected.Count == 1 && selected[0].Path == "confirmed-path", "only successfully queried, parsable interfaces may be listened");
            });

            Run("tray text stays within 63 chars, sanitizes controls, preserves battery/state/connection", delegate
            {
                string evil = new string('A', 90) + "\0\r\n\t Mouse\u0001Name";
                string text = TrayText.Build(evil, 87, "充电中 · 2.4G 无线");
                Assert(text.Length <= TrayText.MaxLength, "tray text overflow: " + text.Length);
                Assert(text.Contains("87% · 充电中 · 2.4G 无线"), "battery/state/connection must survive truncation: " + text);
                Assert(text.IndexOf('\0') < 0 && text.IndexOf('\r') < 0 && text.IndexOf('\n') < 0 && text.IndexOf('\u0001') < 0, "control characters must be removed");
                Assert(text.Contains("…"), "long device name should be visibly truncated");
                string disconnected = TrayText.Build("鼠标电量", -1, "未检测到设备");
                Assert(disconnected == "鼠标电量: 未检测到设备" && disconnected.Length <= 63, "short no-device text");
                Assert(TrayText.Build(new string('X', 100), -1, "接收器在线，但鼠标未开机或未配对").Contains("未配对"), "status must be preserved for offline devices");
            });

            Run("tray icon cache is reused and can be fully released on exit cleanup", delegate
            {
                MainForm.ClearIconCache();
                var a = MainForm.MakeIconPublic(50, false, false);
                var b = MainForm.MakeIconPublic(50, false, false);
                Assert(ReferenceEquals(a, b), "same battery/charge/full state should reuse cached icon");
                Assert(MainForm.IconCacheCount == 1, "cache should hold one icon, got " + MainForm.IconCacheCount);
                MainForm.ClearIconCache();
                Assert(MainForm.IconCacheCount == 0, "exit cleanup must clear icon cache");
            });

            Run("physical DeviceId prefers container, then reliable serial, and rejects placeholder serial", delegate
            {
                var a = new HidInterfaceInfo { Path = "path-a", Vid = 0x3837, Pid = 0x1018, ContainerId = "ABC123", SerialNumber = "0123456789" };
                var b = new HidInterfaceInfo { Path = "path-b", Vid = 0x3837, Pid = 0x1018, ContainerId = "abc123", SerialNumber = "0123456789" };
                Assert(a.ResolveDeviceId() == "container:abc123" && a.ResolveDeviceId() == b.ResolveDeviceId(), "same container should share physical id");
                var s1 = new HidInterfaceInfo { Path = "path-c", Vid = 0x3837, Pid = 0x1018, SerialNumber = "SN-REAL-7788" };
                var s2 = new HidInterfaceInfo { Path = "path-d", Vid = 0x3837, Pid = 0x1018, SerialNumber = "SN-REAL-7788" };
                Assert(s1.ResolveDeviceId().StartsWith("serial:3837:1018:SN-REAL-7788") && s1.ResolveDeviceId() == s2.ResolveDeviceId(), "reliable same serial should group");
                var p1 = new HidInterfaceInfo { Path = "path-e", Vid = 0x3837, Pid = 0x1018, SerialNumber = "0123456789" };
                var p2 = new HidInterfaceInfo { Path = "path-f", Vid = 0x3837, Pid = 0x1018, SerialNumber = "0123456789" };
                Assert(p1.ResolveDeviceId().StartsWith("path:") && p1.ResolveDeviceId() != p2.ResolveDeviceId(), "placeholder serial must fall back to distinct verified paths");
                var x = new HidInterfaceInfo { Path = "same", ContainerId = "container-X" };
                var y = new HidInterfaceInfo { Path = "same", ContainerId = "container-Y" };
                Assert(x.ResolveDeviceId() != y.ResolveDeviceId(), "different containers must never merge");
            });

            Run("battery push merges with charging scan and preserves last valid time", delegate {
                var reg = new DeviceRegistry(); var t = DateTime.UtcNow;
                var a = MakeResult("A","Mouse",83,false,0,"MC",1,"pA");
                reg.ApplyScan(new[]{a},null,true,1,t,t);
                var b = MakeResult("A","Mouse",84,false,1,"MC",1,"pA");
                reg.ApplyPush("A",85,null,t.AddSeconds(2),7);
                reg.ApplyScan(new[]{b},null,false,2,t.AddSeconds(1),t.AddSeconds(3));
                var d = reg.Selected;
                Assert(d.Battery==85 && d.Charging && d.LastValidBattery==85 && d.LastValidAtUtc==t.AddSeconds(2), "expected 85 charging");
            });

            Run("charge-only edge survives stale full scan, new battery accepted", delegate {
                var reg = new DeviceRegistry(); var t = DateTime.UtcNow;
                var a = MakeResult("A","Mouse",82,false,0,"MC",1,"pA");
                reg.ApplyScan(new[]{a},null,true,1,t,t);
                reg.ApplyPush("A",null,true,t.AddSeconds(2),7);
                Assert(reg.Selected.Kind==DeviceStatusKind.Charging,"render before scan");
                var b = MakeResult("A","Mouse",100,true,2,"MC",1,"pA");
                reg.ApplyScan(new[]{b},null,false,2,t.AddSeconds(1),t.AddSeconds(3));
                Assert(reg.Selected.Battery==100 && reg.Selected.Charging && !reg.Selected.Full,"charge conflict");
                Assert(!reg.ApplyPush("A",55,false,t.AddSeconds(4),6),"old generation");
                Assert(!reg.ApplyPush("A",55,false,t,7),"old timestamp");
            });

            Run("late topology cannot remove pushed device or resurrect removed one", delegate {
                var reg = new DeviceRegistry(); var t = DateTime.UtcNow;
                var a = MakeResult("A","Mouse",83,false,0,"MC",1,"pA");
                reg.ApplyScan(new[]{a},null,true,1,t,t);
                reg.ApplyPush("A",82,null,t.AddSeconds(2),7);
                reg.ApplyScan(null,null,true,2,t.AddSeconds(1),t.AddSeconds(3));
                Assert(reg.Count==1,"remove after new push");
                reg.ApplyScan(null,null,true,4,t.AddSeconds(4),t.AddSeconds(5));
                reg.ApplyScan(new[]{a},null,true,3,t,t.AddSeconds(6));
                Assert(reg.Count==0,"recreated by late scan");
            });

            Run("raw MC and E5 zero offline, LC zero valid, short reports rejected", delegate {
                string err; var mc = new BatteryResult();
                Assert(Mchose.ParseMcDeviceInfo(McFrame(21,0,1),21,mc,out err)==Mchose.McFrameKind.Valid && mc.MouseOffline,"mc zero");
                byte[] e = new byte[21]; e[0]=0x11; e[1]=0xf9;
                for(int i=2;i<21;i++) e[i]=255;
                e[2]^=0x37; e[3]^=0x38; e[4]^=1;
                var e5=Mchose.DecodeE5(e,new BatteryResult());
                Assert(e5.Ok && e5.MouseOffline && e5.Battery==0,"e5 zero");
                e[11]^=54;
                Assert(!Mchose.DecodeE5(e,new BatteryResult()).MouseOffline,"e5 positive");
                byte[] l = new byte[520]; l[0]=6; l[1]=0x87; l[9]=1;
                var lc=Mchose.DecodeLc(l,new BatteryResult(),new HidInterfaceInfo());
                Assert(lc.Ok && lc.Battery==0 && !lc.MouseOffline && lc.ChargeStatus==1,"lc zero");
                Assert(!Mchose.DecodeE5(new byte[12],new BatteryResult()).Ok && !Mchose.DecodeLc(new byte[9],new BatteryResult(),new HidInterfaceInfo()).Ok,"bounds");
            });

            Run("offline cadence overrides low battery, charge probes bounded and cancellable", delegate {
                Assert(RefreshPolicy.Choose(true,true,0,false,true)==60000,"sleep cadence");
                var probe = new ChargeProbe(); var t=DateTime.UtcNow;
                probe.Arm(t);
                foreach (int delay in new[]{600,1100,1800}) {
                    probe.Arm(t); probe.Completed("manual");
                    Assert(probe.Interval(30000,t)==delay,"probe delay");
                    probe.Completed("auto");
                }
                Assert(probe.Interval(30000,t)==30000,"return to idle");
                probe.Arm(t); Assert(probe.Interval(5000,t.AddSeconds(7))==5000,"expired");
                probe.Arm(t.AddSeconds(8)); probe.Stop();
                Assert(probe.Interval(5000,t.AddSeconds(8))==5000,"stop");
            });

            Run("two consecutive misses of B force discovery even while A succeeds", delegate {
                var done=new AutoResetEvent(false); var plans=new List<bool>();
                var exec=new DelegateScanExecutor();
                exec.Body=delegate(int id,string trigger,CancellationToken ct,Action<long> warn,ScanPlan plan) {
                    plans.Add(plan.FullScan);
                    var x=new ScanExecutionResult { Status="ok", ProcessExited=true };
                    x.Results.Add(MakeResult("A","Mouse",80,false,0,"MC",1,"pA"));
                    if (id==2 || plan.FullScan) x.Results.Add(MakeResult("B","Mouse",30,false,0,"MC",1,"pB"));
                    else x.Attempts.Add(MakeFailedAttempt("B","Mouse","pB","busy"));
                    return x;
                };
                var c=new ScanCoordinator(exec,new ScanTimings(),delegate{done.Set();},null);
                try {
                    c.SetAutoEnabled(false);
                    c.SetKnownTargets(new List<HidInterfaceInfo>{new HidInterfaceInfo{DeviceId="A",Path="pA"},new HidInterfaceInfo{DeviceId="B",Path="pB"}});
                    for(int i=0;i<6;i++) Assert(c.Request("manual",true,false) && done.WaitOne(1500),"timeout");
                    Assert(plans.SequenceEqual(new[]{false,false,false,false,true,false}),"recovery sequence "+string.Join(",",plans));
                } finally { c.Pause(); done.Dispose(); }
            });

            Run("DeviceRegistry selects independently, routes push by DeviceId and keeps hidden selection", delegate
            {
                var reg = new DeviceRegistry();
                DateTime t = DateTime.UtcNow;
                var a = MakeResult("container:A", "SameMouse", 83, false, 0, "MC", 1, "pA");
                var b = MakeResult("container:B", "SameMouse", 24, false, 0, "MC", 1, "pB");
                var rep = reg.ApplyScan(new[] { a, b }, new[] { a, b }, true, 10, t, t.AddMilliseconds(5));
                Assert(reg.Count == 2 && rep.Added == 2 && rep.ListChanged, "two same-model physical devices must both be retained");
                Assert(reg.OrderedDevices()[0].DisplayLabel == "SameMouse (#1)" && reg.OrderedDevices()[1].DisplayLabel == "SameMouse (#2)", "duplicate product names need stable distinguish labels");
                Assert(reg.SelectedDeviceId == "container:A", "first device selected by default");
                Assert(reg.Select("container:B") && reg.SelectedDeviceId == "container:B" && reg.Selected.Battery == 24, "select B explicitly");

                DateTime pushTime = t.AddSeconds(1);
                Assert(reg.ApplyPush("container:A", 90, null, pushTime, 7), "push for A should apply to A");
                Assert(reg.Find("container:A").Battery == 90 && reg.Find("container:B").Battery == 24, "push for A must not mutate B");
                Assert(reg.SelectedDeviceId == "container:B" && reg.Selected.Battery == 24, "selected B must remain selected after A reports");

                var a2 = MakeResult("container:A", "SameMouse", 85, false, 0, "MC", 1, "pA");
                var b2 = MakeResult("container:B", "SameMouse", 25, false, 0, "MC", 1, "pB");
                var rep2 = reg.ApplyScan(new[] { a2, b2 }, new[] { a2, b2 }, true, 11, t.AddSeconds(2), t.AddSeconds(2.1));
                Assert(!rep2.ListChanged, "same device list must not rebind combo");
                Assert(reg.SelectedDeviceId == "container:B" && reg.Selected.Battery == 25, "selected B survives full scan and hidden window state");
                Assert(reg.OrderedDevices()[0].DisplayLabel == "SameMouse (#1)" && reg.OrderedDevices()[1].DisplayLabel == "SameMouse (#2)", "labels stable across scans");
            });

            Run("per-device push supersedes only that device's old scan; other devices still update", delegate
            {
                var reg = new DeviceRegistry();
                DateTime t = DateTime.UtcNow;
                var a = MakeResult("container:A", "A", 83, false, 0, "MC", 1, "pA");
                var b = MakeResult("container:B", "B", 24, false, 0, "MC", 1, "pB");
                reg.ApplyScan(new[] { a, b }, new[] { a, b }, true, 20, t, t.AddMilliseconds(5));
                DateTime scanStarted = t.AddSeconds(2);
                DateTime pushAt = t.AddSeconds(2.5);
                Assert(reg.ApplyPush("container:A", 90, null, pushAt, 8), "fresh A push");
                var oldA = MakeResult("container:A", "A", 83, false, 0, "MC", 1, "pA");
                var newB = MakeResult("container:B", "B", 25, false, 0, "MC", 1, "pB");
                var rep = reg.ApplyScan(new[] { oldA, newB }, new[] { oldA, newB }, true, 21, scanStarted, t.AddSeconds(3));
                Assert(reg.Find("container:A").Battery == 90 && rep.StaleSkipped == 1, "A push newer than scan start must win for A only");
                Assert(reg.Find("container:B").Battery == 25, "B without newer push must still take scan result");
            });

            Run("battery-only push preserves Full at 100%; charging transitions and below-100 clear it", delegate
            {
                var reg = new DeviceRegistry();
                DateTime t = DateTime.UtcNow;
                int step = 0;
                Func<DateTime> tick = delegate { step++; return t.AddSeconds(step); };
                var full = MakeResult("dev:F", "MouseF", 100, true, 2, "MC", 1, "pF");
                reg.ApplyScan(new[] { full }, new[] { full }, true, 30, tick(), tick());
                Assert(reg.Selected.Kind == DeviceStatusKind.Full && reg.Selected.Full && !reg.Selected.Charging, "scan full state");
                Assert(reg.ApplyPush("dev:F", 100, null, tick(), 1), "battery-only 100 push");
                Assert(reg.Selected.Kind == DeviceStatusKind.Full && reg.Selected.Full, "battery-only push at 100% must preserve Full");
                Assert(reg.ApplyPush("dev:F", 99, null, tick(), 1), "battery-only 99 push");
                Assert(!reg.Selected.Full && reg.Selected.Kind == DeviceStatusKind.Discharging, "below 100% must clear Full");
                var fullAgain = MakeResult("dev:F", "MouseF", 100, true, 2, "MC", 1, "pF");
                reg.ApplyScan(new[] { fullAgain }, new[] { fullAgain }, true, 31, tick(), tick());
                Assert(reg.Selected.Full, "scan restores full");
                Assert(reg.ApplyPush("dev:F", null, true, tick(), 1), "charging=true push");
                Assert(reg.Selected.Kind == DeviceStatusKind.Charging && reg.Selected.Charging && !reg.Selected.Full, "charging clears Full");
                var fullThird = MakeResult("dev:F", "MouseF", 100, true, 2, "MC", 1, "pF");
                reg.ApplyScan(new[] { fullThird }, new[] { fullThird }, true, 32, tick(), tick());
                Assert(reg.Selected.Full, "scan restores full before charge-stop push");
                Assert(reg.ApplyPush("dev:F", null, false, tick(), 1), "charging=false push at 100");
                Assert(reg.Selected.Full && reg.Selected.Kind == DeviceStatusKind.Full, "charge stop at 100% should not erase full on a battery-only/charge-only merge");
                Assert(!reg.ApplyPush("dev:UNKNOWN", 50, null, tick(), 1), "unknown source id must be ignored");
                Assert(reg.Count == 1 && reg.Selected.Full, "unknown push must not create or alter a device");
                Assert(reg.Selected.FullUpdatedAtUtc > DateTime.MinValue && reg.Selected.BatteryUpdatedAtUtc > DateTime.MinValue, "per-field timestamps must be kept");
            });

            Run("zero handling: MC/E5 zero is offline, LC zero is valid, offline keeps last valid, partial failure marks read error", delegate
            {
                var reg = new DeviceRegistry();
                DateTime t = DateTime.UtcNow;
                var mcZero = MakeResult("dev:A", "MouseA", 0, false, 0, "MC", 1, "pA");
                mcZero.MouseOffline = true;
                reg.ApplyScan(new[] { mcZero }, new[] { mcZero }, true, 40, t, t.AddMilliseconds(5));
                Assert(reg.Selected.Kind == DeviceStatusKind.Offline && !reg.Selected.IsBatteryVisible && reg.Selected.LastValidBattery == -1, "MC zero must be offline, not 0% valid");
                var lcZero = MakeResult("dev:LC", "MouseLC", 0, false, 0, "LC", 0, "pLC");
                reg.ApplyScan(new[] { lcZero }, new[] { lcZero }, true, 41, t.AddSeconds(1), t.AddSeconds(1.1));
                Assert(reg.Count == 1 && reg.Selected.Kind == DeviceStatusKind.NotCharging && reg.Selected.IsBatteryVisible && reg.Selected.Battery == 0, "LC zero must remain valid 0%");
                var a83 = MakeResult("dev:A", "MouseA", 83, false, 0, "MC", 1, "pA");
                reg.ApplyScan(new[] { a83 }, new[] { a83 }, true, 42, t.AddSeconds(2), t.AddSeconds(2.1));
                var aOffline = MakeResult("dev:A", "MouseA", 0, false, 0, "MC", 1, "pA"); aOffline.MouseOffline = true;
                reg.ApplyScan(new[] { aOffline }, new[] { aOffline }, true, 43, t.AddSeconds(3), t.AddSeconds(3.1));
                Assert(reg.Selected.Kind == DeviceStatusKind.Offline && reg.Selected.LastValidBattery == 83 && reg.Selected.LastValidAtUtc > DateTime.MinValue, "offline should retain last valid battery/time for UI");
                var fail = MakeFailedAttempt("dev:A", "MouseA", "pA", "读取响应超时");
                var repFail = reg.ApplyScan(new BatteryResult[0], new[] { fail }, false, 44, t.AddSeconds(4), t.AddSeconds(4.1));
                Assert(reg.Count == 1 && reg.Selected.Kind == DeviceStatusKind.ReadError && repFail.Failed == 1, "partial failure must mark existing device read error, not remove it");
                Assert(reg.Selected.LastValidBattery == 83 && !reg.Selected.IsBatteryVisible, "read error keeps last valid without showing stale percent as current");
                var a84 = MakeResult("dev:A", "MouseA", 84, false, 0, "MC", 1, "pA");
                reg.ApplyScan(new[] { a84 }, new[] { a84 }, false, 45, t.AddSeconds(5), t.AddSeconds(5.1));
                Assert(reg.Selected.Kind == DeviceStatusKind.Discharging && reg.Selected.Battery == 84 && reg.Selected.LastValidBattery == 84, "successful partial scan recovers from read error");
            });

            Run("full scan removes absent device, stale push for removed id ignored, selection moves only if needed", delegate
            {
                var reg = new DeviceRegistry();
                DateTime t = DateTime.UtcNow;
                var a = MakeResult("dev:A", "Mouse", 83, false, 0, "MC", 1, "pA");
                var b = MakeResult("dev:B", "Mouse", 24, false, 0, "MC", 1, "pB");
                reg.ApplyScan(new[] { a, b }, new[] { a, b }, true, 50, t, t.AddMilliseconds(5));
                reg.Select("dev:B");
                var fast = reg.ApplyScan(new BatteryResult[0], new[] { MakeFailedAttempt("dev:A", "Mouse", "pA", "busy") }, false, 51, t.AddSeconds(1), t.AddSeconds(1.1));
                Assert(reg.Count == 2 && reg.SelectedDeviceId == "dev:B" && reg.Find("dev:A").Kind == DeviceStatusKind.ReadError, "partial miss must not remove either device or change selection");
                var a2 = MakeResult("dev:A", "Mouse", 84, false, 0, "MC", 1, "pA");
                var full = reg.ApplyScan(new[] { a2 }, new[] { a2 }, true, 52, t.AddSeconds(2), t.AddSeconds(2.1));
                Assert(reg.Count == 1 && full.Removed == 1 && reg.SelectedDeviceId == "dev:A" && full.SelectionChanged && full.ListChanged, "full scan removes B and moves selection to remaining A");
                Assert(!reg.ApplyPush("dev:B", 50, null, t.AddSeconds(3), 1), "stale push from removed B must be ignored");
                Assert(reg.Selected.Battery == 84 && reg.Selected.DisplayLabel == "Mouse", "remaining device unaffected");
            });

            Run("RefreshPolicy implements PDF smart intervals and charging/low-battery priority", delegate
            {
                Assert(RefreshPolicy.Choose(true, false, -1, false) == RefreshPolicy.NoDeviceMs, "no device interval");
                Assert(RefreshPolicy.Choose(true, true, 50, false) == RefreshPolicy.ForegroundMs, "window open 5-10s");
                Assert(RefreshPolicy.Choose(false, true, 50, false) == RefreshPolicy.BackgroundMs, "background 30-60s");
                Assert(RefreshPolicy.Choose(false, true, 50, true) == RefreshPolicy.ChargingMs, "charging 10-15s even in background");
                Assert(RefreshPolicy.Choose(true, true, 80, true) == RefreshPolicy.ChargingMs, "charging overrides foreground");
                Assert(RefreshPolicy.Choose(false, true, 19, false) == RefreshPolicy.LowBatteryMs, "below 20% uses 15s");
                Assert(RefreshPolicy.Choose(false, true, 20, false) == RefreshPolicy.BackgroundMs, "20% is not below threshold");
                Assert(RefreshPolicy.Choose(false, true, 84, true) == RefreshPolicy.ChargingMs, "full with stale charging flag is not charging");
            });

            Run("ScanCoordinator reuses known interfaces for partial scans and forces full after failure", delegate
            {
                string dir = NewTempDir("coord-plans");
                AppLog.Configure(dir);
                var done = new ManualResetEvent(false);
                var plans = new List<ScanPlan>();
                bool fail = false;
                var exec = new DelegateScanExecutor();
                exec.Body = delegate(int id, string trigger, CancellationToken ct, Action<long> warn, ScanPlan plan)
                {
                    lock (plans) plans.Add(plan);
                    if (fail) return new ScanExecutionResult { Status = "error", ProcessExited = true, ErrorRaw = "forced failure" };
                    var r = new ScanExecutionResult { Status = "ok", ProcessExited = true, FullScan = plan.FullScan };
                    r.Results.Add(MakeResult("dev:A", "Mouse", 84, false, 0, "MC", 1, "pA"));
                    return r;
                };
                ScanCoordinator coord = null;
                coord = new ScanCoordinator(exec, new ScanTimings { WarnMs = 1000, HardTimeoutMs = 2000, NormalFailureDelaysMs = new[] { 5000 } }, delegate { done.Set(); }, null);
                try
                {
                    coord.SetAutoEnabled(false);
                    coord.SetKnownTargets(new List<HidInterfaceInfo> { new HidInterfaceInfo { Path = "pA", DeviceId = "dev:A", InputLen = 64 } });
                    Assert(coord.Request("startup", true, true) && done.WaitOne(1500), "full startup"); done.Reset();
                    Assert(plans[0].FullScan, "startup must full enumerate");
                    Assert(coord.Request("fast", true, false) && done.WaitOne(1500), "fast manual"); done.Reset();
                    Assert(!plans[1].FullScan && plans[1].Targets.Count == 1 && plans[1].Targets[0].Path == "pA", "subsequent scan should reuse known interface");
                    fail = true;
                    Assert(coord.Request("failing-fast", true, false) && done.WaitOne(1500), "normal failure"); done.Reset();
                    Assert(!plans[2].FullScan, "failure scan itself was still partial");
                    fail = false;
                    Assert(coord.Request("after-failure", true, false) && done.WaitOne(1500), "recovery full");
                    Assert(plans[3].FullScan, "after consecutive failure the next scan must full enumerate");
                }
                finally { coord.Pause(); AppLog.Configure(null); DeleteTreeBestEffort(dir); }
            });

            Run("ScanCoordinator keeps one cancellable delayed empty retry and only retries once per empty streak", delegate
            {
                string dir = NewTempDir("coord-empty-retry");
                AppLog.Configure(dir);
                int calls = 0, completions = 0;
                var second = new ManualResetEvent(false);
                ScanCompletion c1 = null, c2 = null;
                var exec = new DelegateScanExecutor();
                exec.Body = delegate(int id, string trigger, CancellationToken ct, Action<long> warn, ScanPlan plan)
                {
                    Interlocked.Increment(ref calls);
                    return new ScanExecutionResult { Status = "empty", ProcessExited = true, FullScan = plan.FullScan };
                };
                ScanCoordinator coord = null;
                coord = new ScanCoordinator(exec, new ScanTimings { WarnMs = 1000, HardTimeoutMs = 2000, EmptyRetryDelayMs = 150 }, delegate(ScanCompletion c)
                {
                    int n = Interlocked.Increment(ref completions);
                    if (n == 1) c1 = c; else if (n == 2) { c2 = c; second.Set(); }
                }, null);
                try
                {
                    coord.SetRecommendedIntervalMs(10000);
                    coord.SetKnownTargets(new List<HidInterfaceInfo> { new HidInterfaceInfo { Path = "pA", DeviceId = "dev:A", InputLen = 64 } });
                    Assert(coord.Request("startup-empty", true, true), "first empty scan should start");
                    Assert(second.WaitOne(2000), "one delayed empty retry should fire");
                    Assert(calls == 2, "exactly one retry, calls=" + calls);
                    Assert(c1 != null && c1.EmptyRetryScheduled && c1.Succeeded, "first empty completion marks retry scheduled");
                    Assert(c2 != null && !c2.EmptyRetryScheduled && c2.FullScan, "second empty must not schedule another retry and should be full");
                    Thread.Sleep(300);
                    Assert(calls == 2, "no further empty retry after second empty, calls=" + calls);
                }
                finally { coord.Pause(); AppLog.Configure(null); DeleteTreeBestEffort(dir); }
            });

            Run("automatic cadence timer serializes scans with no overlap", delegate
            {
                string dir = NewTempDir("coord-auto-cadence");
                AppLog.Configure(dir);
                int calls = 0, concurrent = 0, maxConcurrent = 0;
                var exec = new DelegateScanExecutor();
                exec.Body = delegate
                {
                    Interlocked.Increment(ref calls);
                    int c = Interlocked.Increment(ref concurrent);
                    int observed;
                    do { observed = maxConcurrent; } while (observed < c && Interlocked.CompareExchange(ref maxConcurrent, c, observed) != observed);
                    Thread.Sleep(30);
                    Interlocked.Decrement(ref concurrent);
                    var r = new ScanExecutionResult { Status = "ok", ProcessExited = true };
                    r.Results.Add(MakeResult("dev:A", "Mouse", 80, false, 0, "MC", 1, "pA"));
                    return r;
                };
                ScanCoordinator coord = new ScanCoordinator(exec, new ScanTimings { WarnMs = 1000, HardTimeoutMs = 2000 }, null, null);
                try
                {
                    coord.SetRecommendedIntervalMs(150);
                    Assert(coord.Request("startup", true, true), "startup");
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < 2000 && Volatile.Read(ref calls) < 3) Thread.Sleep(15);
                    coord.Pause();
                    Assert(calls >= 3, "auto timer should run repeated scans, calls=" + calls);
                    Assert(maxConcurrent == 1, "scans must never overlap, maxConcurrent=" + maxConcurrent);
                }
                finally { coord.Pause(); AppLog.Configure(null); DeleteTreeBestEffort(dir); }
            });

            Run("FF01 subtype 02 captured charge reports, bounds and unrelated reports", delegate {
                var dev = new HidInterfaceInfo { Vid=0x3837,UsagePage=0xFF01 };
                byte[] edge = new byte[64];
                byte[] header = {0x4D,1,1,13,0,6,0,0,0,2};
                Array.Copy(header,edge,header.Length);
                edge[20]=1; edge[21]=9;
                for(int n=0;n<22;n++) Assert(!DeviceListener.DecodeChargeEdge(dev,edge,n).HasValue,"short "+n);
                Assert(DeviceListener.DecodeChargeEdge(dev,edge,64)==true,"on");
                edge[21]=8;
                Assert(!DeviceListener.DecodeChargeEdge(dev,edge,64).HasValue,"mismatched code");
                edge[20]=0;
                Assert(DeviceListener.DecodeChargeEdge(dev,edge,22)==false,"off");
                dev.UsagePage=0xFF0B;
                Assert(!DeviceListener.DecodeChargeEdge(dev,edge,64).HasValue,"wrong interface");
            });

            Run("MC charge-only HID push updates hidden tray before calibration", delegate {
                var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                using (var pipe = new SimulatedPipeDevice(1))
                using (var form = new MainForm(true, AppSettingsStore.InMemory()))
                {
                    var handle = form.Handle;
                    var coord = (ScanCoordinator)typeof(MainForm).GetField("scanCoordinator",flags).GetValue(form);
                    var tray = (NotifyIcon)typeof(MainForm).GetField("tray",flags).GetValue(form);
                    var label = (Label)typeof(MainForm).GetField("lblStatus",flags).GetValue(form);
                    coord.Pause(); // No scan can supply the new status.
                    try {
                        var c = new ScanCompletion { ScanId=1, Succeeded=true, FullScan=true, ScanStartedUtc=DateTime.UtcNow };
                        c.Results.Add(MakeResult("A","Mouse",83,false,0,"MC",1,pipe.ClientPath));
                        typeof(MainForm).GetMethod("ApplyScanCompletion",flags).Invoke(form,new object[]{c});
                        Assert(pipe.WaitForConnections(1,1500),"listener missing");
                        byte[] frame=new byte[20]; frame[0]=0x4d; frame[5]=6; frame[18]=1; frame[19]=9;
                        var watch=System.Diagnostics.Stopwatch.StartNew();
                        Assert(pipe.TryWriteToClient(0,frame),"push write");
                        while (!tray.Text.Contains("充电中") && watch.ElapsedMilliseconds<1000) {
                            Application.DoEvents(); Thread.Sleep(2);
                        }
                        Assert(tray.Text.Contains("83%") && tray.Text.Contains("充电中") && label.Text.Contains("充电中"),"charge missing: "+tray.Text);
                        watch.Stop();
                        foreach(bool on in new[]{false,true,false}) {
                            var raw=new byte[64];
                            byte[] header={0x4D,1,1,13,0,6,0,0,0,2};
                            Array.Copy(header,raw,header.Length);
                            raw[20]=(byte)(on?1:0); raw[21]=(byte)(on?9:8);
                            var sw=System.Diagnostics.Stopwatch.StartNew();
                            Assert(pipe.TryWriteToClient(0,raw),"FF01 write");
                            string expected=on?"充电中":"放电中";
                            while(!tray.Text.Contains(expected) && sw.ElapsedMilliseconds<1000) {Application.DoEvents(); Thread.Sleep(2);}
                            Assert(tray.Text.Contains(expected) && label.Text.Contains(expected) && tray.Text.Contains("83%"),"FF01 state "+tray.Text);
                            Console.WriteLine("FF01 replay charging="+on+" UI ms="+sw.ElapsedMilliseconds);
                        }
                        Console.WriteLine("Simulated HID write to UI and tray: "+watch.ElapsedMilliseconds+" ms");
                    } finally {
                        typeof(MainForm).GetMethod("OnFormClosing",flags,null,new[]{typeof(object),typeof(FormClosingEventArgs)},null)
                            .Invoke(form,new object[]{form,new FormClosingEventArgs(CloseReason.UserClosing,false)});
                    }
                }
            });

            Run("MainForm hidden selection stays on B when A pushes; unchanged list is not rebound or redrawn", delegate
            {
                string dir = NewTempDir("ui-selection");
                AppLog.Configure(dir);
                MainForm form = null;
                try
                {
                    form = new MainForm(true, AppSettingsStore.InMemory());
                    var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                    var apply = typeof(MainForm).GetMethod("ApplyScanCompletion", flags);
                    var render = typeof(MainForm).GetMethod("RenderSelected", flags);
                    var close = typeof(MainForm).GetMethod("OnFormClosing", flags, null,
                        new[] { typeof(object), typeof(FormClosingEventArgs) }, null);
                    var regField = typeof(MainForm).GetField("registry", flags);
                    var comboField = typeof(MainForm).GetField("cboDevice", flags);
                    var trayField = typeof(MainForm).GetField("tray", flags);
                    var sigField = typeof(MainForm).GetField("lastRenderedSignature", flags);
                    var reg = (DeviceRegistry)regField.GetValue(form);
                    var combo = (ComboBox)comboField.GetValue(form);
                    var tray = (NotifyIcon)trayField.GetValue(form);
                    DateTime t = DateTime.UtcNow;
                    var a = MakeResult("container:A", "SameMouse", 83, false, 0, "MC", 1, Path.Combine(dir, "missing-A"));
                    var b = MakeResult("container:B", "SameMouse", 24, false, 0, "MC", 1, Path.Combine(dir, "missing-B"));
                    var c1 = new ScanCompletion { ScanId = 1, Trigger = "test", Status = "ok", Succeeded = true, FullScan = true, ScanStartedUtc = t.AddSeconds(-1) };
                    c1.Results.Add(a); c1.Results.Add(b); c1.Attempts.Add(a); c1.Attempts.Add(b);
                    apply.Invoke(form, new object[] { c1 });
                    Assert(reg.Count == 2 && combo.Items.Count == 2 && combo.SelectedIndex == 0, "two devices populated; first selected");
                    object item0 = combo.Items[0], item1 = combo.Items[1];
                    combo.SelectedIndex = 1;
                    Assert(reg.SelectedDeviceId == "container:B" && tray.Text.Contains("24%") && tray.Text.Contains("(#2)"), "selecting B updates selected state and tray: " + tray.Text);
                    string sigBefore = (string)sigField.GetValue(form);
                    var a2 = MakeResult("container:A", "SameMouse", 85, false, 0, "MC", 1, Path.Combine(dir, "missing-A"));
                    var b2 = MakeResult("container:B", "SameMouse", 24, false, 0, "MC", 1, Path.Combine(dir, "missing-B"));
                    var c2 = new ScanCompletion { ScanId = 2, Trigger = "test", Status = "ok", Succeeded = true, FullScan = true, ScanStartedUtc = t.AddSeconds(1) };
                    c2.Results.Add(a2); c2.Results.Add(b2); c2.Attempts.Add(a2); c2.Attempts.Add(b2);
                    apply.Invoke(form, new object[] { c2 });
                    Assert(combo.Items.Count == 2 && ReferenceEquals(combo.Items[0], item0) && ReferenceEquals(combo.Items[1], item1), "same device list must keep combo item bindings");
                    Assert(combo.SelectedIndex == 1 && reg.SelectedDeviceId == "container:B", "selection stays B after scan refresh");
                    string sigAfterSame = (string)sigField.GetValue(form);
                    Assert(sigBefore == sigAfterSame, "B display unchanged: no battery panel redraw signature churn");

                    // Simulate A reporting while the form/window is hidden. Tray must still represent B.
                    Assert(reg.ApplyPush("container:A", 90, null, DateTime.UtcNow, 3), "push A applies to A cache only");
                    render.Invoke(form, null);
                    Assert(reg.SelectedDeviceId == "container:B" && reg.Selected.Battery == 24, "hidden window still selects B");
                    Assert(tray.Text.Contains("24%") && !tray.Text.Contains("90%"), "tray must stay on B after A reports: " + tray.Text);
                    Assert((string)sigField.GetValue(form) == sigBefore, "A push must not redraw B's battery panel");
                    Assert(reg.Find("container:A").Battery == 90, "A cache still updated for future selection");
                    close.Invoke(form, new object[] { form, new FormClosingEventArgs(CloseReason.UserClosing, false) });
                    form.Dispose();
                    form = null;
                }
                finally
                {
                    if (form != null) { try { form.Dispose(); } catch { } }
                    AppLog.Configure(null);
                    DeleteTreeBestEffort(dir);
                }
            });

            Run("worker partial plan round-trips targets and attempts over binary protocol", delegate
            {
                string worker = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FakeScanWorker.exe");
                string oldMode = Environment.GetEnvironmentVariable("FAKE_SCAN_MODE");
                try
                {
                    Environment.SetEnvironmentVariable("FAKE_SCAN_MODE", "targets");
                    var plan = new ScanPlan { FullScan = false };
                    plan.Targets.Add(new HidInterfaceInfo { Path = "pipe-target-A", Product = "FakeMouse", Vid = 0x3837, Pid = 0x1018, InputLen = 64, OutputLen = 64, FeatureLen = 64, UsagePage = 0xFF01, DeviceId = "container:A", ContainerId = "A" });
                    var executor = new ProcessScanExecutor(worker, new ScanTimings { WarnMs = 1500, HardTimeoutMs = 3000 });
                    var ok = executor.Execute(701, "fast-unit", CancellationToken.None, null, plan);
                    Assert(ok.Status == "ok" && !ok.FullScan && ok.Results.Count == 1 && ok.Attempts.Count == 1, "fast worker result metadata");
                    Assert(ok.Results[0].DeviceId == "container:A" && ok.Results[0].Battery == 88 && ok.Results[0].Endpoints.Count == 1, "fast worker must echo target identity and endpoint");
                    Assert(ok.Attempts[0].DeviceId == "container:A" && ok.Attempts[0].Ok, "attempt list serialized");

                    Environment.SetEnvironmentVariable("FAKE_SCAN_MODE", "targetfail");
                    var failed = executor.Execute(702, "fast-fail", CancellationToken.None, null, plan);
                    Assert(failed.Status == "empty" && failed.Results.Count == 0 && failed.Attempts.Count == 1 && !failed.Attempts[0].Ok, "failure attempts survive fast worker protocol");
                    Assert(failed.Attempts[0].Error == "FAKE-TARGET-FAILURE" && failed.Attempts[0].DeviceId == "container:A", "failed attempt identity/error preserved");
                }
                finally { Environment.SetEnvironmentVariable("FAKE_SCAN_MODE", oldMode); }
            });

            Beta01Tests.RunAll(Run);
            Beta02Tests.RunAll(Run);
            Beta03Tests.RunAll(Run);

            Console.WriteLine();
            Run("five battery color boundaries and icon cache", delegate {
                var method=typeof(MainForm).GetMethod("LevelColor",BindingFlags.Static|BindingFlags.NonPublic);
                int[] values={0,5,6,15,16,30,31,59,60,99,100};
                string[] colors={"FF5252","FF5252","FB923C","FB923C","FBBF24","FBBF24","2DD4BF","2DD4BF","4ADE80","4ADE80","4ADE80"};
                for(int i=0;i<values.Length;i++){
                    var c=(System.Drawing.Color)method.Invoke(null,new object[]{values[i]});
                    Assert((c.ToArgb()&0xffffff).ToString("X6")==colors[i],"color "+values[i]);
                    Assert(MainForm.MakeIconPublic(values[i],false,false)!=null,"icon "+values[i]);
                }
                Assert(MainForm.MakeIconPublic(100,false,true)!=null && MainForm.MakeIconPublic(90,true,false)!=null,"state icons");
                MainForm.ClearIconCache();
            });

            Console.WriteLine("passed=" + passed + " failed=" + failures.Count);
            foreach (string f in failures) Console.WriteLine("--- " + f);
            return failures.Count == 0 ? 0 : 1;
        }
    }
}



