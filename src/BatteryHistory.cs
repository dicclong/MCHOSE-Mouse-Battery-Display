using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

// 1.2.0-beta.3：可选电量历史（默认关闭）。只记录有效电量变化和充电起止/充满事件，保留最近 7 天。
internal sealed class BatteryHistoryEntry
{
    public DateTime TimestampUtc;
    public string DeviceId = "";
    public string DeviceName = "";
    public int Battery;
    public string Kind = "change"; // change | charge_start | charge_end | full
}

internal sealed class BatteryHistoryStoredEntry
{
    public string TimestampUtc = "";
    public string DeviceId = "";
    public string DeviceName = "";
    public int Battery;
    public string Kind = "change";
}

internal sealed class BatteryHistoryFile
{
    public int schemaVersion = 1;
    public List<BatteryHistoryStoredEntry> entries = new List<BatteryHistoryStoredEntry>();
}

internal sealed class BatteryHistoryStore
{
    public const int RetentionDays = 7;
    public const int MaxEntries = 8000;
    private readonly object sync = new object();
    private readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
    private readonly string path;
    private readonly List<BatteryHistoryEntry> entries = new List<BatteryHistoryEntry>();

    public string LastError { get; private set; }
    public string LastBackupPath { get; private set; }
    public string HistoryPath { get { return path; } }
    public bool IsInMemory { get { return string.IsNullOrEmpty(path); } }

    private BatteryHistoryStore(string filePath)
    {
        path = filePath;
        serializer.MaxJsonLength = 4 * 1024 * 1024;
        serializer.RecursionLimit = 16;
    }

    public static BatteryHistoryStore InMemory()
    {
        return new BatteryHistoryStore(null);
    }

    public static string DefaultPath()
    {
        return Path.Combine(Path.GetDirectoryName(AppSettingsStore.DefaultPath()), "history.json");
    }

    public static BatteryHistoryStore Load(string filePath)
    {
        var store = new BatteryHistoryStore(filePath);
        store.LoadCore();
        return store;
    }

    private void LoadCore()
    {
        lock (sync)
        {
            if (IsInMemory) return;
            if (!File.Exists(path)) return;
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("历史文件为空");
                BatteryHistoryFile file = serializer.Deserialize<BatteryHistoryFile>(json);
                if (file == null) throw new InvalidDataException("历史文件没有有效对象");
                DateTime cutoff = DateTime.UtcNow.AddDays(-RetentionDays);
                var loaded = new List<BatteryHistoryEntry>();
                if (file.entries != null)
                {
                    foreach (BatteryHistoryStoredEntry s in file.entries)
                    {
                        if (s == null || string.IsNullOrWhiteSpace(s.DeviceId)) continue;
                        if (s.Battery < 0 || s.Battery > 100) continue;
                        if (!IsKnownKind(s.Kind)) continue;
                        DateTime parsed;
                        if (string.IsNullOrWhiteSpace(s.TimestampUtc) ||
                            !DateTime.TryParse(s.TimestampUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out parsed)) continue;
                        DateTime utc = ToUtc(parsed);
                        if (utc == DateTime.MinValue || utc < cutoff) continue;
                        loaded.Add(new BatteryHistoryEntry
                        {
                            TimestampUtc = utc,
                            DeviceId = s.DeviceId,
                            DeviceName = s.DeviceName ?? "",
                            Battery = s.Battery,
                            Kind = s.Kind
                        });
                    }
                }
                loaded.Sort(delegate(BatteryHistoryEntry a, BatteryHistoryEntry b) { return a.TimestampUtc.CompareTo(b.TimestampUtc); });
                if (loaded.Count > MaxEntries) loaded.RemoveRange(0, loaded.Count - MaxEntries);
                entries.Clear();
                entries.AddRange(loaded);
                LastError = null;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                AppLog.Error("history_load_failed", "fingerprint", "history-load",
                    "exceptionType", ex.GetType().FullName, "exceptionMessage", ex.Message, "path", path);
                try
                {
                    LastBackupPath = path + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
                    File.Copy(path, LastBackupPath, false);
                }
                catch (Exception backupError)
                {
                    LastError += "; 备份失败: " + backupError.Message;
                    AppLog.Error("history_backup_failed", "fingerprint", "history-backup",
                        "exceptionType", backupError.GetType().FullName, "exceptionMessage", backupError.Message, "path", path);
                    return; // 未保留异常文件时不覆盖原文件。
                }
                entries.Clear();
                SaveLocked("corrupt-recovery");
            }
        }
    }

    private static bool IsKnownKind(string kind)
    {
        return kind == "change" || kind == "charge_start" || kind == "charge_end" || kind == "full";
    }

    private static DateTime ToUtc(DateTime value)
    {
        if (value == DateTime.MinValue) return DateTime.MinValue;
        if (value.Kind == DateTimeKind.Utc) return value;
        if (value.Kind == DateTimeKind.Local) return value.ToUniversalTime();
        return DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }

    public List<BatteryHistoryEntry> Snapshot()
    {
        lock (sync)
        {
            var copy = new List<BatteryHistoryEntry>(entries.Count);
            foreach (BatteryHistoryEntry e in entries)
            {
                copy.Add(new BatteryHistoryEntry
                {
                    TimestampUtc = e.TimestampUtc,
                    DeviceId = e.DeviceId,
                    DeviceName = e.DeviceName,
                    Battery = e.Battery,
                    Kind = e.Kind
                });
            }
            return copy;
        }
    }

    public int Count { get { lock (sync) return entries.Count; } }

    // 追加一条记录并立即裁剪到最近 7 天、原子落盘。调用方按事件频率调用（仅电量变化/充电边界）。
    public bool Add(BatteryHistoryEntry entry, DateTime nowUtc)
    {
        if (entry == null || string.IsNullOrWhiteSpace(entry.DeviceId)) return false;
        if (entry.Battery < 0 || entry.Battery > 100) return false;
        if (!IsKnownKind(entry.Kind)) return false;
        lock (sync)
        {
            DateTime cutoff = nowUtc.AddDays(-RetentionDays);
            entries.RemoveAll(delegate(BatteryHistoryEntry e) { return e.TimestampUtc < cutoff; });
            entry.TimestampUtc = ToUtc(entry.TimestampUtc);
            entries.Add(entry);
            entries.Sort(delegate(BatteryHistoryEntry a, BatteryHistoryEntry b) { return a.TimestampUtc.CompareTo(b.TimestampUtc); });
            if (entries.Count > MaxEntries) entries.RemoveRange(0, entries.Count - MaxEntries);
            return SaveLocked("append");
        }
    }

    private bool SaveLocked(string reason)
    {
        if (IsInMemory) return true;
        string temp = null;
        try
        {
            string directory = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(directory)) throw new InvalidDataException("历史文件路径无效");
            Directory.CreateDirectory(directory);
            temp = Path.Combine(directory, "history." + Guid.NewGuid().ToString("N") + ".tmp");
            var file = new BatteryHistoryFile();
            file.entries = new List<BatteryHistoryStoredEntry>(entries.Count);
            foreach (BatteryHistoryEntry e in entries)
            {
                file.entries.Add(new BatteryHistoryStoredEntry
                {
                    TimestampUtc = e.TimestampUtc.ToString("o", CultureInfo.InvariantCulture),
                    DeviceId = e.DeviceId,
                    DeviceName = e.DeviceName,
                    Battery = e.Battery,
                    Kind = e.Kind
                });
            }
            byte[] bytes = new UTF8Encoding(false).GetBytes(serializer.Serialize(file));
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
            temp = null;
            LastError = null;
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppLog.Error("history_save_failed", "fingerprint", "history-save",
                "exceptionType", ex.GetType().FullName, "exceptionMessage", ex.Message, "path", path, "reason", reason);
            return false;
        }
        finally
        {
            if (temp != null) { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
        }
    }
}

// 事件记录器：重复上报不发新记录；首次见到设备记录一个基线；充电期间不逐步记录电量，只记充电起止与充满。
internal sealed class BatteryHistoryRecorder
{
    private sealed class DeviceMemory
    {
        public int Battery = -1;
        public bool Charging;
        public bool Full;
    }

    private readonly BatteryHistoryStore store;
    private readonly Dictionary<string, DeviceMemory> memory = new Dictionary<string, DeviceMemory>(StringComparer.OrdinalIgnoreCase);

    public BatteryHistoryRecorder(BatteryHistoryStore historyStore)
    {
        if (historyStore == null) throw new ArgumentNullException("historyStore");
        store = historyStore;
        // 从已保存记录恢复每台设备的最新状态，避免重启后重复记录基线。
        List<BatteryHistoryEntry> saved = store.Snapshot();
        saved.Sort(delegate(BatteryHistoryEntry a, BatteryHistoryEntry b) { return a.TimestampUtc.CompareTo(b.TimestampUtc); });
        foreach (BatteryHistoryEntry e in saved)
        {
            memory[e.DeviceId] = new DeviceMemory
            {
                Battery = e.Battery,
                Charging = e.Kind == "charge_start",
                Full = e.Kind == "full"
            };
        }
    }

    public static bool IsValidObservation(DeviceState d)
    {
        return d != null && !string.IsNullOrWhiteSpace(d.DeviceId) && d.IsBatteryVisible &&
            !d.MouseOffline && !d.ReadError && d.Battery >= 0 && d.Battery <= 100 &&
            (d.Kind == DeviceStatusKind.Discharging || d.Kind == DeviceStatusKind.Charging ||
             d.Kind == DeviceStatusKind.Full || d.Kind == DeviceStatusKind.NotCharging);
    }

    public bool Observe(DeviceState d, DateTime nowUtc)
    {
        if (!IsValidObservation(d)) return false;
        bool charging = d.Kind == DeviceStatusKind.Charging;
        bool full = d.Kind == DeviceStatusKind.Full;
        DeviceMemory prev;
        if (!memory.TryGetValue(d.DeviceId, out prev))
        {
            memory[d.DeviceId] = new DeviceMemory { Battery = d.Battery, Charging = charging, Full = full };
            return Record(d, "change", nowUtc);
        }
        string kind = null;
        if (full && !prev.Full) kind = "full";
        else if (charging && !prev.Charging) kind = "charge_start";
        else if (!charging && !full && (prev.Charging || prev.Full)) kind = "charge_end";
        else if (!charging && !full && d.Battery != prev.Battery) kind = "change";
        prev.Battery = d.Battery;
        prev.Charging = charging;
        prev.Full = full;
        if (kind == null) return false;
        return Record(d, kind, nowUtc);
    }

    private bool Record(DeviceState d, string kind, DateTime nowUtc)
    {
        var entry = new BatteryHistoryEntry
        {
            TimestampUtc = nowUtc,
            DeviceId = d.DeviceId,
            DeviceName = string.IsNullOrEmpty(d.DisplayLabel) ? d.BaseName : d.DisplayLabel,
            Battery = d.Battery,
            Kind = kind
        };
        return store.Add(entry, nowUtc);
    }
}

internal sealed class DailyHistorySummary
{
    public DateTime LocalDate;
    public int Min = -1;
    public int Max = -1;
    public int Average = -1;
    public int Last = -1;
    public int Samples;
}

internal sealed class BatteryHistoryStats
{
    public bool HasData;
    public List<BatteryHistoryEntry> Series = new List<BatteryHistoryEntry>();
    public List<DailyHistorySummary> Days = new List<DailyHistorySummary>();
    public DateTime? LastFullLocal;
    public TimeSpan RecordedUse = TimeSpan.Zero;
    public int TotalDischargeDrop;
    public double? AverageDailyDrainPercent;
    public bool EstimateAvailable;
    public double EstimateHours;
    public double EstimateMinHours;
    public double EstimateMaxHours;
    public int CurrentBattery = -1;
    public string InsufficientReason = "";

    // 估算边界：只统计相邻记录间隔不超过 90 分钟的放电使用段，排除休眠/离线空档与充电阶段；
    // 电量只在变化 1% 时记录，正常使用时相邻记录常间隔 30–90 分钟，更长空档按休眠/离线排除。
    // 样本需至少 1 小时有效使用且下降 ≥5% 才给出预计续航，区间为估算值 ±20%。
    public const int MaxUseGapSeconds = 5400;
    public const int MinSampleSeconds = 3600;
    public const int MinSampleDrop = 5;

    public static BatteryHistoryStats Compute(IEnumerable<BatteryHistoryEntry> source, string deviceId, int currentBattery, DateTime nowLocal)
    {
        var stats = new BatteryHistoryStats();
        stats.CurrentBattery = currentBattery;
        DateTime nowUtc = nowLocal.ToUniversalTime();
        DateTime cutoffUtc = nowUtc.AddDays(-BatteryHistoryStore.RetentionDays);
        var all = new List<BatteryHistoryEntry>();
        if (source != null)
        {
            foreach (BatteryHistoryEntry e in source)
            {
                if (e == null || !string.Equals(e.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)) continue;
                DateTime utc = e.TimestampUtc.Kind == DateTimeKind.Utc ? e.TimestampUtc : e.TimestampUtc.ToUniversalTime();
                if (utc < cutoffUtc) continue;
                all.Add(new BatteryHistoryEntry { TimestampUtc = utc, DeviceId = e.DeviceId, DeviceName = e.DeviceName, Battery = e.Battery, Kind = e.Kind });
            }
        }
        all.Sort(delegate(BatteryHistoryEntry a, BatteryHistoryEntry b) { return a.TimestampUtc.CompareTo(b.TimestampUtc); });
        stats.Series = all;
        stats.HasData = all.Count > 0;

        // 最近 7 个自然日汇总（本地日期）。
        DateTime firstDay = nowLocal.Date.AddDays(-(BatteryHistoryStore.RetentionDays - 1));
        var dayMap = new Dictionary<DateTime, DailyHistorySummary>();
        for (int i = 0; i < BatteryHistoryStore.RetentionDays; i++)
        {
            DateTime day = firstDay.AddDays(i);
            var summary = new DailyHistorySummary { LocalDate = day };
            stats.Days.Add(summary);
            dayMap[day] = summary;
        }
        foreach (BatteryHistoryEntry e in all)
        {
            DateTime localDate = e.TimestampUtc.ToLocalTime().Date;
            DailyHistorySummary summary;
            if (!dayMap.TryGetValue(localDate, out summary)) continue;
            if (summary.Min < 0 || e.Battery < summary.Min) summary.Min = e.Battery;
            if (e.Battery > summary.Max) summary.Max = e.Battery;
            if (e.Kind == "full") stats.LastFullLocal = e.TimestampUtc.ToLocalTime();
            summary.Samples++;
        }
        foreach (DailyHistorySummary summary in stats.Days)
        {
            if (summary.Samples == 0) continue;
            int total = 0;
            foreach (BatteryHistoryEntry e in all)
            {
                if (e.TimestampUtc.ToLocalTime().Date != summary.LocalDate) continue;
                total += e.Battery;
                summary.Last = e.Battery;
            }
            summary.Average = (int)Math.Round(total / (double)summary.Samples);
        }

        // 统计有效放电使用时长与掉电：跳过充电阶段与超过 10 分钟的无记录空档（休眠/离线）。
        bool charging = false;
        double useSeconds = 0;
        int totalDrop = 0;
        for (int i = 0; i < all.Count; i++)
        {
            BatteryHistoryEntry cur = all[i];
            if (i > 0)
            {
                BatteryHistoryEntry prev = all[i - 1];
                bool curBoundary = cur.Kind == "charge_start" || cur.Kind == "charge_end" || cur.Kind == "full";
                double gapSeconds = (cur.TimestampUtc - prev.TimestampUtc).TotalSeconds;
                if (!charging && !prevFull(prev) && !curBoundary && gapSeconds > 0 && gapSeconds <= MaxUseGapSeconds)
                {
                    int drop = prev.Battery - cur.Battery;
                    if (drop > 0)
                    {
                        useSeconds += gapSeconds;
                        totalDrop += drop;
                    }
                }
            }
            if (cur.Kind == "charge_start") charging = true;
            else if (cur.Kind == "charge_end" || cur.Kind == "full") charging = false;
        }
        stats.RecordedUse = TimeSpan.FromSeconds(useSeconds);
        stats.TotalDischargeDrop = totalDrop;
        if (useSeconds > 0)
            stats.AverageDailyDrainPercent = totalDrop / (useSeconds / 3600.0) * 24.0;
        if (currentBattery < 0)
        {
            stats.InsufficientReason = "当前无有效电量";
        }
        else if (useSeconds < MinSampleSeconds || totalDrop < MinSampleDrop)
        {
            stats.InsufficientReason = "有效放电记录不足（需至少 1 小时且下降 ≥5%）";
        }
        else
        {
            double ratePerHour = totalDrop / (useSeconds / 3600.0);
            stats.EstimateHours = currentBattery / ratePerHour;
            stats.EstimateMinHours = stats.EstimateHours * 0.8;
            stats.EstimateMaxHours = stats.EstimateHours * 1.2;
            stats.EstimateAvailable = true;
        }
        return stats;
    }

    private static bool prevFull(BatteryHistoryEntry e) { return e.Kind == "full"; }
}

internal static class BatteryHistoryFormatter
{
    public static string FormatDuration(TimeSpan span)
    {
        if (span.TotalMinutes < 1) return "不足 1 分钟";
        if (span.TotalHours < 1) return ((int)Math.Round(span.TotalMinutes)) + " 分钟";
        if (span.TotalDays >= 1) return string.Format(CultureInfo.InvariantCulture, "{0} 天 {1} 小时", (int)span.TotalDays, span.Hours);
        return string.Format(CultureInfo.InvariantCulture, "{0} 小时 {1} 分钟", (int)span.TotalHours, span.Minutes);
    }

    public static string FormatHours(double hours)
    {
        if (hours < 1) return Math.Max(1, (int)Math.Round(hours * 60)) + " 分钟";
        if (hours < 72) return string.Format(CultureInfo.InvariantCulture, "{0:0.0} 小时", hours);
        return string.Format(CultureInfo.InvariantCulture, "{0:0.0} 天", hours / 24.0);
    }

    public static string KindLabel(string kind)
    {
        switch (kind)
        {
            case "charge_start": return "开始充电";
            case "charge_end": return "结束充电";
            case "full": return "已充满";
            default: return "电量变化";
        }
    }

    public static string SummaryLines(BatteryHistoryStats s)
    {
        var sb = new StringBuilder();
        sb.Append("上次充满：");
        sb.Append(s.LastFullLocal.HasValue ? s.LastFullLocal.Value.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture) : "暂无记录");
        sb.AppendLine();
        sb.Append("实际可记录使用时长：").Append(s.RecordedUse > TimeSpan.Zero ? FormatDuration(s.RecordedUse) : "暂无有效放电记录");
        sb.AppendLine();
        sb.Append("日均耗电量：");
        if (s.AverageDailyDrainPercent.HasValue && s.TotalDischargeDrop > 0)
            sb.Append(string.Format(CultureInfo.InvariantCulture, "{0:0.0}% / 天", s.AverageDailyDrainPercent.Value));
        else
            sb.Append("数据不足");
        sb.AppendLine();
        sb.Append("预计续航：");
        if (s.EstimateAvailable)
        {
            sb.Append("约 ").Append(FormatHours(s.EstimateHours))
              .Append("（范围 ").Append(FormatHours(s.EstimateMinHours)).Append(" – ").Append(FormatHours(s.EstimateMaxHours)).Append("）");
        }
        else
        {
            sb.Append("暂无法估算（").Append(string.IsNullOrEmpty(s.InsufficientReason) ? "数据不足" : s.InsufficientReason).Append("）");
        }
        return sb.ToString();
    }
}