using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

// 1.2.0-beta.1：统一 JSON 配置。字段名与 settings.json 的 wire format 保持一致。
internal sealed class AppSettings
{
    public const int CurrentSchemaVersion = 1;

    public int schemaVersion = CurrentSchemaVersion;
    public bool startupHidden = true;
    public bool closeToTray = true;
    public bool smartRefresh = true;
    public bool realTimeListener = true;
    public NotificationSettings notifications = new NotificationSettings();
    public bool historyEnabled;
    public Dictionary<string, int> notificationState = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    public void Reset()
    {
        schemaVersion = CurrentSchemaVersion;
        startupHidden = true;
        closeToTray = true;
        smartRefresh = true;
        realTimeListener = true;
        notifications = new NotificationSettings();
        historyEnabled = false;
        notificationState = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    }
}

internal sealed class NotificationSettings
{
    public bool low20 = true;
    public bool low10 = true;
    public bool low5 = true;
    public bool fullyCharged = false;
}

internal sealed class LegacySettings
{
    public bool? CloseToTray;
    public bool? StartupHidden;
}

internal sealed class AppSettingsStore
{
    private readonly object sync = new object();
    private readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
    private readonly string path;
    private readonly AppSettings settings;

    public string LastError { get; private set; }
    public string LastBackupPath { get; private set; }
    public string SettingsPath { get { return path; } }
    public AppSettings Settings { get { return settings; } }
    public bool IsInMemory { get { return string.IsNullOrEmpty(path); } }

    private AppSettingsStore(string settingsPath, AppSettings initial)
    {
        path = settingsPath;
        settings = initial ?? new AppSettings();
        serializer.MaxJsonLength = 2 * 1024 * 1024;
        serializer.RecursionLimit = 16;
    }

    public static AppSettingsStore InMemory()
    {
        return new AppSettingsStore(null, new AppSettings());
    }

    public static string DefaultPath()
    {
        string overrideDir = null;
        try { overrideDir = Environment.GetEnvironmentVariable("BATTERYSTRINGS_CONFIG_DIR"); }
        catch { }
        if (!string.IsNullOrWhiteSpace(overrideDir)) return Path.Combine(overrideDir, "settings.json");
        string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(Path.Combine(root, "BatteryStrings"), "settings.json");
    }

    public static AppSettingsStore LoadDefault()
    {
        return Load(DefaultPath(), ReadLegacySettings);
    }

    // legacyReader 可注入，避免测试触碰真实注册表；生产迁移只读取，不删除旧值，保留 1.1.3 回退能力。
    public static AppSettingsStore Load(string settingsPath, Func<LegacySettings> legacyReader)
    {
        var store = new AppSettingsStore(settingsPath, new AppSettings());
        store.LoadCore(legacyReader);
        return store;
    }

    private void LoadCore(Func<LegacySettings> legacyReader)
    {
        lock (sync)
        {
            if (IsInMemory) return;
            if (!File.Exists(path))
            {
                try
                {
                    LegacySettings legacy = legacyReader == null ? null : legacyReader();
                    if (legacy != null)
                    {
                        if (legacy.CloseToTray.HasValue) settings.closeToTray = legacy.CloseToTray.Value;
                        if (legacy.StartupHidden.HasValue) settings.startupHidden = legacy.StartupHidden.Value;
                    }
                }
                catch (Exception ex) { LastError = ex.Message; }
                SaveLocked("migration");
                return;
            }

            bool migrated = false;
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("配置文件为空");
                AppSettings loaded = serializer.Deserialize<AppSettings>(json);
                if (loaded == null) throw new InvalidDataException("配置文件没有有效对象");
                if (loaded.schemaVersion > AppSettings.CurrentSchemaVersion)
                    throw new InvalidDataException("配置版本高于当前程序支持版本");
                migrated = loaded.schemaVersion < AppSettings.CurrentSchemaVersion;
                CopySettings(loaded, settings);
                NormalizeSettings(settings);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                AppLog.Error("settings_load_failed", "fingerprint", "settings-load",
                    "exceptionType", ex.GetType().FullName, "exceptionMessage", ex.Message,
                    "path", path);
                try
                {
                    LastBackupPath = path + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
                    File.Copy(path, LastBackupPath, false);
                }
                catch (Exception backupError)
                {
                    LastError += "; 备份失败: " + backupError.Message;
                    AppLog.Error("settings_backup_failed", "fingerprint", "settings-backup",
                        "exceptionType", backupError.GetType().FullName,
                        "exceptionMessage", backupError.Message, "path", path);
                    return; // 未能保留异常文件时，不覆盖原文件。
                }
                settings.Reset();
                SaveLocked("corrupt-recovery");
                return;
            }
            if (migrated) SaveLocked("schema-migration");
        }
    }

    private static void CopySettings(AppSettings source, AppSettings target)
    {
        target.schemaVersion = source.schemaVersion;
        target.startupHidden = source.startupHidden;
        target.closeToTray = source.closeToTray;
        target.smartRefresh = source.smartRefresh;
        target.realTimeListener = source.realTimeListener;
        target.notifications = source.notifications ?? new NotificationSettings();
        target.historyEnabled = source.historyEnabled;
        target.notificationState = source.notificationState ?? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    }

    private static void NormalizeSettings(AppSettings value)
    {
        value.schemaVersion = AppSettings.CurrentSchemaVersion;
        if (value.notifications == null) value.notifications = new NotificationSettings();
        var normalized = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (value.notificationState != null)
        {
            foreach (var pair in value.notificationState)
            {
                if (string.IsNullOrWhiteSpace(pair.Key)) continue;
                normalized[pair.Key] = pair.Value & 15;
            }
        }
        value.notificationState = normalized;
    }

    public bool Save()
    {
        lock (sync) { return SaveLocked("save"); }
    }

    public bool ResetDefaults()
    {
        lock (sync)
        {
            settings.Reset();
            return SaveLocked("reset-defaults");
        }
    }

    private bool SaveLocked(string reason)
    {
        if (IsInMemory) return true;
        string temp = null;
        try
        {
            NormalizeSettings(settings);
            string directory = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(directory)) throw new InvalidDataException("配置路径无效");
            Directory.CreateDirectory(directory);
            temp = Path.Combine(directory, "settings." + Guid.NewGuid().ToString("N") + ".tmp");
            byte[] bytes = new UTF8Encoding(false).GetBytes(serializer.Serialize(settings));
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
            temp = null;
            LastError = null;
            AppLog.Write("settings_saved", "reason", reason, "path", path);
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppLog.Error("settings_save_failed", "fingerprint", "settings-save",
                "exceptionType", ex.GetType().FullName, "exceptionMessage", ex.Message,
                "path", path, "reason", reason);
            return false;
        }
        finally
        {
            if (temp != null) { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
        }
    }

    private static LegacySettings ReadLegacySettings()
    {
        var legacy = new LegacySettings();
        using (var key = Registry.CurrentUser.OpenSubKey(@"Software\BatteryStrings"))
        {
            if (key != null)
            {
                object value = key.GetValue("ResidentTray", null);
                if (value != null) legacy.CloseToTray = Convert.ToInt32(value) != 0;
            }
        }
        using (var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
        {
            string command = run == null ? null : run.GetValue("BatteryStrings", null) as string;
            if (!string.IsNullOrEmpty(command))
                legacy.StartupHidden = command.IndexOf("--tray", StringComparison.OrdinalIgnoreCase) >= 0;
        }
        return legacy;
    }
}
