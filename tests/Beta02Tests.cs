using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace BatteryStrings.Tests
{
    internal static class Beta02Tests
    {
        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception("ASSERT: " + message);
        }

        private static string NewTempDir(string tag)
        {
            string dir = Path.Combine(Path.GetTempPath(), "BatteryStrings-beta02-" + tag + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void DeleteTreeBestEffort(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }

        private static DeviceState MakeDevice(int battery, DeviceStatusKind kind, string state)
        {
            var d = new DeviceState
            {
                DeviceId = "dev:A",
                Product = "MCHOSE A7 V3 Ultra+",
                DisplayLabel = "MCHOSE A7 V3 Ultra+",
                Protocol = kind == DeviceStatusKind.NotCharging ? "LC" : "MC",
                ConnectMode = kind == DeviceStatusKind.NotCharging ? 0 : 1,
                Battery = kind == DeviceStatusKind.Unknown ? -1 : battery,
                LastValidBattery = battery,
                LastValidAtUtc = DateTime.UtcNow,
                LastUpdatedUtc = DateTime.UtcNow,
                FwRaw = 0x01020304,
                LastSource = "scan"
            };
            if (kind == DeviceStatusKind.Charging) { d.Charging = true; d.ChargeStatus = 1; }
            else if (kind == DeviceStatusKind.Full) { d.Full = true; d.ChargeStatus = 2; d.Battery = 100; }
            else if (kind == DeviceStatusKind.Offline) d.MouseOffline = true;
            else if (kind == DeviceStatusKind.ReadError) d.ReadError = true;
            return d;
        }

        public static void RunAll(Action<string, Action> run)
        {
            run("beta2 StatusPresenter covers normal charging full low offline retry unknown and no-device copy", delegate
            {
                StatusPresentation p = StatusPresenter.Build(null, DateTime.MinValue, true);
                Assert(p.Status == "请连接 USB 接收器或数据线" && p.RefreshButtonText == "重新检测" &&
                    p.TrayState == "未检测到设备", "no-device presentation");

                p = StatusPresenter.Build(MakeDevice(90, DeviceStatusKind.Discharging, "放电中"), DateTime.MinValue, true);
                Assert(p.Status == "90% · 放电中" && p.Tone == StatusTone.Normal && p.TrayState.StartsWith("放电中"),
                    "normal discharge presentation: " + p.Status);
                Assert(p.Detail.StartsWith("固件 0x01020304 · 更新于 "), "normal detail: " + p.Detail);

                p = StatusPresenter.Build(MakeDevice(90, DeviceStatusKind.Charging, "充电中"), DateTime.MinValue, true);
                Assert(p.Status == "90% · 充电中" && p.Tone == StatusTone.Accent && p.TrayState.StartsWith("充电中"),
                    "charging presentation: " + p.Status);

                p = StatusPresenter.Build(MakeDevice(100, DeviceStatusKind.Full, "已充满"), DateTime.MinValue, true);
                Assert(p.Status == "100% 已充满" && p.Tone == StatusTone.Normal && p.TrayState.StartsWith("已充满"),
                    "full presentation: " + p.Status);

                p = StatusPresenter.Build(MakeDevice(15, DeviceStatusKind.Discharging, "放电中"), DateTime.MinValue, true);
                Assert(p.Status == "15% 电量较低，建议充电" && p.Tone == StatusTone.Alert && p.RefreshButtonText == "立即刷新",
                    "low presentation: " + p.Status);

                var offline = MakeDevice(90, DeviceStatusKind.Offline, "接收器在线，但鼠标未开机或未配对");
                offline.LastValidBattery = 90;
                offline.LastValidAtUtc = DateTime.UtcNow.AddMinutes(-5);
                p = StatusPresenter.Build(offline, DateTime.MinValue, true);
                Assert(p.Status == "移动鼠标后自动检测" && p.Detail.StartsWith("上次有效电量 90% · ") &&
                    p.TrayStatus == 1 && p.TrayState == "未连接", "offline with history: " + p.Status + " | " + p.Detail);

                var offlineNoHistory = MakeDevice(90, DeviceStatusKind.Offline, "接收器在线，但鼠标未开机或未配对");
                offlineNoHistory.LastValidBattery = -1;
                p = StatusPresenter.Build(offlineNoHistory, DateTime.MinValue, true);
                Assert(p.Status == "请确认鼠标已开启并完成配对" && p.TrayStatus == 1, "offline without history: " + p.Status);

                DateTime retryAt = DateTime.UtcNow.AddSeconds(120);
                p = StatusPresenter.Build(MakeDevice(80, DeviceStatusKind.ReadError, "读取失败"), retryAt, true);
                Assert(p.Status == "读取失败" && p.Detail == "下次重试 " + retryAt.ToLocalTime().ToString("HH:mm:ss") &&
                    p.RefreshButtonText == "立即重试" && p.TrayStatus == 2, "read error retry time: " + p.Detail);

                p = StatusPresenter.Build(MakeDevice(80, DeviceStatusKind.ReadError, "读取失败"), DateTime.MinValue, true);
                Assert(p.Detail == "正在重试…", "read error in-flight: " + p.Detail);

                p = StatusPresenter.Build(MakeDevice(80, DeviceStatusKind.ReadError, "读取失败"), retryAt, false);
                Assert(p.Detail == "自动刷新已关闭，可点击“立即重试”", "read error auto off: " + p.Detail);

                p = StatusPresenter.Build(MakeDevice(-1, DeviceStatusKind.Unknown, "正在检测"), DateTime.MinValue, true);
                Assert(p.Status == "正在检测" && p.Tone == StatusTone.Subtle, "unknown presentation: " + p.Status);
            });

            run("beta2 custom refresh interval overrides smart cadence and normalizes bounds", delegate
            {
                Assert(RefreshPolicy.Choose(true, true, 90, false) == RefreshPolicy.ForegroundMs, "smart foreground");
                Assert(RefreshPolicy.Choose(false, true, 90, false) == RefreshPolicy.BackgroundMs, "smart background");
                Assert(RefreshPolicy.Choose(true, true, 90, true) == RefreshPolicy.ChargingMs, "smart charging");
                Assert(RefreshPolicy.Choose(true, true, 15, false) == RefreshPolicy.LowBatteryMs, "smart low battery");
                Assert(RefreshPolicy.Choose(true, false, -1, false) == RefreshPolicy.NoDeviceMs, "smart no device");
                Assert(RefreshPolicy.Choose(true, true, 90, false, true, 45000) == 45000, "custom interval should override");
                Assert(RefreshPolicy.Choose(true, false, -1, false, false, 45000) == 45000, "custom interval with no device");

                var s = new AppSettings();
                s.customRefreshSeconds = 1;
                s.theme = "light";
                var cloned = s.Clone();
                Assert(cloned.customRefreshSeconds == 1 && cloned.theme == "light", "clone copies new fields");
                var store = AppSettingsStore.InMemory();
                store.Settings.ApplyFrom(cloned);
                store.Save(); // 内存模式下触发 NormalizeSettings
                Assert(store.Settings.customRefreshSeconds == RefreshPolicy.MinCustomSeconds, "lower bound not clamped");
                store.Settings.customRefreshSeconds = 99999;
                store.Save();
                Assert(store.Settings.customRefreshSeconds == RefreshPolicy.MaxCustomSeconds, "upper bound not clamped");
                store.Settings.theme = "blue";
                store.Save();
                Assert(store.Settings.theme == "dark", "invalid theme must fall back to dark");
            });

            run("beta2 JSON round-trip keeps custom period and theme", delegate
            {
                string dir = NewTempDir("settings-v2");
                AppLog.Configure(Path.Combine(dir, "logs"));
                try
                {
                    string path = Path.Combine(dir, "settings.json");
                    var store = AppSettingsStore.Load(path, null);
                    store.Settings.customRefreshSeconds = 45;
                    store.Settings.theme = "light";
                    Assert(store.Save(), "save");
                    var loaded = AppSettingsStore.Load(path, null);
                    Assert(loaded.Settings.customRefreshSeconds == 45 && loaded.Settings.theme == "light", "new settings did not round-trip");
                    // 旧版本 JSON（无新字段）继续可用并保持默认。
                    File.WriteAllText(path, "{\"schemaVersion\":1,\"closeToTray\":false}");
                    var legacy = AppSettingsStore.Load(path, null);
                    Assert(legacy.Settings.customRefreshSeconds == 0 && legacy.Settings.theme == "dark" && !legacy.Settings.closeToTray,
                        "missing new fields must default cleanly");
                }
                finally { AppLog.Configure(null); DeleteTreeBestEffort(dir); }
            });

            run("beta2 diagnostics report and listener status describe real state", delegate
            {
                Assert(ListenerStatusText.Describe(false, 0, 0).StartsWith("已关闭"), "disabled listener text");
                Assert(ListenerStatusText.Describe(true, 2, 0) == "运行中（2 个活动接口）", "active listener text");
                Assert(ListenerStatusText.Describe(true, 1, 1).StartsWith("自动恢复中"), "recovering listener text");
                Assert(ListenerStatusText.Describe(true, 0, 0).StartsWith("异常"), "abnormal listener text");

                var ctx = new DiagnosticContext();
                ctx.Device = MakeDevice(90, DeviceStatusKind.Discharging, "放电中");
                ctx.Settings = new AppSettings { customRefreshSeconds = 45, theme = "light" };
                ctx.Settings.notifications.fullyCharged = true;
                ctx.NextRetryUtc = DateTime.UtcNow.AddSeconds(30);
                ctx.InFlight = false;
                ctx.NormalFailureStreak = 1;
                ctx.TimeoutFailureStreak = 0;
                ctx.FastFailureStreak = 1;
                ctx.ListenerActive = 2;
                ctx.SettingsPath = "C:\\temp\\settings.json";
                ctx.LogDirectory = "C:\\temp\\Logs";
                string text = DiagnosticReport.Build(ctx);
                Assert(text.Contains("版本：" + BuildInfo.Number), "version missing");
                Assert(text.Contains("设备：MCHOSE A7 V3 Ultra+"), "device missing");
                Assert(text.Contains("自动刷新：已开启") && text.Contains("扫描状态：空闲"), "scan status missing");
                Assert(text.Contains("失败计数：普通 1 / 超时 0 / 快速 1"), "failure streaks missing");
                Assert(text.Contains("下次自动刷新："), "next refresh missing");
                Assert(text.Contains("监听状态：运行中（2 个活动接口）"), "listener status missing");
                Assert(text.Contains("刷新周期：45 秒（自定义）") && text.Contains("主题：浅色"), "settings summary missing");
                Assert(text.Contains("充满提醒：开") && text.Contains("低电量提醒：20% 开 / 10% 开 / 5% 开"), "notification summary missing");
                Assert(text.Contains("配置文件：C:\\temp\\settings.json") && text.Contains("日志目录：C:\\temp\\Logs"), "paths missing");
            });

            run("beta2 ScanCoordinator publishes next auto scan time and backs off after failure", delegate
            {
                string dir = NewTempDir("coord-next-auto");
                AppLog.Configure(dir);
                var done = new ManualResetEvent(false);
                bool fail = true;
                var exec = new DelegateScanExecutor();
                exec.Body = delegate(int id, string trigger, CancellationToken ct, Action<long> warn, ScanPlan plan)
                {
                    if (fail) return new ScanExecutionResult { Status = "error", ProcessExited = true, ErrorRaw = "forced" };
                    return new ScanExecutionResult { Status = "ok", ProcessExited = true, FullScan = plan.FullScan };
                };
                ScanCoordinator coord = null;
                try
                {
                    coord = new ScanCoordinator(exec, new ScanTimings { WarnMs = 1000, HardTimeoutMs = 2000, NormalFailureDelaysMs = new[] { 15000 } },
                        delegate { done.Set(); }, null);
                    coord.SetRecommendedIntervalMs(30000);
                    coord.SetAutoEnabled(false);
                    coord.SetAutoEnabled(true);
                    DateTime first = coord.NextAutoScanUtc;
                    Assert(first > DateTime.UtcNow.AddSeconds(20), "initial auto schedule should be ~30s ahead, got " + first.ToString("o"));
                    Assert(coord.Request("auto", false, false) && done.WaitOne(2000), "failing auto scan");
                    Assert(coord.NormalFailureStreak == 1, "failure streak");
                    DateTime afterFailure = coord.NextAutoScanUtc;
                    Assert(afterFailure > DateTime.UtcNow.AddSeconds(10) && afterFailure < DateTime.UtcNow.AddSeconds(25),
                        "auto schedule must include failure backoff, got " + afterFailure.ToString("o"));
                    Assert(coord.NextAutoAllowedUtc > DateTime.UtcNow, "backoff should be active");
                    fail = false;
                    coord.SetAutoEnabled(false);
                    Assert(coord.NextAutoScanUtc == DateTime.MinValue, "disabled auto must clear next scan time");
                }
                finally { if (coord != null) coord.Pause(); AppLog.Configure(null); DeleteTreeBestEffort(dir); }
            });

            run("beta2 MainForm renders new status copy, refresh captions and retry time", delegate
            {
                string dir = NewTempDir("mainform-status");
                AppLog.Configure(Path.Combine(dir, "logs"));
                MainForm form = null;
                try
                {
                    var store = AppSettingsStore.Load(Path.Combine(dir, "settings.json"), null);
                    store.Settings.smartRefresh = false;
                    store.Settings.realTimeListener = false;
                    form = new MainForm(true, store);
                    var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                    form.StartupEnabledProvider = delegate { return false; };
                    form.StartupRegistrationWriter = delegate(bool enabled, bool hidden) { return true; };
                    var lblStatus = (Label)typeof(MainForm).GetField("lblStatus", flags).GetValue(form);
                    var lblDetail = (Label)typeof(MainForm).GetField("lblDetail", flags).GetValue(form);
                    var btnRefresh = (Button)typeof(MainForm).GetField("btnRefresh", flags).GetValue(form);
                    var render = typeof(MainForm).GetMethod("RenderSelected", flags);

                    render.Invoke(form, null);
                    Assert(lblStatus.Text == "请连接 USB 接收器或数据线" && btnRefresh.Text == "重新检测", "no-device UI copy: " + lblStatus.Text + " / " + btnRefresh.Text);

                    var registry = (DeviceRegistry)typeof(MainForm).GetField("registry", flags).GetValue(form);
                    registry.ApplyScan(new[]
                    {
                        new BatteryResult
                        {
                            Ok = true, DeviceId = "dev:A", Product = "MCHOSE A7 V3 Ultra+", Protocol = "MC",
                            Battery = 15, ChargeStatus = 0, ConnectMode = 1, Vid = 0x3837, Pid = 0x1018,
                            Path = Path.Combine(dir, "missing"), InputLen = 64, OutputLen = 64, FeatureLen = 64, UsagePage = 0xFF01
                        }
                    }, null, true, 1, DateTime.UtcNow, DateTime.UtcNow);
                    render.Invoke(form, null);
                    Assert(lblStatus.Text == "15% 电量较低，建议充电", "low battery main-window copy: " + lblStatus.Text);
                    Assert(btnRefresh.Text == "立即刷新", "refresh caption for normal device");

                    typeof(MainForm).GetField("settings", flags).GetValue(form);
                    var settings = (AppSettings)typeof(MainForm).GetField("settings", flags).GetValue(form);
                    settings.customRefreshSeconds = 45;
                    int interval = (int)typeof(MainForm).GetMethod("ComputeAutoIntervalMs", flags).Invoke(form, null);
                    Assert(interval == 45000, "custom interval must drive coordinator period, got " + interval);
                    settings.customRefreshSeconds = 0;
                    settings.theme = "light";
                    form.ApplyTheme();
                    Assert(Theme.IsLight && form.BackColor == Theme.Bg, "light theme should apply to main form");
                    string diag = form.BuildDiagnosticText();
                    Assert(diag.Contains("版本：" + BuildInfo.Number) && diag.Contains("设备：MCHOSE A7 V3 Ultra+") &&
                        diag.Contains("监听状态：已关闭"), "main form diagnostic text incomplete");
                }
                finally
                {
                    Theme.Apply("dark");
                    if (form != null) { try { form.Dispose(); } catch { } }
                    AppLog.Configure(null);
                    DeleteTreeBestEffort(dir);
                }
            });

            run("beta2 SettingsForm applies options, custom period, theme and reset defaults", delegate
            {
                string dir = NewTempDir("settingsform");
                AppLog.Configure(Path.Combine(dir, "logs"));
                MainForm form = null;
                SettingsForm dialog = null;
                SettingsForm dialog2 = null;
                try
                {
                    string path = Path.Combine(dir, "settings.json");
                    var store = AppSettingsStore.Load(path, null);
                    store.Settings.smartRefresh = false;
                    store.Settings.realTimeListener = false;
                    store.Settings.notificationState["dev:A"] = 7;
                    Assert(store.Save(), "prepare store");
                    form = new MainForm(true, store);
                    bool startupOn = false;
                    form.StartupEnabledProvider = delegate { return startupOn; };
                    form.StartupRegistrationWriter = delegate(bool enabled, bool hidden)
                    {
                        startupOn = enabled;
                        return true;
                    };
                    var flags = BindingFlags.Instance | BindingFlags.NonPublic;

                    dialog = new SettingsForm(form);
                    var handle = dialog.Handle;
                    Assert(!dialog.cbStartup.Checked && !dialog.cbSmart.Checked && !dialog.cbRealtime.Checked, "initial UI state");
                    Assert(dialog.cbLow20.Checked && dialog.cbLow10.Checked && dialog.cbLow5.Checked && !dialog.cbFull.Checked, "notification defaults");
                    Assert(!dialog.AdvancedExpanded, "advanced options should be collapsed initially");
                    Assert(dialog.cboTheme.SelectedIndex == 0 && !dialog.numSeconds.Enabled, "theme/custom defaults");

                    dialog.btnAdvanced.PerformClick();
                    if (!dialog.AdvancedExpanded)
                        typeof(SettingsForm).GetMethod("OnAdvancedToggle", flags).Invoke(dialog, new object[] { dialog, EventArgs.Empty });
                    Assert(dialog.AdvancedExpanded, "advanced options should expand");

                    dialog.cbStartup.Checked = true;
                    dialog.cbStartupHidden.Checked = false;
                    dialog.cbLow20.Checked = false;
                    dialog.cbLow5.Checked = false;
                    dialog.cbFull.Checked = true;
                    dialog.cbCustom.Checked = true;
                    dialog.numSeconds.Value = 45;
                    dialog.cboTheme.SelectedIndex = 1;
                    typeof(SettingsForm).GetMethod("OnOk", flags).Invoke(dialog, new object[] { dialog, EventArgs.Empty });

                    Assert(dialog.DialogResult == DialogResult.OK, "dialog should accept valid settings");
                    Assert(startupOn, "startup registration writer should receive enabled");
                    Assert(!store.Settings.startupHidden && !store.Settings.notifications.low20 && store.Settings.notifications.low10 &&
                        !store.Settings.notifications.low5 && store.Settings.notifications.fullyCharged,
                        "options not applied to live settings");
                    Assert(store.Settings.customRefreshSeconds == 45 && store.Settings.theme == "light", "custom period/theme not applied");
                    Assert(Theme.IsLight && form.BackColor == Theme.Bg, "theme not applied to main window");
                    Assert(store.Settings.notificationState["dev:A"] == 7, "advanced options must not clear notification markers");

                    var reloaded = AppSettingsStore.Load(path, null);
                    Assert(!reloaded.Settings.startupHidden && reloaded.Settings.customRefreshSeconds == 45 &&
                        reloaded.Settings.theme == "light" && reloaded.Settings.notifications.fullyCharged &&
                        !reloaded.Settings.notifications.low5, "settings not persisted to JSON");
                    dialog.Dispose();
                    dialog = null;

                    dialog2 = new SettingsForm(form);
                    var handle2 = dialog2.Handle;
                    dialog2.cbLow20.Checked = false;
                    dialog2.cbCustom.Checked = true;
                    dialog2.numSeconds.Value = 120;
                    dialog2.cboTheme.SelectedIndex = 0;
                    typeof(SettingsForm).GetMethod("OnResetDefaults", flags).Invoke(dialog2, new object[] { dialog2, EventArgs.Empty });
                    Assert(dialog2.cbLow20.Checked && dialog2.cbLow10.Checked && dialog2.cbLow5.Checked && !dialog2.cbFull.Checked,
                        "reset should restore notification defaults");
                    Assert(!dialog2.cbStartup.Checked && dialog2.cbStartupHidden.Checked && dialog2.cbCloseToTray.Checked, "reset should restore general defaults");
                    Assert(!dialog2.cbCustom.Checked && dialog2.cboTheme.SelectedIndex == 0 && dialog2.cbSmart.Checked && dialog2.cbRealtime.Checked,
                        "reset should restore refresh/theme defaults");
                    Assert(!dialog2.numSeconds.Enabled, "custom seconds should disable after reset");
                }
                finally
                {
                    Theme.Apply("dark");
                    if (dialog != null) { try { dialog.Dispose(); } catch { } }
                    if (dialog2 != null) { try { dialog2.Dispose(); } catch { } }
                    if (form != null) { try { form.Dispose(); } catch { } }
                    AppLog.Configure(null);
                    DeleteTreeBestEffort(dir);
                }
            });

            run("beta2 tray menu is compact and single click toggles window visibility", delegate
            {
                string dir = NewTempDir("tray-menu");
                AppLog.Configure(Path.Combine(dir, "logs"));
                MainForm form = null;
                try
                {
                    var store = AppSettingsStore.Load(Path.Combine(dir, "settings.json"), null);
                    store.Settings.smartRefresh = false;
                    store.Settings.realTimeListener = false;
                    store.Save();
                    form = new MainForm(false, store);
                    form.StartupEnabledProvider = delegate { return false; };
                    form.StartupRegistrationWriter = delegate(bool enabled, bool hidden) { return true; };
                    var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                    var tray = (NotifyIcon)typeof(MainForm).GetField("tray", flags).GetValue(form);
                    var items = tray.ContextMenuStrip.Items;
                    Assert(items.Count == 7, "tray menu should have 7 entries, got " + items.Count);
                    Assert(items[0].Text == "打开窗口" && items[1].Text == "开机自启" && items[2].Text == "常驻托盘" &&
                        items[3].Text == "设备详情" && items[4].Text == "设置", "tray menu order/text mismatch");
                    Assert(items[5] is ToolStripSeparator && items[6].Text == "退出", "tray menu separator/exit mismatch");

                    // 暂停扫描再显示窗口，确保测试不启动真实扫描子进程。
                    typeof(MainForm).GetField("suspended", flags).SetValue(form, true);
                    form.Show();
                    Application.DoEvents();
                    Assert(form.Visible, "form should be visible after Show");
                    var toggle = typeof(MainForm).GetMethod("ToggleWindowFromTray", flags);
                    toggle.Invoke(form, null);
                    Assert(!form.Visible, "single click from visible should hide window");
                    toggle.Invoke(form, null);
                    Assert(form.Visible, "single click from hidden should show window");
                    toggle.Invoke(form, null);
                    Assert(!form.Visible, "single click again should hide window");
                    toggle.Invoke(form, null);
                    Assert(form.Visible, "single click again should show window");

                    typeof(MainForm).GetMethod("OnFormClosing", flags, null,
                        new[] { typeof(object), typeof(FormClosingEventArgs) }, null)
                        .Invoke(form, new object[] { form, new FormClosingEventArgs(CloseReason.UserClosing, false) });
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
        }
    }
}