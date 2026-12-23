using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace BatteryStrings.Tests
{
    internal static class Beta03Tests
    {
        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception("ASSERT: " + message);
        }

        private static string NewTempDir(string tag)
        {
            string dir = Path.Combine(Path.GetTempPath(), "BatteryStrings-beta03-" + tag + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void DeleteTreeBestEffort(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }

        private static DeviceState Device(string id, int battery, bool charging, bool full, bool offline, string protocol)
        {
            var d = new DeviceState
            {
                DeviceId = id,
                Product = "MCHOSE Mouse " + id,
                DisplayLabel = "MCHOSE Mouse " + id,
                Protocol = protocol ?? "MC",
                ConnectMode = protocol == "LC" ? 0 : 1,
                Battery = battery,
                LastValidBattery = battery,
                LastValidAtUtc = DateTime.UtcNow,
                LastUpdatedUtc = DateTime.UtcNow,
                Charging = charging,
                Full = full,
                ChargeStatus = full ? 2 : charging ? 1 : 0,
                MouseOffline = offline
            };
            return d;
        }

        private static BatteryHistoryEntry Entry(DateTime utc, int battery, string kind)
        {
            return new BatteryHistoryEntry { TimestampUtc = utc, DeviceId = "dev:A", DeviceName = "Mouse A", Battery = battery, Kind = kind };
        }

        public static void RunAll(Action<string, Action> run)
        {
            run("beta3 history recorder records valid changes and charge edges without high-frequency duplicates", delegate
            {
                var store = BatteryHistoryStore.InMemory();
                var recorder = new BatteryHistoryRecorder(store);
                DateTime now = DateTime.UtcNow;
                Assert(!recorder.Observe(null, now), "null device must be ignored");
                Assert(!recorder.Observe(Device("dev:A", 80, false, false, true, "MC"), now), "offline device must be ignored");
                var readError = Device("dev:A", 80, false, false, false, "MC");
                readError.ReadError = true;
                Assert(!recorder.Observe(readError, now), "read error must be ignored");

                Assert(recorder.Observe(Device("dev:A", 80, false, false, false, "MC"), now), "baseline should be recorded");
                Assert(store.Count == 1 && store.Snapshot()[0].Kind == "change" && store.Snapshot()[0].Battery == 80, "baseline entry");
                Assert(!recorder.Observe(Device("dev:A", 80, false, false, false, "MC"), now.AddSeconds(5)), "same battery must not repeat");
                Assert(!recorder.Observe(Device("dev:A", 80, false, false, false, "MC"), now.AddSeconds(10)), "duplicate report must not repeat");
                Assert(recorder.Observe(Device("dev:A", 79, false, false, false, "MC"), now.AddSeconds(20)), "battery change recorded");
                Assert(recorder.Observe(Device("dev:A", 79, true, false, false, "MC"), now.AddSeconds(30)), "charge start recorded");
                Assert(!recorder.Observe(Device("dev:A", 90, true, false, false, "MC"), now.AddSeconds(40)), "charging steps must not be recorded every percent");
                Assert(!recorder.Observe(Device("dev:A", 99, true, false, false, "MC"), now.AddSeconds(50)), "charging steps must not accumulate");
                Assert(recorder.Observe(Device("dev:A", 100, false, true, false, "MC"), now.AddSeconds(60)), "full recorded");
                Assert(!recorder.Observe(Device("dev:A", 100, false, true, false, "MC"), now.AddSeconds(70)), "full repeat ignored");
                Assert(recorder.Observe(Device("dev:A", 100, false, false, false, "MC"), now.AddSeconds(80)), "charge end recorded on unplug");
                Assert(recorder.Observe(Device("dev:A", 99, false, false, false, "MC"), now.AddSeconds(90)), "post-charge change recorded");

                List<BatteryHistoryEntry> all = store.Snapshot();
                string kinds = "";
                foreach (BatteryHistoryEntry e in all) kinds += e.Kind + ",";
                Assert(kinds == "change,change,charge_start,full,charge_end,change,", "unexpected event sequence: " + kinds);
                Assert(all[3].Battery == 100 && all[4].Battery == 100, "full/charge_end battery values");

                // LC 有线未充电设备同样记录有效电量变化与基线。
                Assert(recorder.Observe(Device("dev:LC", 70, false, false, false, "LC"), now), "new device baseline");
                Assert(recorder.Observe(Device("dev:LC", 69, false, false, false, "LC"), now.AddSeconds(10)), "LC change recorded");
            });

            run("beta3 history store keeps seven days, bounds entries, survives corrupt file and round-trips JSON", delegate
            {
                string dir = NewTempDir("history-store");
                AppLog.Configure(Path.Combine(dir, "logs"));
                try
                {
                    string path = Path.Combine(dir, "history.json");
                    var store = BatteryHistoryStore.Load(path);
                    DateTime now = DateTime.UtcNow;
                    Assert(store.Add(Entry(now.AddDays(-8), 80, "change"), now.AddDays(-8)), "add old entry");
                    Assert(store.Count == 1, "old entry initially stored relative to its own time");
                    Assert(store.Add(Entry(now.AddMinutes(-10), 75, "change"), now), "add recent entry");
                    Assert(store.Count == 1 && store.Snapshot()[0].Battery == 75, "entry older than 7 days should be pruned");
                    Assert(store.Add(Entry(now.AddMinutes(-5), 74, "change"), now), "second recent entry");
                    Assert(store.Add(Entry(now, 50, "charge_start"), now), "charge_start entry");
                    Assert(File.Exists(path), "history file missing");
                    Assert(Directory.GetFiles(dir, "*.tmp").Length == 0, "temp file leaked");

                    var reloaded = BatteryHistoryStore.Load(path);
                    List<BatteryHistoryEntry> snap = reloaded.Snapshot();
                    Assert(snap.Count == 3 && snap[0].Battery == 75 && snap[2].Kind == "charge_start", "history did not round-trip");
                    Assert(snap[0].TimestampUtc.Kind == DateTimeKind.Utc, "loaded timestamps should be UTC");
                    Assert(Math.Abs((snap[1].TimestampUtc - now.AddMinutes(-5)).TotalSeconds) < 1.5, "timestamp precision lost");

                    // 记录器从已存记录恢复状态，重启后同电量不重复写基线。
                    var recorder = new BatteryHistoryRecorder(reloaded);
                    Assert(!recorder.Observe(Device("dev:A", 50, true, false, false, "MC"), now.AddSeconds(5)), "restart must not duplicate charging baseline");
                    Assert(recorder.Observe(Device("dev:A", 100, false, true, false, "MC"), now.AddSeconds(15)), "full after restart recorded");
                    Assert(reloaded.Count == 4, "full should append one entry");

                    const string bad = "{ broken-history";
                    File.WriteAllText(path, bad);
                    var recovered = BatteryHistoryStore.Load(path);
                    Assert(recovered.Count == 0, "corrupt history should recover empty");
                    Assert(!string.IsNullOrEmpty(recovered.LastBackupPath) && File.Exists(recovered.LastBackupPath), "corrupt backup missing");
                    Assert(File.ReadAllText(recovered.LastBackupPath) == bad, "corrupt backup content changed");
                    Assert(File.Exists(path) && File.ReadAllText(path).Contains("entries"), "recovered history file not valid JSON");
                }
                finally { AppLog.Configure(null); DeleteTreeBestEffort(dir); }
            });

            run("beta3 history stats compute recorded use, last full, daily drain and estimate range", delegate
            {
                DateTime nowLocal = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Local);
                DateTime nowUtc = nowLocal.ToUniversalTime();
                var entries = new List<BatteryHistoryEntry>();
                entries.Add(Entry(nowUtc.AddDays(-9), 20, "change")); // 超出 7 天，应被忽略
                DateTime t = nowUtc.AddHours(-3);
                entries.Add(Entry(t, 80, "change"));                        // baseline
                entries.Add(Entry(t.AddMinutes(30), 65, "change"));         // 30 min, drop 15
                entries.Add(Entry(t.AddMinutes(60), 50, "change"));         // 30 min, drop 15 => 1h, drop 30
                entries.Add(Entry(t.AddMinutes(70), 50, "charge_start"));   // charging starts
                entries.Add(Entry(t.AddMinutes(100), 100, "full"));         // charging boundary
                entries.Add(Entry(t.AddMinutes(110), 100, "charge_end"));   // unplug boundary
                entries.Add(Entry(t.AddMinutes(300), 95, "change"));        // 190 min gap > 90 min => excluded (sleep/offline gap)
                entries.Add(Entry(t.AddMinutes(480), 90, "change"));        // 180 min gap > 90 min => excluded
                foreach (BatteryHistoryEntry e in entries) e.DeviceId = "dev:A";

                BatteryHistoryStats s = BatteryHistoryStats.Compute(entries, "dev:A", 40, nowLocal);
                Assert(s.HasData && s.Series.Count == 8, "series should exclude old entry, got " + s.Series.Count);
                Assert(s.RecordedUse.TotalSeconds == 3600, "recorded use should be exactly 1 hour, got " + s.RecordedUse);
                Assert(s.TotalDischargeDrop == 30, "total discharge drop should be 30, got " + s.TotalDischargeDrop);
                Assert(s.AverageDailyDrainPercent.HasValue && Math.Abs(s.AverageDailyDrainPercent.Value - 720.0) < 0.01,
                    "daily drain should be 720%/day, got " + s.AverageDailyDrainPercent);
                Assert(s.EstimateAvailable, "estimate should be available: " + s.InsufficientReason);
                Assert(Math.Abs(s.EstimateHours - (40.0 / 30.0)) < 0.001, "estimate hours, got " + s.EstimateHours);
                Assert(Math.Abs(s.EstimateMinHours - s.EstimateHours * 0.8) < 0.001 && Math.Abs(s.EstimateMaxHours - s.EstimateHours * 1.2) < 0.001,
                    "estimate range must be ±20%");
                Assert(s.LastFullLocal.HasValue && s.LastFullLocal.Value == t.AddMinutes(100).ToLocalTime(), "last full time");
                Assert(s.Days.Count == 7, "seven day summaries");
                string summary = BatteryHistoryFormatter.SummaryLines(s);
                Assert(summary.Contains("上次充满：") && summary.Contains("日均耗电量：720.0% / 天") &&
                    summary.Contains("实际可记录使用时长：1 小时 0 分钟") && summary.Contains("预计续航：约 1.3 小时（范围"),
                    "summary lines: " + summary);

                // 数据不足：不给出预计续航并说明原因。
                var small = new List<BatteryHistoryEntry>();
                small.Add(Entry(nowUtc.AddMinutes(-20), 80, "change"));
                small.Add(Entry(nowUtc.AddMinutes(-10), 78, "change"));
                BatteryHistoryStats insufficient = BatteryHistoryStats.Compute(small, "dev:A", 78, nowLocal);
                Assert(!insufficient.EstimateAvailable && insufficient.InsufficientReason.Contains("不足"), "insufficient sample must not estimate");
                Assert(!insufficient.LastFullLocal.HasValue, "no full record");
                string text2 = BatteryHistoryFormatter.SummaryLines(insufficient);
                Assert(text2.Contains("上次充满：暂无记录") && text2.Contains("暂无法估算"), "insufficient summary: " + text2);

                // 无效当前电量时也不估算。
                BatteryHistoryStats noCurrent = BatteryHistoryStats.Compute(entries, "dev:A", -1, nowLocal);
                Assert(!noCurrent.EstimateAvailable && noCurrent.InsufficientReason.Contains("当前无有效电量"), "missing current battery must not estimate");
            });

            run("beta3 settings history switch defaults off, persists and reset restores off", delegate
            {
                string dir = NewTempDir("settings-history");
                AppLog.Configure(Path.Combine(dir, "logs"));
                MainForm form = null;
                SettingsForm dialog = null;
                try
                {
                    string path = Path.Combine(dir, "settings.json");
                    var store = AppSettingsStore.Load(path, null);
                    store.Settings.smartRefresh = false;
                    store.Settings.realTimeListener = false;
                    Assert(store.Save(), "prepare store");
                    form = new MainForm(true, store);
                    form.StartupEnabledProvider = delegate { return false; };
                    form.StartupRegistrationWriter = delegate(bool enabled, bool hidden) { return true; };
                    var flags = BindingFlags.Instance | BindingFlags.NonPublic;

                    dialog = new SettingsForm(form);
                    var handle = dialog.Handle;
                    Assert(!dialog.cbHistory.Checked, "history must default off in settings UI");
                    dialog.cbHistory.Checked = true;
                    typeof(SettingsForm).GetMethod("OnOk", flags).Invoke(dialog, new object[] { dialog, EventArgs.Empty });
                    Assert(dialog.DialogResult == DialogResult.OK, "dialog accept");
                    Assert(store.Settings.historyEnabled, "history switch not applied");
                    Assert(AppSettingsStore.Load(path, null).Settings.historyEnabled, "history switch not persisted");
                    Assert(form.BuildDiagnosticText().Contains("电量历史：开（记录 0 条）"), "diagnostic should show history state and count");
                    dialog.Dispose();
                    dialog = null;

                    dialog = new SettingsForm(form);
                    var handle2 = dialog.Handle;
                    Assert(dialog.cbHistory.Checked, "reopened dialog should reflect enabled history");
                    typeof(SettingsForm).GetMethod("OnResetDefaults", flags).Invoke(dialog, new object[] { dialog, EventArgs.Empty });
                    Assert(!dialog.cbHistory.Checked, "reset defaults should turn history off");
                }
                finally
                {
                    if (dialog != null) { try { dialog.Dispose(); } catch { } }
                    if (form != null) { try { form.Dispose(); } catch { } }
                    AppLog.Configure(null);
                    DeleteTreeBestEffort(dir);
                }
            });

            run("beta3 MainForm records history only when enabled and persists across restart", delegate
            {
                string dir = NewTempDir("mainform-history");
                AppLog.Configure(Path.Combine(dir, "logs"));
                MainForm form = null;
                MainForm form2 = null;
                MainForm disabledForm = null;
                try
                {
                    string settingsPath = Path.Combine(dir, "settings.json");
                    string historyPath = Path.Combine(dir, "history.json");
                    var store = AppSettingsStore.Load(settingsPath, null);
                    store.Settings.smartRefresh = false;
                    store.Settings.realTimeListener = false;
                    store.Settings.historyEnabled = true;
                    Assert(store.Save(), "prepare enabled store");
                    form = new MainForm(true, store);
                    form.StartupEnabledProvider = delegate { return false; };
                    form.StartupRegistrationWriter = delegate(bool enabled, bool hidden) { return true; };
                    var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                    var apply = typeof(MainForm).GetMethod("ApplyScanCompletion", flags);
                    int scanId = 1;
                    Action<int> scan = delegate(int battery)
                    {
                        var completion = new ScanCompletion { ScanId = scanId++, Succeeded = true, FullScan = true, ScanStartedUtc = DateTime.UtcNow.AddSeconds(-1) };
                        completion.Results.Add(new BatteryResult
                        {
                            Ok = true, DeviceId = "dev:A", Product = "MCHOSE Mouse A", Protocol = "MC",
                            Battery = battery, ChargeStatus = 0, ConnectMode = 1, Vid = 0x3837, Pid = 0x1018,
                            Path = Path.Combine(dir, "missing"), InputLen = 64, OutputLen = 64, FeatureLen = 64, UsagePage = 0xFF01
                        });
                        apply.Invoke(form, new object[] { completion });
                    };
                    scan(80);
                    Assert(File.Exists(historyPath), "enabled history should write history.json");
                    var h1 = BatteryHistoryStore.Load(historyPath);
                    Assert(h1.Count == 1 && h1.Snapshot()[0].Battery == 80 && h1.Snapshot()[0].Kind == "change", "baseline entry missing");
                    scan(80);
                    Assert(BatteryHistoryStore.Load(historyPath).Count == 1, "unchanged battery must not add history entries");
                    scan(76);
                    var h2 = BatteryHistoryStore.Load(historyPath);
                    Assert(h2.Count == 2 && h2.Snapshot()[1].Battery == 76, "battery change should be recorded");
                    Assert(store.Settings.historyEnabled, "flag remains on");

                    typeof(MainForm).GetMethod("OnFormClosing", flags, null, new[] { typeof(object), typeof(FormClosingEventArgs) }, null)
                        .Invoke(form, new object[] { form, new FormClosingEventArgs(CloseReason.UserClosing, false) });
                    form.Dispose();
                    form = null;

                    // 重启：从 history.json 恢复最新状态，不重复写基线；再次变化正常追加。
                    var store2 = AppSettingsStore.Load(settingsPath, null);
                    form2 = new MainForm(true, store2);
                    form2.StartupEnabledProvider = delegate { return false; };
                    form2.StartupRegistrationWriter = delegate(bool enabled, bool hidden) { return true; };
                    var apply2 = typeof(MainForm).GetMethod("ApplyScanCompletion", flags);
                    Action<int> scan2 = delegate(int battery)
                    {
                        var completion = new ScanCompletion { ScanId = scanId++, Succeeded = true, FullScan = true, ScanStartedUtc = DateTime.UtcNow.AddSeconds(-1) };
                        completion.Results.Add(new BatteryResult
                        {
                            Ok = true, DeviceId = "dev:A", Product = "MCHOSE Mouse A", Protocol = "MC",
                            Battery = battery, ChargeStatus = 0, ConnectMode = 1, Vid = 0x3837, Pid = 0x1018,
                            Path = Path.Combine(dir, "missing2"), InputLen = 64, OutputLen = 64, FeatureLen = 64, UsagePage = 0xFF01
                        });
                        apply2.Invoke(form2, new object[] { completion });
                    };
                    scan2(76);
                    Assert(BatteryHistoryStore.Load(historyPath).Count == 2, "restart must not duplicate baseline");
                    scan2(70);
                    var h3 = BatteryHistoryStore.Load(historyPath);
                    Assert(h3.Count == 3 && h3.Snapshot()[2].Battery == 70, "post-restart change should append");
                    typeof(MainForm).GetMethod("OnFormClosing", flags, null, new[] { typeof(object), typeof(FormClosingEventArgs) }, null)
                        .Invoke(form2, new object[] { form2, new FormClosingEventArgs(CloseReason.UserClosing, false) });
                    form2.Dispose();
                    form2 = null;

                    // 默认关闭：不产生 history.json。
                    string dir2 = NewTempDir("mainform-history-off");
                    try
                    {
                        string offSettings = Path.Combine(dir2, "settings.json");
                        var offStore = AppSettingsStore.Load(offSettings, null);
                        offStore.Settings.smartRefresh = false;
                        offStore.Settings.realTimeListener = false;
                        offStore.Save();
                        Assert(!offStore.Settings.historyEnabled, "history default must be off");
                        disabledForm = new MainForm(true, offStore);
                        disabledForm.StartupEnabledProvider = delegate { return false; };
                        disabledForm.StartupRegistrationWriter = delegate(bool enabled, bool hidden) { return true; };
                        var completion = new ScanCompletion { ScanId = 900, Succeeded = true, FullScan = true, ScanStartedUtc = DateTime.UtcNow.AddSeconds(-1) };
                        completion.Results.Add(new BatteryResult
                        {
                            Ok = true, DeviceId = "dev:A", Product = "MCHOSE Mouse A", Protocol = "MC",
                            Battery = 80, ChargeStatus = 0, ConnectMode = 1, Vid = 0x3837, Pid = 0x1018,
                            Path = Path.Combine(dir2, "missing"), InputLen = 64, OutputLen = 64, FeatureLen = 64, UsagePage = 0xFF01
                        });
                        typeof(MainForm).GetMethod("ApplyScanCompletion", flags).Invoke(disabledForm, new object[] { completion });
                        Assert(!File.Exists(Path.Combine(dir2, "history.json")), "disabled history must not create history.json");
                        typeof(MainForm).GetMethod("OnFormClosing", flags, null, new[] { typeof(object), typeof(FormClosingEventArgs) }, null)
                            .Invoke(disabledForm, new object[] { disabledForm, new FormClosingEventArgs(CloseReason.UserClosing, false) });
                        disabledForm.Dispose();
                        disabledForm = null;
                    }
                    finally { DeleteTreeBestEffort(dir2); }
                }
                finally
                {
                    if (form != null) { try { form.Dispose(); } catch { } }
                    if (form2 != null) { try { form2.Dispose(); } catch { } }
                    if (disabledForm != null) { try { disabledForm.Dispose(); } catch { } }
                    AppLog.Configure(null);
                    DeleteTreeBestEffort(dir);
                }
            });

            run("beta3 history form shows summary and draws seven-day chart", delegate
            {
                string dir = NewTempDir("history-form");
                AppLog.Configure(Path.Combine(dir, "logs"));
                MainForm form = null;
                HistoryForm historyForm = null;
                System.Drawing.Bitmap bitmap = null;
                try
                {
                    var store = AppSettingsStore.Load(Path.Combine(dir, "settings.json"), null);
                    store.Settings.smartRefresh = false;
                    store.Settings.realTimeListener = false;
                    store.Settings.historyEnabled = true;
                    store.Save();
                    string historyPath = Path.Combine(dir, "history.json");
                    var historyStore = BatteryHistoryStore.Load(historyPath);
                    DateTime now = DateTime.UtcNow;
                    historyStore.Add(new BatteryHistoryEntry { TimestampUtc = now.AddHours(-4), DeviceId = "dev:A", DeviceName = "Mouse A", Battery = 80, Kind = "change" }, now);
                    historyStore.Add(new BatteryHistoryEntry { TimestampUtc = now.AddHours(-3.5), DeviceId = "dev:A", DeviceName = "Mouse A", Battery = 65, Kind = "change" }, now);
                    historyStore.Add(new BatteryHistoryEntry { TimestampUtc = now.AddHours(-3), DeviceId = "dev:A", DeviceName = "Mouse A", Battery = 50, Kind = "change" }, now);
                    historyStore.Add(new BatteryHistoryEntry { TimestampUtc = now.AddHours(-1), DeviceId = "dev:A", DeviceName = "Mouse A", Battery = 100, Kind = "full" }, now);
                    form = new MainForm(true, store);
                    form.StartupEnabledProvider = delegate { return false; };
                    form.StartupRegistrationWriter = delegate(bool enabled, bool hidden) { return true; };
                    historyForm = new HistoryForm(form);
                    var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                    var cbo = (ComboBox)typeof(HistoryForm).GetField("cboDevice", flags).GetValue(historyForm);
                    var summary = (Label)typeof(HistoryForm).GetField("lblSummary", flags).GetValue(historyForm);
                    Assert(cbo.Items.Count == 1 && (string)cbo.Items[0] == "Mouse A", "device combo items");
                    Assert(summary.Text.Contains("上次充满：") && summary.Text.Contains("实际可记录使用时长：1 小时 0 分钟") &&
                        summary.Text.Contains("日均耗电量：720.0% / 天") && summary.Text.Contains("预计续航：暂无法估算（当前无有效电量）"),
                        "history form summary: " + summary.Text);
                    var chart = (Panel)typeof(HistoryForm).GetField("chartPanel", flags).GetValue(historyForm);
                    bitmap = new System.Drawing.Bitmap(chart.Width, chart.Height);
                    using (var g = System.Drawing.Graphics.FromImage(bitmap))
                    {
                        var args = new PaintEventArgs(g, new System.Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height));
                        typeof(HistoryForm).GetMethod("OnChartPaint", flags).Invoke(historyForm, new object[] { chart, args });
                    }
                    Assert(true, "chart painted without exception");
                }
                finally
                {
                    if (bitmap != null) bitmap.Dispose();
                    if (historyForm != null) { try { historyForm.Dispose(); } catch { } }
                    if (form != null) { try { form.Dispose(); } catch { } }
                    AppLog.Configure(null);
                    DeleteTreeBestEffort(dir);
                }
            });

            run("beta3 stress 500 show/hide cycles keep GDI USER and handle counts stable", delegate
            {
                string dir = NewTempDir("stress-showhide");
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
                    typeof(MainForm).GetField("suspended", flags).SetValue(form, true);
                    form.Show();
                    Application.DoEvents();
                    Assert(form.Visible, "form should be visible before cycling");
                    var toggle = typeof(MainForm).GetMethod("ToggleWindowFromTray", flags);
                    // 预热几轮，避免首次窗口消息初始化计入差异。
                    for (int i = 0; i < 10; i++) { toggle.Invoke(form, null); toggle.Invoke(form, null); }
                    Application.DoEvents();
                    ResourceCounts before = ResourceCounts.Capture();
                    for (int i = 0; i < 500; i++)
                    {
                        toggle.Invoke(form, null);
                        toggle.Invoke(form, null);
                        if (i % 50 == 0) Application.DoEvents();
                    }
                    Application.DoEvents();
                    ResourceCounts after = ResourceCounts.Capture();
                    Assert(form.Visible, "form should end visible after cycles");
                    Assert(after.Gdi - before.Gdi <= 10, "GDI leak after 500 cycles: " + before.Gdi + " -> " + after.Gdi);
                    Assert(after.User - before.User <= 10, "USER leak after 500 cycles: " + before.User + " -> " + after.User);
                    Assert(after.Handles - before.Handles <= 60, "handle growth after 500 cycles: " + before.Handles + " -> " + after.Handles);
                    typeof(MainForm).GetMethod("OnFormClosing", flags, null, new[] { typeof(object), typeof(FormClosingEventArgs) }, null)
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

            run("beta3 stress 500 rapid manual refresh requests coalesce to one in-flight plus one pending", delegate
            {
                string dir = NewTempDir("stress-refresh");
                AppLog.Configure(dir);
                var gate = new ManualResetEvent(false);
                var started = new ManualResetEvent(false);
                var twoDone = new ManualResetEvent(false);
                int completions = 0;
                var exec = new DelegateScanExecutor();
                exec.Body = delegate(int id, string trigger, CancellationToken ct, Action<long> warn, ScanPlan plan)
                {
                    started.Set();
                    gate.WaitOne(3000);
                    var r = new ScanExecutionResult { Status = "ok", ProcessExited = true, FullScan = plan.FullScan };
                    r.Results.Add(new BatteryResult { Ok = true, Battery = 88, DeviceId = "dev:A", Protocol = "MC" });
                    return r;
                };
                ScanCoordinator coord = null;
                try
                {
                    var timings = new ScanTimings { WarnMs = 5000, HardTimeoutMs = 6000 };
                    coord = new ScanCoordinator(exec, timings, delegate(ScanCompletion c)
                    {
                        if (Interlocked.Increment(ref completions) == 2) twoDone.Set();
                    }, null);
                    coord.SetAutoEnabled(false);
                    Assert(coord.Request("ui-manual", true, true), "first manual refresh should start");
                    Assert(started.WaitOne(1500), "executor did not start");
                    for (int i = 0; i < 500; i++) coord.Request("ui-manual", true, false);
                    Assert(exec.Calls == 1, "500 rapid requests must not start extra executors, calls=" + exec.Calls);
                    gate.Set();
                    Assert(twoDone.WaitOne(3000), "one coalesced pending scan should complete after the in-flight one");
                    Thread.Sleep(250);
                    Assert(exec.Calls == 2, "expected exactly original + one coalesced scan, calls=" + exec.Calls);
                    Assert(completions == 2, "expected exactly two completions, got " + completions);
                    Assert(!coord.InFlight, "coordinator should be idle after coalesced scan");
                }
                finally { if (coord != null) coord.Pause(); AppLog.Configure(null); DeleteTreeBestEffort(dir); }
            });

            run("beta3 stress 100 device switches keep selection and tray text consistent", delegate
            {
                string dir = NewTempDir("stress-switch");
                AppLog.Configure(Path.Combine(dir, "logs"));
                MainForm form = null;
                try
                {
                    var store = AppSettingsStore.Load(Path.Combine(dir, "settings.json"), null);
                    store.Settings.smartRefresh = false;
                    store.Settings.realTimeListener = false;
                    store.Save();
                    form = new MainForm(true, store);
                    form.StartupEnabledProvider = delegate { return false; };
                    form.StartupRegistrationWriter = delegate(bool enabled, bool hidden) { return true; };
                    var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                    var registry = (DeviceRegistry)typeof(MainForm).GetField("registry", flags).GetValue(form);
                    var results = new List<BatteryResult>();
                    results.Add(new BatteryResult { Ok = true, DeviceId = "dev:A", Product = "Mouse A", Protocol = "MC", Battery = 90, ConnectMode = 1, Vid = 0x3837, Pid = 0x1018, Path = Path.Combine(dir, "a"), InputLen = 64, OutputLen = 64, FeatureLen = 64, UsagePage = 0xFF01 });
                    results.Add(new BatteryResult { Ok = true, DeviceId = "dev:B", Product = "Mouse B", Protocol = "MC", Battery = 40, ConnectMode = 1, Vid = 0x3837, Pid = 0x1019, Path = Path.Combine(dir, "b"), InputLen = 64, OutputLen = 64, FeatureLen = 64, UsagePage = 0xFF01 });
                    registry.ApplyScan(results, null, true, 1, DateTime.UtcNow, DateTime.UtcNow);
                    var render = typeof(MainForm).GetMethod("RenderSelected", flags);
                    var tray = (NotifyIcon)typeof(MainForm).GetField("tray", flags).GetValue(form);
                    render.Invoke(form, null);
                    ResourceCounts before = ResourceCounts.Capture();
                    string expectedFirst = registry.SelectedDeviceId;
                    for (int i = 0; i < 100; i++)
                    {
                        string want = i % 2 == 0 ? "dev:A" : "dev:B";
                        Assert(registry.Select(want), "select failed at iteration " + i);
                        render.Invoke(form, null);
                        Assert(registry.SelectedDeviceId == want, "selection mismatch at " + i);
                        string expectedTray = want == "dev:A" ? "90%" : "40%";
                        Assert(tray.Text.Contains(expectedTray) && tray.Text.Contains("Mouse " + want.Substring(want.Length - 1)),
                            "tray text mismatch at " + i + ": " + tray.Text);
                    }
                    ResourceCounts after = ResourceCounts.Capture();
                    Assert(after.Gdi - before.Gdi <= 5, "GDI growth after 100 switches: " + before.Gdi + " -> " + after.Gdi);
                    Assert(after.User - before.User <= 5, "USER growth after 100 switches: " + before.User + " -> " + after.User);
                    Assert(!string.IsNullOrEmpty(expectedFirst), "first selection present");
                    typeof(MainForm).GetMethod("OnFormClosing", flags, null, new[] { typeof(object), typeof(FormClosingEventArgs) }, null)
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

            run("beta3 layout scaling at 150 percent keeps controls inside the larger client area", delegate
            {
                string dir = NewTempDir("dpi-layout");
                AppLog.Configure(Path.Combine(dir, "logs"));
                MainForm form = null;
                try
                {
                    var store = AppSettingsStore.Load(Path.Combine(dir, "settings.json"), null);
                    store.Settings.smartRefresh = false;
                    store.Settings.realTimeListener = false;
                    store.Save();
                    form = new MainForm(true, store);
                    var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                    var layout = typeof(MainForm).GetMethod("LayoutDevice", flags);
                    var panel = (Control)typeof(MainForm).GetField("batteryPanel", flags).GetValue(form);
                    var btn = (Control)typeof(MainForm).GetField("btnRefresh", flags).GetValue(form);
                    form.ClientSize = new Size(624, 438); // 416 x 1.5
                    layout.Invoke(form, new object[] { false });
                    Assert(panel.Left == 36 && panel.Top == 114 && panel.Width == 552 && panel.Height == 156,
                        "150% layout of battery panel unexpected: " + panel.Bounds);
                    Assert(btn.Right <= form.ClientSize.Width && btn.Bottom <= form.ClientSize.Height,
                        "refresh button outside scaled client area: " + btn.Bounds + " in " + form.ClientSize);
                    Assert(form.ClientSize.Height == (int)(292 * 1.5), "scaled height mismatch: " + form.ClientSize.Height);
                }
                finally
                {
                    if (form != null) { try { form.Dispose(); } catch { } }
                    AppLog.Configure(null);
                    DeleteTreeBestEffort(dir);
                }
            });

            run("beta3 hidden startup scan refresh keeps window full-size and tray click restores complete layout", delegate
            {
                string dir = NewTempDir("hidden-startup-restore");
                AppLog.Configure(Path.Combine(dir, "logs"));
                MainForm form = null;
                try
                {
                    var store = AppSettingsStore.Load(Path.Combine(dir, "settings.json"), null);
                    store.Settings.smartRefresh = false;
                    store.Settings.realTimeListener = false;
                    store.Save();
                    form = new MainForm(true, store);
                    form.StartupEnabledProvider = delegate { return false; };
                    form.StartupRegistrationWriter = delegate(bool enabled, bool hidden) { return true; };
                    var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                    typeof(MainForm).GetField("suspended", flags).SetValue(form, true);
                    var toggle = typeof(MainForm).GetMethod("ToggleWindowFromTray", flags);
                    var apply = typeof(MainForm).GetMethod("ApplyScanCompletion", flags);
                    var panel = (Control)typeof(MainForm).GetField("batteryPanel", flags).GetValue(form);
                    var btn = (Control)typeof(MainForm).GetField("btnRefresh", flags).GetValue(form);

                    form.Show();
                    Application.DoEvents();
                    Assert(!form.Visible, "hidden startup must stay hidden in tray");
                    Assert(form.WindowState == FormWindowState.Normal, "hidden startup must not stay minimized");
                    Assert(form.ClientSize.Width >= 400 && form.ClientSize.Height >= 280, "hidden startup client size collapsed: " + form.ClientSize);

                    var completion = new ScanCompletion { ScanId = 1, Succeeded = true, FullScan = true, ScanStartedUtc = DateTime.UtcNow.AddSeconds(-1) };
                    completion.Results.Add(new BatteryResult
                    {
                        Ok = true, DeviceId = "dev:A", Product = "Mouse A", Protocol = "MC", Battery = 80,
                        ChargeStatus = 0, ConnectMode = 1, Vid = 0x3837, Pid = 0x1018,
                        Path = Path.Combine(dir, "a"), InputLen = 64, OutputLen = 64, FeatureLen = 64, UsagePage = 0xFF01
                    });
                    completion.Results.Add(new BatteryResult
                    {
                        Ok = true, DeviceId = "dev:B", Product = "Mouse B", Protocol = "MC", Battery = 40,
                        ChargeStatus = 0, ConnectMode = 1, Vid = 0x3837, Pid = 0x1019,
                        Path = Path.Combine(dir, "b"), InputLen = 64, OutputLen = 64, FeatureLen = 64, UsagePage = 0xFF01
                    });
                    apply.Invoke(form, new object[] { completion });
                    Application.DoEvents();
                    Assert(!form.Visible, "scan refresh must not show hidden startup window");
                    Assert(form.ClientSize.Width >= 400 && form.ClientSize.Height >= 320, "layout while hidden collapsed window size: " + form.ClientSize);
                    Assert(panel.Width >= 360 && btn.Width >= 110, "layout while hidden collapsed controls: panel=" + panel.Bounds + " btn=" + btn.Bounds);

                    IntPtr handleBefore = form.Handle;
                    toggle.Invoke(form, null);
                    Application.DoEvents();
                    Assert(form.Visible && form.WindowState == FormWindowState.Normal, "tray click must restore a normal window");
                    Assert(form.Handle == handleBefore, "restoring window must not recreate handle");
                    Assert(form.ClientSize.Width >= 400 && form.ClientSize.Height >= 320, "restored client size unusable: " + form.ClientSize);
                    Assert(panel.Width >= 360 && btn.Right <= form.ClientSize.Width && btn.Bottom <= form.ClientSize.Height,
                        "restored controls outside window: panel=" + panel.Bounds + " btn=" + btn.Bounds + " client=" + form.ClientSize);

                    typeof(MainForm).GetMethod("OnFormClosing", flags, null, new[] { typeof(object), typeof(FormClosingEventArgs) }, null)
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

            run("beta3 layout while minimized and tray restore keeps full window and stable handle", delegate
            {
                string dir = NewTempDir("minimize-restore");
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
                    typeof(MainForm).GetField("suspended", flags).SetValue(form, true);
                    var toggle = typeof(MainForm).GetMethod("ToggleWindowFromTray", flags);
                    var apply = typeof(MainForm).GetMethod("ApplyScanCompletion", flags);
                    var panel = (Control)typeof(MainForm).GetField("batteryPanel", flags).GetValue(form);
                    var btn = (Control)typeof(MainForm).GetField("btnRefresh", flags).GetValue(form);

                    form.Show();
                    Application.DoEvents();
                    IntPtr handleBefore = form.Handle;
                    form.WindowState = FormWindowState.Minimized;
                    Application.DoEvents();
                    Assert(!form.Visible && form.WindowState == FormWindowState.Minimized, "minimize should hide to tray");

                    var completion = new ScanCompletion { ScanId = 1, Succeeded = true, FullScan = true, ScanStartedUtc = DateTime.UtcNow.AddSeconds(-1) };
                    completion.Results.Add(new BatteryResult
                    {
                        Ok = true, DeviceId = "dev:A", Product = "Mouse A", Protocol = "MC", Battery = 80,
                        ChargeStatus = 0, ConnectMode = 1, Vid = 0x3837, Pid = 0x1018,
                        Path = Path.Combine(dir, "a"), InputLen = 64, OutputLen = 64, FeatureLen = 64, UsagePage = 0xFF01
                    });
                    completion.Results.Add(new BatteryResult
                    {
                        Ok = true, DeviceId = "dev:B", Product = "Mouse B", Protocol = "MC", Battery = 40,
                        ChargeStatus = 0, ConnectMode = 1, Vid = 0x3837, Pid = 0x1019,
                        Path = Path.Combine(dir, "b"), InputLen = 64, OutputLen = 64, FeatureLen = 64, UsagePage = 0xFF01
                    });
                    apply.Invoke(form, new object[] { completion });
                    Application.DoEvents();
                    Assert(!form.Visible, "scan refresh must not show minimized window");
                    Assert(form.ClientSize.Width >= 400 && form.ClientSize.Height >= 320, "layout while minimized collapsed window: " + form.ClientSize);
                    Assert(panel.Width >= 360 && btn.Width >= 110, "layout while minimized collapsed controls: panel=" + panel.Bounds + " btn=" + btn.Bounds);

                    toggle.Invoke(form, null);
                    Application.DoEvents();
                    Assert(form.Visible && form.WindowState == FormWindowState.Normal, "tray click must restore minimized window");
                    Assert(form.Handle == handleBefore, "restoring minimized window must not recreate handle");
                    Assert(form.ClientSize.Width >= 400 && form.ClientSize.Height >= 320, "restored minimized window size unusable: " + form.ClientSize);
                    Assert(panel.Width >= 360 && btn.Right <= form.ClientSize.Width && btn.Bottom <= form.ClientSize.Height,
                        "restored minimized controls outside window: panel=" + panel.Bounds + " btn=" + btn.Bounds + " client=" + form.ClientSize);

                    typeof(MainForm).GetMethod("OnFormClosing", flags, null, new[] { typeof(object), typeof(FormClosingEventArgs) }, null)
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