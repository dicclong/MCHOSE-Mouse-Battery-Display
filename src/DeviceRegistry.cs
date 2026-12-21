using System;
using System.Collections.Generic;
using System.Linq;

internal enum DeviceStatusKind
{
    Unknown,
    Discharging,
    Charging,
    Full,
    NotCharging,
    Offline,
    ReadError
}

// PDF 06–07 页：每个物理设备独立缓存，不再用全局 stateSeq/pct 让两只鼠标互相影响。
internal sealed class DeviceState
{
    public string DeviceId = "";
    public string Product = "";
    public string DisplayLabel = "";
    public string Protocol = "";
    public ushort Vid;
    public ushort Pid;
    public int Battery = -1;
    public int ChargeStatus;
    public bool Full;
    public bool Charging;
    public int ConnectMode = -1;
    public bool MouseOffline;
    public bool ReadError;
    public string Error = "";
    public uint FwRaw;

    public int LastValidBattery = -1;
    public DateTime LastValidAtUtc = DateTime.MinValue;
    public DateTime LastScanUtc = DateTime.MinValue;
    public DateTime LastUpdatedUtc = DateTime.MinValue;
    public DateTime BatteryUpdatedAtUtc = DateTime.MinValue;
    public DateTime ChargeUpdatedAtUtc = DateTime.MinValue;
    public DateTime FullUpdatedAtUtc = DateTime.MinValue;
    public DateTime LastPushUtc = DateTime.MinValue;
    public string LastSource = "";
    public int LastScanId;
    public int ConnectionGeneration;
    public int LastListenerGeneration;

    public HidInterfaceInfo SourceInterface = new HidInterfaceInfo();
    public List<ListenerEndpoint> Endpoints = new List<ListenerEndpoint>();

    public string BaseName { get { return string.IsNullOrEmpty(Product) ? "MCHOSE 鼠标" : Product; } }

    public DeviceStatusKind Kind
    {
        get
        {
            if (MouseOffline) return DeviceStatusKind.Offline;
            if (ReadError) return DeviceStatusKind.ReadError;
            if (Battery < 0) return Charging ? DeviceStatusKind.Charging : DeviceStatusKind.Unknown;
            if (Full) return DeviceStatusKind.Full;
            if (Charging) return DeviceStatusKind.Charging;
            if (Protocol == "LC" || ConnectMode == 0) return DeviceStatusKind.NotCharging;
            return DeviceStatusKind.Discharging;
        }
    }

    public bool IsChargingForDisplay { get { return Kind == DeviceStatusKind.Charging; } }
    public bool IsFullForDisplay { get { return Kind == DeviceStatusKind.Full; } }
    public bool IsBatteryVisible { get { return Kind != DeviceStatusKind.Offline && Kind != DeviceStatusKind.ReadError && Kind != DeviceStatusKind.Unknown && Battery >= 0; } }

    public string ConnectionText
    {
        get
        {
            if (Protocol == "LC" || ConnectMode == 0) return "有线";
            if (ConnectMode == 1) return "2.4G 无线";
            if (ConnectMode == 2) return "蓝牙";
            return "未知连接";
        }
    }

    public string StateText
    {
        get
        {
            switch (Kind)
            {
                case DeviceStatusKind.Full: return "已充满";
                case DeviceStatusKind.Charging: return "充电中";
                case DeviceStatusKind.NotCharging: return "未充电";
                case DeviceStatusKind.Discharging: return "放电中";
                case DeviceStatusKind.Offline: return "接收器在线，但鼠标未开机或未配对";
                case DeviceStatusKind.ReadError: return "读取失败";
                default: return "正在检测";
            }
        }
    }
}

internal sealed class DeviceApplyReport
{
    public int Added;
    public int Updated;
    public int Removed;
    public int Failed;
    public int StaleSkipped;
    public bool SelectionChanged;
    public bool ListChanged;
    public bool SelectedStateChanged;
    public string SelectedDeviceId = "";
}

internal sealed class DeviceRegistry
{
    private readonly Dictionary<string, DeviceState> states = new Dictionary<string, DeviceState>(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> order = new List<string>();
    private string selectedDeviceId = "";
    private int nextConnectionGeneration;
    private int latestScanId = -1;

    public int Count { get { return order.Count; } }
    public string SelectedDeviceId { get { return selectedDeviceId; } }

    public DeviceState Selected
    {
        get
        {
            DeviceState s;
            return !string.IsNullOrEmpty(selectedDeviceId) && states.TryGetValue(selectedDeviceId, out s) ? s : null;
        }
    }

    public DeviceState Find(string deviceId)
    {
        if (string.IsNullOrEmpty(deviceId)) return null;
        DeviceState s;
        return states.TryGetValue(deviceId, out s) ? s : null;
    }

    public List<DeviceState> OrderedDevices()
    {
        var list = new List<DeviceState>(order.Count);
        foreach (string id in order) { DeviceState s; if (states.TryGetValue(id, out s)) list.Add(s); }
        return list;
    }

    public bool Select(string deviceId)
    {
        if (string.IsNullOrEmpty(deviceId) || !states.ContainsKey(deviceId)) return false;
        selectedDeviceId = deviceId;
        return true;
    }

    private static string NormalizeId(BatteryResult r)
    {
        if (r == null) return "";
        if (!string.IsNullOrEmpty(r.DeviceId)) return r.DeviceId;
        if (!string.IsNullOrEmpty(r.Path)) return "path:" + r.Path.ToLowerInvariant();
        return "vidpid:" + r.Vid.ToString("X4") + ":" + r.Pid.ToString("X4") + ":" + (r.Product ?? "");
    }

    private static void CopyInterface(DeviceState s, BatteryResult r)
    {
        s.Vid = r.Vid; s.Pid = r.Pid; s.Product = r.Product ?? "";
        s.Protocol = r.Protocol ?? ""; s.FwRaw = r.FwRaw;
        var t = new HidInterfaceInfo();
        t.Path = r.Path ?? ""; t.Product = r.Product ?? ""; t.Vid = r.Vid; t.Pid = r.Pid;
        t.UsagePage = (ushort)Math.Min(65535, Math.Max(0, r.UsagePage));
        t.InputLen = (ushort)Math.Min(65535, Math.Max(0, r.InputLen));
        t.OutputLen = (ushort)Math.Min(65535, Math.Max(0, r.OutputLen));
        t.FeatureLen = (ushort)Math.Min(65535, Math.Max(0, r.FeatureLen));
        t.DeviceId = s.DeviceId; t.ContainerId = r.ContainerId ?? ""; t.SerialNumber = r.SerialNumber ?? "";
        s.SourceInterface = t;
    }

    private void ApplySuccess(DeviceState s, BatteryResult r, int scanId, DateTime when)
    {
        CopyInterface(s, r);
        s.Endpoints = new List<ListenerEndpoint>();
        if (r.Endpoints != null)
            foreach (var ep in r.Endpoints)
                if (ep != null && !string.IsNullOrEmpty(ep.Path)) s.Endpoints.Add(new ListenerEndpoint { Path = ep.Path, InputLen = ep.InputLen });
        if (s.Endpoints.Count == 0 && !string.IsNullOrEmpty(r.Path))
            s.Endpoints.Add(new ListenerEndpoint { Path = r.Path, InputLen = (ushort)Math.Min(65535, Math.Max(0, r.InputLen)) });

        s.Battery = r.Battery;
        s.ChargeStatus = r.ChargeStatus;
        s.Full = r.Full;
        s.MouseOffline = r.MouseOffline;
        s.Charging = !s.MouseOffline && r.ChargeStatus == 1 && !r.Full;
        s.ConnectMode = r.ConnectMode;
        s.ReadError = false;
        s.Error = "";
        s.LastScanId = scanId;
        s.LastScanUtc = when;
        s.LastUpdatedUtc = when;
        s.BatteryUpdatedAtUtc = when;
        s.ChargeUpdatedAtUtc = when;
        s.FullUpdatedAtUtc = when;
        s.LastSource = "scan";
        // LC 的 0% 是有效电量；MC/E5 的 0 在协议层已标为离线，不会污染最近有效值。
        if (!s.MouseOffline && r.Battery >= 0 && r.Battery <= 100)
        {
            s.LastValidBattery = r.Battery;
            s.LastValidAtUtc = when;
        }
    }

    private void ApplyFailure(DeviceState s, BatteryResult r, int scanId, DateTime when)
    {
        if (!string.IsNullOrEmpty(r.Path)) CopyInterface(s, r);
        s.ReadError = true;
        s.MouseOffline = false;
        s.Error = r.Error ?? "读取失败";
        s.Battery = -1;
        s.Full = false;
        s.Charging = false;
        s.LastScanId = scanId;
        s.LastScanUtc = when;
        s.LastUpdatedUtc = when;
        s.LastSource = "scan-error";
    }

    public DeviceApplyReport ApplyScan(IList<BatteryResult> results, IList<BatteryResult> attempts,
        bool fullScan, int scanId, DateTime scanStartedUtc, DateTime appliedUtc)
    {
        var report = new DeviceApplyReport();
        // Scan IDs are monotonic within this registry. Reject stale topology as well as stale fields.
        if (scanId <= latestScanId) { report.StaleSkipped++; return report; }
        latestScanId = scanId;
        string oldSelected = selectedDeviceId;
        string oldSignature = ComboSignature();
        var oldSelectedState = Selected;
        string oldSelectedSignature = SelectedVisualSignature(oldSelectedState);

        var good = new Dictionary<string, BatteryResult>(StringComparer.OrdinalIgnoreCase);
        if (results != null)
        {
            foreach (var r in results)
            {
                if (r == null || !r.Ok) continue;
                string id = NormalizeId(r);
                if (string.IsNullOrEmpty(id)) continue;
                r.DeviceId = id;
                if (!good.ContainsKey(id)) good[id] = r;
                else
                {
                    var existing = good[id];
                    if (r.Endpoints != null)
                        foreach (var ep in r.Endpoints)
                            if (ep != null && !string.IsNullOrEmpty(ep.Path) &&
                                !existing.Endpoints.Any(x => string.Equals(x.Path, ep.Path, StringComparison.OrdinalIgnoreCase)))
                                existing.Endpoints.Add(new ListenerEndpoint { Path = ep.Path, InputLen = ep.InputLen });
                }
            }
        }
        var allAttempts = attempts != null && attempts.Count > 0 ? attempts : results;
        var failed = new Dictionary<string, BatteryResult>(StringComparer.OrdinalIgnoreCase);
        if (allAttempts != null)
        {
            foreach (var a in allAttempts)
            {
                if (a == null || a.Ok) continue;
                string id = NormalizeId(a);
                if (string.IsNullOrEmpty(id) || good.ContainsKey(id)) continue;
                a.DeviceId = id;
                if (!failed.ContainsKey(id)) failed[id] = a;
            }
        }

        if (fullScan)
        {
            var present = new HashSet<string>(good.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (string id in failed.Keys) present.Add(id);
            var remove = order.Where(id => !present.Contains(id) && states[id].LastPushUtc <= scanStartedUtc).ToList();
            foreach (string id in remove)
            {
                states.Remove(id);
                order.Remove(id);
                report.Removed++;
            }
        }

        foreach (var kv in good)
        {
            string id = kv.Key; var r = kv.Value;
            DeviceState s;
            bool isNew = !states.TryGetValue(id, out s);
            if (isNew)
            {
                s = new DeviceState();
                s.DeviceId = id;
                s.ConnectionGeneration = ++nextConnectionGeneration;
                states[id] = s;
                order.Add(id);
                report.Added++;
            }
            bool newerPush = !isNew && s.LastPushUtc > scanStartedUtc;
            if (newerPush)
            {
                report.StaleSkipped++;
                if (r.MouseOffline) continue;
            }
            string before = SelectedVisualSignature(s);
            bool keepBattery = newerPush && s.BatteryUpdatedAtUtc > scanStartedUtc;
            bool keepCharge = newerPush && s.ChargeUpdatedAtUtc > scanStartedUtc;
            bool keepFull = newerPush && (s.FullUpdatedAtUtc > scanStartedUtc || (keepCharge && s.Charging) || (keepBattery && s.Full));
            int battery = s.Battery, valid = s.LastValidBattery;
            bool charging = s.Charging, full = s.Full;
            DateTime batteryTime = s.BatteryUpdatedAtUtc, validTime = s.LastValidAtUtc,
                chargeTime = s.ChargeUpdatedAtUtc, fullTime = s.FullUpdatedAtUtc;
            ApplySuccess(s, r, scanId, appliedUtc);
            if (keepBattery)
            {
                s.Battery = battery; s.BatteryUpdatedAtUtc = batteryTime;
                s.LastValidBattery = valid; s.LastValidAtUtc = validTime;
            }
            if (keepCharge) { s.Charging = charging; s.ChargeUpdatedAtUtc = chargeTime; }
            if (keepFull) { s.Full = full; s.FullUpdatedAtUtc = fullTime; }
            if (newerPush)
            {
                if (s.Charging || s.Battery < 100) s.Full = false;
                s.ChargeStatus = s.Charging ? 1 : (s.Full ? 2 : 0);
                s.LastSource = "scan+push";
            }
            bool changed = before != SelectedVisualSignature(s);
            if (!isNew) report.Updated++;
            if (string.Equals(id, selectedDeviceId, StringComparison.OrdinalIgnoreCase) && changed) report.SelectedStateChanged = true;
        }

        foreach (var kv in failed)
        {
            string id = kv.Key; var r = kv.Value;
            DeviceState s;
            bool isNew = !states.TryGetValue(id, out s);
            if (isNew)
            {
                if (!fullScan) continue;
                s = new DeviceState();
                s.DeviceId = id;
                s.ConnectionGeneration = ++nextConnectionGeneration;
                states[id] = s;
                order.Add(id);
                report.Added++;
            }
            else if (s.LastPushUtc > scanStartedUtc)
            {
                report.StaleSkipped++;
                continue;
            }
            bool changed = SelectedVisualSignature(s) != FailedVisualSignature(s, r);
            ApplyFailure(s, r, scanId, appliedUtc);
            report.Failed++;
            if (string.Equals(id, selectedDeviceId, StringComparison.OrdinalIgnoreCase) && changed) report.SelectedStateChanged = true;
        }

        RebuildDisplayLabels();
        if (string.IsNullOrEmpty(selectedDeviceId) || !states.ContainsKey(selectedDeviceId))
            selectedDeviceId = order.Count > 0 ? order[0] : "";
        report.SelectionChanged = !string.Equals(oldSelected, selectedDeviceId, StringComparison.OrdinalIgnoreCase);
        report.SelectedDeviceId = selectedDeviceId;
        report.ListChanged = oldSignature != ComboSignature();
        var newSelectedState = Selected;
        if (report.SelectedStateChanged || report.SelectionChanged ||
            oldSelectedSignature != SelectedVisualSignature(newSelectedState))
            report.SelectedStateChanged = true;
        return report;
    }

    // 有效推送：先按 DeviceId 找缓存，只更新本次携带的字段。仅电量推送保留 Full；
    // 只有电量降到 100 以下或明确开始充电时才清 Full。
    public bool ApplyPush(string deviceId, int? battery, bool? charging, DateTime whenUtc, int listenerGeneration)
    {
        DeviceState s;
        if (string.IsNullOrEmpty(deviceId) || !states.TryGetValue(deviceId, out s)) return false;
        if (whenUtc < s.LastPushUtc || listenerGeneration < s.LastListenerGeneration) return false;
        if (battery == 0 && s.Protocol != "LC") battery = null;
        if (!battery.HasValue && !charging.HasValue) return false;
        if (battery.HasValue && (battery.Value < 0 || battery.Value > 100)) return false;
        bool oldFull = s.Full;

        if (battery.HasValue)
        {
            s.Battery = battery.Value;
            s.MouseOffline = false;
            s.ReadError = false;
            s.Error = "";
            if (battery.Value < 100) s.Full = false;
            s.BatteryUpdatedAtUtc = whenUtc;
            s.LastValidBattery = battery.Value;
            s.LastValidAtUtc = whenUtc;
        }
        if (charging.HasValue)
        {
            s.Charging = charging.Value;
            if (charging.Value) s.Full = false;
            else if (s.Battery < 100) s.Full = false;
            s.ChargeUpdatedAtUtc = whenUtc;
            s.ChargeStatus = charging.Value ? 1 : (s.Full ? 2 : 0);
            if (charging.Value && (s.MouseOffline || s.ReadError))
            {
                s.MouseOffline = false; s.ReadError = false; s.Error = "";
                s.Battery = -1; // charging is known, current percentage still needs verification
            }
        }
        if (oldFull != s.Full) s.FullUpdatedAtUtc = whenUtc;
        if (!s.Full && s.ChargeStatus == 2) s.ChargeStatus = 0;
        s.LastPushUtc = whenUtc;
        s.LastUpdatedUtc = whenUtc;
        s.LastSource = "push";
        s.LastListenerGeneration = listenerGeneration;
        if (s.Battery > 0) s.MouseOffline = false;
        return true;
    }

    public List<HidInterfaceInfo> KnownScanInterfaces()
    {
        var list = new List<HidInterfaceInfo>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string id in order)
        {
            DeviceState s;
            if (!states.TryGetValue(id, out s) || s.SourceInterface == null) continue;
            var t = s.SourceInterface;
            if (string.IsNullOrEmpty(t.Path) || !paths.Add(t.Path)) continue;
            list.Add(new HidInterfaceInfo
            {
                Path = t.Path, Product = t.Product, Vid = t.Vid, Pid = t.Pid, Usage = t.Usage,
                UsagePage = t.UsagePage, FeatureLen = t.FeatureLen, InputLen = t.InputLen, OutputLen = t.OutputLen,
                DeviceId = s.DeviceId, ContainerId = t.ContainerId, SerialNumber = t.SerialNumber
            });
        }
        return list;
    }

    private void RebuildDisplayLabels()
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string id in order)
        {
            DeviceState s; if (!states.TryGetValue(id, out s)) continue;
            int n; counts.TryGetValue(s.BaseName, out n); counts[s.BaseName] = n + 1;
        }
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string id in order)
        {
            DeviceState s; if (!states.TryGetValue(id, out s)) continue;
            int total; counts.TryGetValue(s.BaseName, out total);
            if (total > 1)
            {
                int n; seen.TryGetValue(s.BaseName, out n); n++; seen[s.BaseName] = n;
                s.DisplayLabel = s.BaseName + " (#" + n + ")";
            }
            else s.DisplayLabel = s.BaseName;
        }
    }

    private string ComboSignature()
    {
        var parts = new List<string>();
        foreach (string id in order) { DeviceState s; if (states.TryGetValue(id, out s)) parts.Add(s.DeviceId + "|" + s.DisplayLabel); }
        return string.Join("\n", parts.ToArray());
    }

    private static string SelectedVisualSignature(DeviceState s)
    {
        if (s == null) return "<none>";
        return string.Join("|", new[]
        {
            s.DeviceId, s.DisplayLabel, s.BaseName, s.Protocol, s.Vid.ToString("X4"), s.Pid.ToString("X4"),
            s.Kind.ToString(), s.Battery.ToString(), s.Full.ToString(), s.Charging.ToString(),
            s.ConnectMode.ToString(), s.ConnectMode == 0 || s.Protocol == "LC" ? "有线" : s.ConnectMode == 1 ? "2.4G 无线" : s.ConnectMode == 2 ? "蓝牙" : "未知连接",
            s.FwRaw.ToString("X8"), s.Error ?? ""
        });
    }

    private static string ResultVisualSignature(DeviceState s, BatteryResult r)
    {
        bool full = r.Full;
        bool offline = r.MouseOffline;
        bool charging = !offline && r.ChargeStatus == 1 && !full;
        DeviceStatusKind kind = offline ? DeviceStatusKind.Offline : (r.Battery < 0 ? DeviceStatusKind.Unknown : full ? DeviceStatusKind.Full : charging ? DeviceStatusKind.Charging : (r.Protocol == "LC" || r.ConnectMode == 0 ? DeviceStatusKind.NotCharging : DeviceStatusKind.Discharging));
        return string.Join("|", new[]
        {
            s.DeviceId, s.DisplayLabel, r.Product ?? "", r.Protocol ?? "", r.Vid.ToString("X4"), r.Pid.ToString("X4"),
            kind.ToString(), r.Battery.ToString(), full.ToString(), charging.ToString(),
            r.ConnectMode.ToString(), r.ConnectMode == 0 || r.Protocol == "LC" ? "有线" : r.ConnectMode == 1 ? "2.4G 无线" : r.ConnectMode == 2 ? "蓝牙" : "未知连接",
            r.FwRaw.ToString("X8"), ""
        });
    }

    private static string FailedVisualSignature(DeviceState s, BatteryResult r)
    {
        return string.Join("|", new[]
        {
            s.DeviceId, s.DisplayLabel, r.Product ?? "", r.Protocol ?? "", r.Vid.ToString("X4"), r.Pid.ToString("X4"),
            DeviceStatusKind.ReadError.ToString(), "-1", "False", "False", r.ConnectMode.ToString(), "未知连接",
            r.FwRaw.ToString("X8"), r.Error ?? "读取失败"
        });
    }
}
