using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace BatteryStrings.Tests
{
    internal static class Beta01Tests
    {
        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception("ASSERT: " + message);
        }

        private static string NewTempDir(string tag)
        {
            string dir = Path.Combine(Path.GetTempPath(), "BatteryStrings-beta01-" + tag + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void DeleteTreeBestEffort(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }

        private static DeviceState Device(string id, int battery)
        {
            return new DeviceState
            {
                DeviceId = id,
                Product = "Mouse " + id,
                DisplayLabel = "Mouse " + id,
                Protocol = "MC",
                ConnectMode = 1,
                Battery = battery,
                LastValidBattery = battery
            };
        }

        private static DeviceState Charging(DeviceState device, int battery)
        {
            device.Battery = battery;
            device.Charging = true;
            device.Full = false;
            device.ChargeStatus = 1;
            device.MouseOffline = false;
            device.ReadError = false;
            return device;
        }

        private static DeviceState Discharging(DeviceState device, int battery)
        {
            device.Battery = battery;
            device.Charging = false;
            device.Full = false;
            device.ChargeStatus = 0;
            device.MouseOffline = false;
            device.ReadError = false;
            return device;
        }

        private static DeviceState Full(string id)
        {
            var device = Device(id, 100);
            device.Full = true;
            device.Charging = false;
            device.ChargeStatus = 2;
            return device;
        }

        private static BatteryNotification Single(BatteryNotificationBatch batch)
        {
            Assert(batch.Notifications.Count == 1, "expected one notification, got " + batch.Notifications.Count);
            return batch.Notifications[0];
        }

        public static void RunAll(Action<string, Action> run)
        {
            run("beta1 settings round-trip uses required JSON, atomic replace and reset defaults", delegate
            {
                string dir = NewTempDir("settings-roundtrip");
                AppLog.Configure(Path.Combine(dir, "logs"));
                try
                {
                    string path = Path.Combine(dir, "settings.json");
                    var store = AppSettingsStore.Load(path, delegate { return new LegacySettings(); });
                    store.Settings.startupHidden = false;
                    store.Settings.closeToTray = false;
                    store.Settings.smartRefresh = false;
                    store.Settings.realTimeListener = false;
                    store.Settings.notifications.low20 = false;
                    store.Settings.notifications.low10 = false;
                    store.Settings.notifications.low5 = false;
                    store.Settings.notifications.fullyCharged = true;
                    store.Settings.historyEnabled = true;
                    store.Settings.notificationState["container:A"] = 7;
                    Assert(store.Save(), "save settings");
                    Assert(File.Exists(path), "settings file missing");
                    Assert(Directory.GetFiles(dir, "*.tmp").Length == 0, "atomic temp file leaked");
                    string json = File.ReadAllText(path, Encoding.UTF8);
                    var raw = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json);
                    Assert(raw.ContainsKey("startupHidden") && raw.ContainsKey("closeToTray") &&
                        raw.ContainsKey("smartRefresh") && raw.ContainsKey("realTimeListener") &&
                        raw.ContainsKey("notifications") && raw.ContainsKey("historyEnabled"), "required JSON keys missing");
                    var loaded = AppSettingsStore.Load(path, delegate { throw new Exception("legacy reader must not run"); });
                    Assert(!loaded.Settings.startupHidden && !loaded.Settings.closeToTray && !loaded.Settings.smartRefresh &&
                        !loaded.Settings.realTimeListener && loaded.Settings.historyEnabled, "root settings did not round-trip");
                    Assert(!loaded.Settings.notifications.low20 && !loaded.Settings.notifications.low10 &&
                        !loaded.Settings.notifications.low5 && loaded.Settings.notifications.fullyCharged, "notification settings did not round-trip");
                    Assert(loaded.Settings.notificationState["container:a"] == 7, "device state must be case-insensitive");
                    Assert(loaded.ResetDefaults(), "reset defaults save");
                    Assert(loaded.Settings.startupHidden && loaded.Settings.closeToTray && loaded.Settings.smartRefresh &&
                        loaded.Settings.realTimeListener && loaded.Settings.customRefreshSeconds == 0 &&
                        loaded.Settings.notifications.low20 && loaded.Settings.notifications.low10 &&
                        loaded.Settings.notifications.low5 && !loaded.Settings.notifications.fullyCharged &&
                        !loaded.Settings.historyEnabled && loaded.Settings.notificationState["container:a"] == 7,
                        "defaults not restored (notification markers must be preserved to prevent repeat alerts)");
                    Assert(AppSettingsStore.InMemory().Save(), "in-memory settings save should be a no-op success");
                }
                finally { AppLog.Configure(null); DeleteTreeBestEffort(dir); }
            });

            run("beta1 first run migrates legacy resident and startup-hidden choices without deleting source", delegate
            {
                string dir = NewTempDir("settings-migration");
                AppLog.Configure(Path.Combine(dir, "logs"));
                try
                {
                    string path = Path.Combine(dir, "settings.json");
                    int reads = 0;
                    var store = AppSettingsStore.Load(path, delegate
                    {
                        reads++;
                        return new LegacySettings { CloseToTray = false, StartupHidden = false };
                    });
                    Assert(reads == 1 && !store.Settings.closeToTray && !store.Settings.startupHidden, "legacy values not migrated");
                    Assert(File.Exists(path), "migration did not create JSON");
                    var second = AppSettingsStore.Load(path, delegate { throw new Exception("existing JSON must win over legacy"); });
                    Assert(!second.Settings.closeToTray && !second.Settings.startupHidden, "existing JSON did not remain authoritative");
                }
                finally { AppLog.Configure(null); DeleteTreeBestEffort(dir); }
            });

            run("beta1 schema-zero settings migrate while missing options keep defaults", delegate
            {
                string dir = NewTempDir("settings-schema");
                AppLog.Configure(Path.Combine(dir, "logs"));
                try
                {
                    string path = Path.Combine(dir, "settings.json");
                    File.WriteAllText(path, "{\"schemaVersion\":0,\"closeToTray\":false}", new UTF8Encoding(false));
                    var store = AppSettingsStore.Load(path, null);
                    Assert(store.Settings.schemaVersion == AppSettings.CurrentSchemaVersion && !store.Settings.closeToTray,
                        "schema migration or migrated value failed");
                    Assert(store.Settings.notifications.low20 && store.Settings.notifications.low10 && store.Settings.notifications.low5,
                        "missing notification options must default on");
                    Assert(File.ReadAllText(path, Encoding.UTF8).Contains("\"schemaVersion\":1"), "migrated JSON not saved");
                }
                finally { AppLog.Configure(null); DeleteTreeBestEffort(dir); }
            });

            run("beta1 corrupt settings are preserved and replaced by valid defaults", delegate
            {
                string dir = NewTempDir("settings-corrupt");
                AppLog.Configure(Path.Combine(dir, "logs"));
                try
                {
                    string path = Path.Combine(dir, "settings.json");
                    const string bad = "{ definitely-not-json";
                    File.WriteAllText(path, bad, Encoding.UTF8);
                    var store = AppSettingsStore.Load(path, null);
                    Assert(store.Settings.closeToTray && store.Settings.notifications.low20, "corrupt recovery did not use defaults");
                    Assert(!string.IsNullOrEmpty(store.LastBackupPath) && File.Exists(store.LastBackupPath), "corrupt backup missing");
                    Assert(File.ReadAllText(store.LastBackupPath, Encoding.UTF8) == bad, "corrupt backup content changed");
                    var raw = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path, Encoding.UTF8));
                    Assert(raw != null, "recovery did not write valid JSON");
                    Assert(Directory.GetFiles(dir, "*.tmp").Length == 0, "recovery left temp files");
                }
                finally { AppLog.Configure(null); DeleteTreeBestEffort(dir); }
            });

            run("beta1 notification 21-19-21-19 emits once until 25 percent charge hysteresis", delegate
            {
                var settings = new AppSettings();
                var manager = new BatteryNotificationManager(settings);
                var device = Device("A", 21);
                Assert(manager.EvaluateDevice(device).Notifications.Count == 0, "21% must not notify");
                Discharging(device, 19);
                Assert(Single(manager.EvaluateDevice(device)).Level == BatteryNotificationLevel.Low20, "19% must notify low20");
                Discharging(device, 21);
                Assert(manager.EvaluateDevice(device).Notifications.Count == 0, "21% must not rearm");
                Discharging(device, 19);
                Assert(manager.EvaluateDevice(device).Notifications.Count == 0, "same discharge repeated low20");
                Charging(device, 24);
                manager.EvaluateDevice(device);
                Discharging(device, 19);
                Assert(manager.EvaluateDevice(device).Notifications.Count == 0, "24% must not rearm low20");
                Charging(device, 25);
                manager.EvaluateDevice(device);
                Discharging(device, 20);
                Assert(Single(manager.EvaluateDevice(device)).Level == BatteryNotificationLevel.Low20, "25% must rearm low20");
            });

            run("beta1 multi-threshold jump sends only highest severity and later drops can escalate", delegate
            {
                var manager = new BatteryNotificationManager(new AppSettings());
                var jump = Device("jump", 22);
                manager.EvaluateDevice(jump);
                Discharging(jump, 4);
                Assert(Single(manager.EvaluateDevice(jump)).Level == BatteryNotificationLevel.Low5, "22 to 4 must only send low5");
                Assert(manager.EvaluateDevice(jump).Notifications.Count == 0, "urgent notification repeated");
                var progressive = Device("progressive", 19);
                Assert(Single(manager.EvaluateDevice(progressive)).Level == BatteryNotificationLevel.Low20, "first progressive level");
                Discharging(progressive, 9);
                Assert(Single(manager.EvaluateDevice(progressive)).Level == BatteryNotificationLevel.Low10, "second progressive level");
                Discharging(progressive, 5);
                Assert(Single(manager.EvaluateDevice(progressive)).Level == BatteryNotificationLevel.Low5, "third progressive level");
            });

            run("beta1 notification markers and rearm survive settings reload", delegate
            {
                string dir = NewTempDir("notification-restart");
                AppLog.Configure(Path.Combine(dir, "logs"));
                try
                {
                    string path = Path.Combine(dir, "settings.json");
                    var store = AppSettingsStore.Load(path, null);
                    var manager = new BatteryNotificationManager(store.Settings);
                    var device = Device("Container:A", 19);
                    manager.EvaluateDevice(device);
                    Assert(store.Save(), "notification state save");
                    var restarted = AppSettingsStore.Load(path, null);
                    var manager2 = new BatteryNotificationManager(restarted.Settings);
                    Discharging(device, 19);
                    Assert(manager2.EvaluateDevice(device).Notifications.Count == 0, "restart repeated low20");
                    Charging(device, 25);
                    Assert(manager2.EvaluateDevice(device).StateChanged, "rearm was not marked dirty");
                    Assert(restarted.Save(), "rearm save");
                    var restarted2 = AppSettingsStore.Load(path, null);
                    var manager3 = new BatteryNotificationManager(restarted2.Settings);
                    Discharging(device, 20);
                    Assert(Single(manager3.EvaluateDevice(device)).Level == BatteryNotificationLevel.Low20, "rearm did not survive restart");
                }
                finally { AppLog.Configure(null); DeleteTreeBestEffort(dir); }
            });

            run("beta1 notifications are independent per physical device", delegate
            {
                var manager = new BatteryNotificationManager(new AppSettings());
                var a = Device("A", 19);
                var b = Device("B", 9);
                var batch = manager.Evaluate(new[] { a, b });
                Assert(batch.Notifications.Count == 2, "two devices should each notify");
                Assert(batch.Notifications[0].DeviceId == "A" && batch.Notifications[0].Level == BatteryNotificationLevel.Low20 &&
                    batch.Notifications[1].DeviceId == "B" && batch.Notifications[1].Level == BatteryNotificationLevel.Low10,
                    "per-device levels crossed");
                Assert(manager.Evaluate(new[] { a, b }).Notifications.Count == 0, "device reminders repeated");
                Charging(a, 25);
                manager.EvaluateDevice(a);
                Discharging(a, 20);
                Discharging(b, 9);
                var after = manager.Evaluate(new[] { a, b });
                Assert(after.Notifications.Count == 1 && after.Notifications[0].DeviceId == "A", "A rearm must not reset B");
            });

            run("beta1 offline read-error unknown invalid and charging states suppress low notifications", delegate
            {
                var manager = new BatteryNotificationManager(new AppSettings());
                var device = Device("invalid", 4);
                device.MouseOffline = true;
                Assert(manager.EvaluateDevice(device).Notifications.Count == 0, "offline notified");
                device.MouseOffline = false; device.ReadError = true; device.Battery = -1;
                Assert(manager.EvaluateDevice(device).Notifications.Count == 0, "read error notified");
                device.ReadError = false; device.Battery = -1;
                Assert(manager.EvaluateDevice(device).Notifications.Count == 0, "unknown notified");
                device.Battery = 101;
                Assert(manager.EvaluateDevice(device).Notifications.Count == 0, "invalid percentage notified");
                Charging(device, 4);
                Assert(manager.EvaluateDevice(device).Notifications.Count == 0, "charging notified");
                Discharging(device, 4);
                Assert(Single(manager.EvaluateDevice(device)).Level == BatteryNotificationLevel.Low5, "valid discharge should notify after invalid states");
            });

            run("beta1 switches choose highest enabled level and full reminder requires confirmed full", delegate
            {
                var settings = new AppSettings();
                settings.notifications.low5 = false;
                var manager = new BatteryNotificationManager(settings);
                var device = Device("switches", 4);
                Assert(Single(manager.EvaluateDevice(device)).Level == BatteryNotificationLevel.Low10,
                    "disabled low5 should fall back to newly crossed low10");
                settings.notifications.low20 = settings.notifications.low10 = settings.notifications.low5 = false;
                var silent = Device("silent", 4);
                var silentBatch = manager.EvaluateDevice(silent);
                Assert(silentBatch.Notifications.Count == 0 && silentBatch.StateChanged, "disabled levels must stay silent but persist crossings");
                settings.notifications.fullyCharged = true;
                var unconfirmed = Device("not-full", 100);
                Assert(manager.EvaluateDevice(unconfirmed).Notifications.Count == 0, "100% alone is not confirmed full");
                var full = Full("full");
                Assert(Single(manager.EvaluateDevice(full)).Level == BatteryNotificationLevel.FullyCharged, "confirmed full should notify");
                Assert(manager.EvaluateDevice(full).Notifications.Count == 0, "full reminder repeated");
                Discharging(full, 99);
                manager.EvaluateDevice(full);
                var full2 = Full("full");
                Assert(Single(manager.EvaluateDevice(full2)).Level == BatteryNotificationLevel.FullyCharged, "new charge cycle should rearm full");
            });

            run("beta1 MainForm scan path persists notification state and tray choice", delegate
            {
                string dir = NewTempDir("ui-integration");
                AppLog.Configure(Path.Combine(dir, "logs"));
                MainForm form = null;
                try
                {
                    string path = Path.Combine(dir, "settings.json");
                    var store = AppSettingsStore.Load(path, null);
                    store.Settings.realTimeListener = false;
                    store.Settings.smartRefresh = false;
                    store.Settings.closeToTray = false;
                    store.Settings.notifications.low20 = false;
                    store.Settings.notifications.low10 = false;
                    store.Settings.notifications.low5 = false;
                    Assert(store.Save(), "prepare UI settings");
                    form = new MainForm(true, store);
                    var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                    var coordinator = (ScanCoordinator)typeof(MainForm).GetField("scanCoordinator", flags).GetValue(form);
                    coordinator.Pause();
                    var completion = new ScanCompletion
                    {
                        ScanId = 1,
                        Succeeded = true,
                        FullScan = true,
                        ScanStartedUtc = DateTime.UtcNow.AddSeconds(-1)
                    };
                    completion.Results.Add(new BatteryResult
                    {
                        Ok = true,
                        DeviceId = "ui-device",
                        Product = "UI Mouse",
                        Protocol = "MC",
                        Battery = 19,
                        ConnectMode = 1,
                        Vid = 0x3837,
                        Pid = 0x1018,
                        Path = Path.Combine(dir, "missing-ui-device"),
                        InputLen = 64,
                        OutputLen = 64,
                        FeatureLen = 64,
                        UsagePage = 0xFF01
                    });
                    typeof(MainForm).GetMethod("ApplyScanCompletion", flags).Invoke(form, new object[] { completion });
                    Assert(store.Settings.notificationState["ui-device"] == 1, "MainForm scan did not evaluate the crossed low20 level");
                    var reloaded = AppSettingsStore.Load(path, null);
                    Assert(reloaded.Settings.notificationState["ui-device"] == 1, "MainForm notification state was not saved");
                    typeof(MainForm).GetMethod("ToggleResident", flags).Invoke(form, null);
                    Assert(store.Settings.closeToTray && AppSettingsStore.Load(path, null).Settings.closeToTray,
                        "tray choice did not round-trip through JSON");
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
