using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

// 只在 GUI 父进程与 --scan-worker 辅助进程之间使用的本地二进制协议。
internal sealed class ScanWorkerPayload
{
    public int ScanId;
    public string Status = "error"; // ok / empty / error
    public long WorkerElapsedMs;
    public int ExceptionCount;
    public string ErrorRaw = "";
    public string ErrorType = "";
    public string ErrorMessage = "";
    public List<string> DeviceExceptions = new List<string>();
    public List<string> Debug = new List<string>();
    public List<BatteryResult> Results = new List<BatteryResult>();
    public List<BatteryResult> Attempts = new List<BatteryResult>();

    private const int Magic = 0x42535331; // BSS1
    private const int Version = 2;
    private const int MaxItems = 10000;
    private const int MaxStringBytes = 4 * 1024 * 1024;

    public static void Write(string path, ScanWorkerPayload p)
    {
        string dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var w = new BinaryWriter(fs, new UTF8Encoding(false)))
            {
                w.Write(Magic); w.Write(Version);
                w.Write(p.ScanId); w.Write(p.Status ?? "error");
                w.Write(p.WorkerElapsedMs); w.Write(p.ExceptionCount); w.Write(p.ErrorRaw ?? "");
                w.Write(p.ErrorType ?? ""); w.Write(p.ErrorMessage ?? "");
                WriteStrings(w, p.DeviceExceptions);
                WriteStrings(w, p.Debug);
                WriteBatteryList(w, p.Results);
                WriteBatteryList(w, p.Attempts);
                w.Flush(); fs.Flush(true);
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    public static ScanWorkerPayload Read(string path)
    {
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var r = new BinaryReader(fs, new UTF8Encoding(false)))
        {
            if (r.ReadInt32() != Magic) throw new InvalidDataException("scan worker result magic mismatch");
            if (r.ReadInt32() != Version) throw new InvalidDataException("scan worker result version mismatch");
            var p = new ScanWorkerPayload();
            p.ScanId = r.ReadInt32(); p.Status = r.ReadString();
            p.WorkerElapsedMs = r.ReadInt64(); p.ExceptionCount = r.ReadInt32(); p.ErrorRaw = r.ReadString();
            p.ErrorType = r.ReadString(); p.ErrorMessage = r.ReadString();
            p.DeviceExceptions = ReadStrings(r);
            p.Debug = ReadStrings(r);
            p.Results = ReadBatteryList(r);
            p.Attempts = ReadBatteryList(r);
            return p;
        }
    }

    private static void WriteBatteryList(BinaryWriter w, List<BatteryResult> list)
    {
        w.Write(list == null ? 0 : list.Count);
        if (list == null) return;
        foreach (var r in list)
        {
            w.Write(r.Ok); w.Write(r.Protocol ?? ""); w.Write(r.Product ?? "");
            w.Write(r.Vid); w.Write(r.Pid); w.Write(r.Battery); w.Write(r.ChargeStatus);
            w.Write(r.Full); w.Write(r.ConnectMode); w.Write(r.MouseOffline); w.Write(r.FwRaw);
            w.Write(r.Error ?? ""); w.Write(r.ExceptionType ?? ""); w.Write(r.ExceptionRaw ?? "");
            w.Write(r.DeviceLabel ?? ""); w.Write(r.Path ?? ""); w.Write(r.InputLen);
            w.Write(r.OutputLen); w.Write(r.FeatureLen); w.Write(r.UsagePage);
            w.Write(r.DeviceId ?? ""); w.Write(r.ContainerId ?? ""); w.Write(r.SerialNumber ?? "");
            int count = r.Endpoints == null ? 0 : r.Endpoints.Count;
            w.Write(count);
            if (r.Endpoints != null)
                foreach (var ep in r.Endpoints) { w.Write(ep.Path ?? ""); w.Write(ep.InputLen); }
        }
    }

    private static List<BatteryResult> ReadBatteryList(BinaryReader r)
    {
        int count = r.ReadInt32();
        if (count < 0 || count > MaxItems) throw new InvalidDataException("invalid result count");
        var list = new List<BatteryResult>(count);
        for (int i = 0; i < count; i++)
        {
            var b = new BatteryResult();
            b.Ok = r.ReadBoolean(); b.Protocol = r.ReadString(); b.Product = r.ReadString();
            b.Vid = r.ReadUInt16(); b.Pid = r.ReadUInt16(); b.Battery = r.ReadInt32();
            b.ChargeStatus = r.ReadInt32(); b.Full = r.ReadBoolean(); b.ConnectMode = r.ReadInt32();
            b.MouseOffline = r.ReadBoolean(); b.FwRaw = r.ReadUInt32(); b.Error = r.ReadString();
            b.ExceptionType = r.ReadString(); b.ExceptionRaw = r.ReadString();
            b.DeviceLabel = r.ReadString(); b.Path = r.ReadString(); b.InputLen = r.ReadInt32();
            b.OutputLen = r.ReadInt32(); b.FeatureLen = r.ReadInt32(); b.UsagePage = r.ReadInt32();
            b.DeviceId = r.ReadString(); b.ContainerId = r.ReadString(); b.SerialNumber = r.ReadString();
            int epCount = r.ReadInt32();
            if (epCount < 0 || epCount > MaxItems) throw new InvalidDataException("invalid endpoint count");
            b.Endpoints = new List<ListenerEndpoint>(epCount);
            for (int j = 0; j < epCount; j++)
                b.Endpoints.Add(new ListenerEndpoint { Path = r.ReadString(), InputLen = r.ReadUInt16() });
            list.Add(b);
        }
        return list;
    }

    private static void WriteStrings(BinaryWriter w, List<string> values)
    {
        if (values == null) { w.Write(0); return; }
        w.Write(values.Count);
        foreach (string s in values) w.Write(s ?? "");
    }

    private static List<string> ReadStrings(BinaryReader r)
    {
        int count = r.ReadInt32();
        if (count < 0 || count > MaxItems) throw new InvalidDataException("invalid string list count");
        var list = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            string s = r.ReadString();
            if (s.Length > MaxStringBytes) throw new InvalidDataException("worker string too long");
            list.Add(s);
        }
        return list;
    }
}

// 部分扫描只复用上次成功/尝试过的接口，不重新 SetupDi 全量枚举。目标经 Base64 环境变量传给辅助进程。
internal static class ScanTargetsCodec
{
    public static string Encode(List<HidInterfaceInfo> targets)
    {
        if (targets == null || targets.Count == 0) return "";
        using (var ms = new MemoryStream())
        {
            using (var w = new BinaryWriter(ms, new UTF8Encoding(false), true))
            {
                w.Write(targets.Count);
                foreach (var t in targets)
                {
                    w.Write(t.Path ?? ""); w.Write(t.Product ?? ""); w.Write(t.Vid); w.Write(t.Pid);
                    w.Write(t.UsagePage); w.Write(t.InputLen); w.Write(t.OutputLen); w.Write(t.FeatureLen);
                    w.Write(t.DeviceId ?? ""); w.Write(t.ContainerId ?? ""); w.Write(t.SerialNumber ?? "");
                }
            }
            return Convert.ToBase64String(ms.ToArray());
        }
    }

    public static List<HidInterfaceInfo> Decode(string encoded)
    {
        var list = new List<HidInterfaceInfo>();
        if (string.IsNullOrEmpty(encoded)) return list;
        try
        {
            byte[] bytes = Convert.FromBase64String(encoded);
            using (var ms = new MemoryStream(bytes))
            using (var r = new BinaryReader(ms, new UTF8Encoding(false)))
            {
                int count = r.ReadInt32();
                if (count < 0 || count > 256) return list;
                for (int i = 0; i < count; i++)
                {
                    var t = new HidInterfaceInfo();
                    t.Path = r.ReadString(); t.Product = r.ReadString(); t.Vid = r.ReadUInt16(); t.Pid = r.ReadUInt16();
                    t.UsagePage = r.ReadUInt16(); t.InputLen = r.ReadUInt16(); t.OutputLen = r.ReadUInt16(); t.FeatureLen = r.ReadUInt16();
                    t.DeviceId = r.ReadString(); t.ContainerId = r.ReadString(); t.SerialNumber = r.ReadString();
                    list.Add(t);
                }
            }
        }
        catch { }
        return list;
    }
}

internal static class ScanWorkerEntry
{
    // 在独立进程中执行可能永久卡在驱动里的同步 HID 调用；父进程可超时/取消后直接终止本进程。
    public static int Run()
    {
        string path = Environment.GetEnvironmentVariable("BATTERYSTRINGS_SCAN_RESULT");
        int scanId;
        int.TryParse(Environment.GetEnvironmentVariable("BATTERYSTRINGS_SCAN_ID"), out scanId);
        var payload = new ScanWorkerPayload();
        payload.ScanId = scanId;
        var sw = Stopwatch.StartNew();
        try
        {
            var targets = ScanTargetsCodec.Decode(Environment.GetEnvironmentVariable("BATTERYSTRINGS_SCAN_TARGETS"));
            Func<List<HidInterfaceInfo>> enumerator = targets.Count > 0
                ? (Func<List<HidInterfaceInfo>>)delegate { return targets; }
                : Mchose.Enumerate;
            List<string> debug;
            var results = Mchose.ScanCoreForWorker(out debug, "ui-worker", enumerator, scanId);
            payload.Results = results;
            payload.Attempts = new List<BatteryResult>(Mchose.LastAttempts);
            payload.Debug = debug;
            payload.Status = results.Count > 0 ? "ok" : "empty";
            payload.ExceptionCount = Mchose.LastExceptions;
            payload.DeviceExceptions = new List<string>(Mchose.LastDeviceExceptions);
        }
        catch (Exception ex)
        {
            payload.Status = "error";
            payload.ErrorRaw = ex.ToString();
            payload.ErrorType = ex.GetType().FullName;
            payload.ErrorMessage = ex.Message;
            payload.ExceptionCount = 1;
            payload.Results = new List<BatteryResult>();
            payload.Attempts = new List<BatteryResult>();
        }
        finally
        {
            sw.Stop();
            payload.WorkerElapsedMs = sw.ElapsedMilliseconds;
        }
        try
        {
            if (string.IsNullOrEmpty(path)) return 2;
            ScanWorkerPayload.Write(path, payload);
            return 0;
        }
        catch { return 3; }
    }
}
