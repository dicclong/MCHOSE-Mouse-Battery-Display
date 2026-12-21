using System;
using System.Drawing;
using System.Globalization;
using System.Text;

// 1.2.0-beta.2：主题、主窗口状态文案和诊断报告都集中在这里，便于单元测试。
internal static class Theme
{
    public static bool IsLight { get; private set; }

    public static void Apply(string name)
    {
        IsLight = string.Equals(name, "light", StringComparison.OrdinalIgnoreCase);
    }

    public static Color Bg { get { return IsLight ? Color.FromArgb(245, 246, 248) : Color.FromArgb(25, 27, 32); } }
    public static Color Card { get { return IsLight ? Color.FromArgb(255, 255, 255) : Color.FromArgb(37, 40, 47); } }
    public static Color TextMain { get { return IsLight ? Color.FromArgb(24, 24, 27) : Color.FromArgb(244, 246, 250); } }
    public static Color TextSub { get { return IsLight ? Color.FromArgb(82, 82, 91) : Color.FromArgb(161, 168, 181); } }
    public static Color Border { get { return IsLight ? Color.FromArgb(212, 216, 224) : Color.FromArgb(53, 57, 66); } }
    public static Color Accent { get { return IsLight ? Color.FromArgb(2, 132, 199) : Color.FromArgb(56, 189, 248); } }
    public static Color AccentText { get { return IsLight ? Color.White : Color.FromArgb(20, 20, 20); } }
    public static Color Alert { get { return IsLight ? Color.FromArgb(220, 38, 38) : Color.FromArgb(255, 99, 99); } }
}

internal enum StatusTone
{
    Normal,
    Subtle,
    Accent,
    Alert
}

internal sealed class StatusPresentation
{
    public string DeviceName = "";
    public string DeviceSub = "";
    public string Status = "";
    public string Detail = "";
    public string TrayDeviceName = "鼠标电量";
    public string TrayState = "";
    public int TrayStatus;
    public StatusTone Tone;
    public string RefreshButtonText = "立即刷新";
}

internal static class StatusPresenter
{
    public static StatusPresentation Build(DeviceState device, DateTime nextRetryUtc, bool autoEnabled)
    {
        var view = new StatusPresentation();
        if (device == null)
        {
            view.DeviceName = "未检测到鼠标";
            view.DeviceSub = "";
            view.Status = "请连接 USB 接收器或数据线";
            view.Detail = "若仅通过蓝牙连接，请改用 2.4G 接收器或有线模式";
            view.TrayDeviceName = "鼠标电量";
            view.TrayState = "未检测到设备";
            view.TrayStatus = 1;
            view.Tone = StatusTone.Subtle;
            view.RefreshButtonText = "重新检测";
            return view;
        }

        view.DeviceName = string.IsNullOrEmpty(device.DisplayLabel) ? device.BaseName : device.DisplayLabel;
        view.TrayDeviceName = view.DeviceName;
        view.DeviceSub = device.ConnectionText + "  ·  " + (device.MouseOffline ? "离线" : device.ReadError ? "读取失败" : "已连接");

        if (device.Kind == DeviceStatusKind.Offline)
        {
            view.TrayStatus = 1;
            view.TrayState = "未连接";
            view.Tone = StatusTone.Subtle;
            if (device.LastValidBattery >= 0)
            {
                view.Status = "移动鼠标后自动检测";
                view.Detail = "上次有效电量 " + device.LastValidBattery + "% · " +
                    device.LastValidAtUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
            }
            else
            {
                view.Status = "请确认鼠标已开启并完成配对";
                view.Detail = "接收器在线，但尚未收到鼠标数据";
            }
            return view;
        }

        if (device.Kind == DeviceStatusKind.ReadError)
        {
            view.TrayStatus = 2;
            view.TrayState = "读取失败";
            view.Status = "读取失败";
            view.Tone = StatusTone.Alert;
            view.RefreshButtonText = "立即重试";
            if (!autoEnabled)
                view.Detail = "自动刷新已关闭，可点击“立即重试”";
            else if (nextRetryUtc == DateTime.MinValue)
                view.Detail = "正在重试…";
            else
            {
                TimeSpan remain = nextRetryUtc - DateTime.UtcNow;
                view.Detail = remain <= TimeSpan.Zero
                    ? "即将重试"
                    : "下次重试 " + nextRetryUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            }
            return view;
        }

        if (device.Kind == DeviceStatusKind.Unknown || device.Battery < 0)
        {
            view.TrayStatus = 0;
            view.TrayState = "正在检测";
            view.Status = "正在检测";
            view.Detail = "尚未读取到有效电量";
            view.Tone = StatusTone.Subtle;
            return view;
        }

        int pct = Math.Max(0, Math.Min(100, device.Battery));
        view.TrayStatus = 0;
        if (device.Kind == DeviceStatusKind.Full)
        {
            view.Status = pct + "% 已充满";
            view.TrayState = "已充满 · " + device.ConnectionText;
            view.Tone = StatusTone.Normal;
        }
        else if (device.Kind == DeviceStatusKind.Charging)
        {
            view.Status = pct + "% · 充电中";
            view.TrayState = "充电中 · " + device.ConnectionText;
            view.Tone = StatusTone.Accent;
        }
        else if (pct <= 20)
        {
            view.Status = pct + "% 电量较低，建议充电";
            view.TrayState = "电量较低 · " + device.ConnectionText;
            view.Tone = StatusTone.Alert;
        }
        else
        {
            string state = device.Kind == DeviceStatusKind.NotCharging ? "未充电" : "放电中";
            view.Status = pct + "% · " + state;
            view.TrayState = state + " · " + device.ConnectionText;
            view.Tone = StatusTone.Normal;
        }
        view.Detail = (device.FwRaw != 0 ? "固件 0x" + device.FwRaw.ToString("X8") + " · " : "") +
            "更新于 " + device.LastUpdatedUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) +
            (device.LastSource == "push" ? "（实时上报）" : "");
        return view;
    }
}

internal static class ListenerStatusText
{
    public static string Describe(bool enabled, int active, int retiring)
    {
        if (!enabled) return "已关闭（实时设备监听未启用）";
        if (active > 0 && retiring == 0) return "运行中（" + active + " 个活动接口）";
        if (retiring > 0) return "自动恢复中（" + active + " 个活动接口，" + retiring + " 个旧监听等待退出）";
        return "异常：未建立监听，将在下次扫描确认接口后自动恢复";
    }
}

internal sealed class DiagnosticContext
{
    public DeviceState Device;
    public AppSettings Settings = new AppSettings();
    public string SettingsPath = "";
    public string LogDirectory = "";
    public DateTime NextRetryUtc = DateTime.MinValue;
    public bool AutoEnabled = true;
    public bool InFlight;
    public int NormalFailureStreak;
    public int TimeoutFailureStreak;
    public int FastFailureStreak;
    public int ListenerActive;
    public int ListenerRetiring;
    public int HistoryEntryCount;
    public DateTime NowLocal = DateTime.Now;
}

internal static class DiagnosticReport
{
    public static string Build(DiagnosticContext c)
    {
        if (c == null) c = new DiagnosticContext();
        var sb = new StringBuilder(1024);
        sb.AppendLine("版本：" + BuildInfo.Number);
        sb.AppendLine("生成时间：" + c.NowLocal.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        DeviceState d = c.Device;
        if (d == null)
        {
            sb.AppendLine("设备：未检测到设备");
        }
        else
        {
            sb.AppendLine("── 设备 ──");
            sb.AppendLine("设备：" + (string.IsNullOrEmpty(d.DisplayLabel) ? d.BaseName : d.DisplayLabel));
            sb.AppendLine("VID / PID：" + d.Vid.ToString("X4") + " / " + d.Pid.ToString("X4"));
            sb.AppendLine("协议：" + d.Protocol);
            sb.AppendLine("固件：0x" + d.FwRaw.ToString("X8"));
            sb.AppendLine("连接：" + d.ConnectionText);
            sb.AppendLine("电量：" + (d.IsBatteryVisible ? d.Battery + "%" : "未知"));
            sb.AppendLine("状态：" + d.StateText);
            sb.AppendLine("上次有效：" + (d.LastValidBattery >= 0
                ? d.LastValidBattery + "% · " + d.LastValidAtUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)
                : "无"));
            sb.AppendLine("来源：" + d.LastSource);
            sb.AppendLine("更新：" + d.LastUpdatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
        }
        sb.AppendLine("── 扫描 ──");
        sb.AppendLine("自动刷新：" + (c.AutoEnabled ? "已开启" : "已关闭"));
        sb.AppendLine("扫描状态：" + (c.InFlight ? "扫描中" : "空闲"));
        sb.AppendLine("失败计数：普通 " + c.NormalFailureStreak + " / 超时 " + c.TimeoutFailureStreak + " / 快速 " + c.FastFailureStreak);
        sb.AppendLine("下次自动刷新：" + (c.NextRetryUtc == DateTime.MinValue
            ? (c.AutoEnabled ? "等待调度" : "自动刷新已关闭")
            : c.NextRetryUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)));
        sb.AppendLine("── 监听 ──");
        sb.AppendLine("监听状态：" + ListenerStatusText.Describe(c.Settings == null || c.Settings.realTimeListener, c.ListenerActive, c.ListenerRetiring));
        sb.AppendLine("── 配置 ──");
        AppSettings s = c.Settings ?? new AppSettings();
        NotificationSettings n = s.notifications ?? new NotificationSettings();
        sb.AppendLine("开机启动时隐藏：" + (s.startupHidden ? "开" : "关"));
        sb.AppendLine("关闭窗口常驻托盘：" + (s.closeToTray ? "开" : "关"));
        sb.AppendLine("智能自动刷新：" + (s.smartRefresh ? "开" : "关"));
        sb.AppendLine("实时设备监听：" + (s.realTimeListener ? "开" : "关"));
        sb.AppendLine("刷新周期：" + (s.customRefreshSeconds > 0 ? s.customRefreshSeconds + " 秒（自定义）" : "智能"));
        sb.AppendLine("主题：" + (string.Equals(s.theme, "light", StringComparison.OrdinalIgnoreCase) ? "浅色" : "深色"));
        sb.AppendLine("低电量提醒：20% " + (n.low20 ? "开" : "关") + " / 10% " + (n.low10 ? "开" : "关") + " / 5% " + (n.low5 ? "开" : "关"));
        sb.AppendLine("充满提醒：" + (n.fullyCharged ? "开" : "关"));
        sb.AppendLine("电量历史：" + (s.historyEnabled ? "开" : "关") + "（记录 " + c.HistoryEntryCount + " 条）");
        sb.AppendLine("配置文件：" + (string.IsNullOrEmpty(c.SettingsPath) ? "内存模式" : c.SettingsPath));
        sb.AppendLine("日志目录：" + (string.IsNullOrEmpty(c.LogDirectory) ? "未知" : c.LogDirectory));
        return sb.ToString().TrimEnd();
    }
}