using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

[assembly: AssemblyTitle("鼠标电量监测工具")]
[assembly: AssemblyDescription("鼠标电量监测工具")]
[assembly: AssemblyProduct("BatteryStrings")]
[assembly: AssemblyVersion("1.1.3.0")]
[assembly: AssemblyFileVersion("1.1.3.0")]
[assembly: AssemblyInformationalVersion("1.1.3")]

internal static class BuildInfo
{
    // 阶段 01 稳定性已交付 1.0.2；阶段 02 在相同稳定性基线上增加数据与性能修复，顺延为 1.1.3。
    public const string Number = "1.1.3";
    public const string ReleaseDate = "2026-12-21";
}

internal sealed class ResourceCounts
{
    public int Gdi;
    public int User;
    public int Handles;
    public int Threads;
    public long PrivateMemoryBytes;
    public long WorkingSetBytes;
    public long ManagedHeapBytes;

    public static ResourceCounts Capture()
    {
        var r = new ResourceCounts();
        IntPtr process = DiagNative.GetCurrentProcess();
        try { r.Gdi = unchecked((int)DiagNative.GetGuiResources(process, 0)); } catch { r.Gdi = -1; }
        try { r.User = unchecked((int)DiagNative.GetGuiResources(process, 1)); } catch { r.User = -1; }
        try
        {
            uint count;
            if (DiagNative.GetProcessHandleCount(process, out count)) r.Handles = unchecked((int)count);
            else r.Handles = -1;
        }
        catch { r.Handles = -1; }
        try { r.ManagedHeapBytes = GC.GetTotalMemory(false); } catch { r.ManagedHeapBytes = -1; }
        try
        {
            using (Process p = Process.GetCurrentProcess())
            {
                p.Refresh();
                r.Threads = p.Threads.Count;
                r.PrivateMemoryBytes = p.PrivateMemorySize64;
                r.WorkingSetBytes = p.WorkingSet64;
            }
        }
        catch
        {
            r.Threads = -1;
            r.PrivateMemoryBytes = -1;
            r.WorkingSetBytes = -1;
        }
        return r;
    }
}

// PDF 05 页：app.log / error.log / crash.log 分文件，单文件 1 MB、保留 5 份轮转、
// 清理 14 天前记录；优先 %LocalAppData%\BatteryStrings\Logs，失败回退 %TEMP%。
// 任何路径、格式化、锁或文件异常都在这里终止，不向业务路径抛回。
internal static class AppLog
{
    public const string AppFile = "app.log";
    public const string ErrorFile = "error.log";
    public const string CrashFile = "crash.log";

    internal static int MaxFileBytes = 1024 * 1024;
    internal static int MaxRotations = 5;
    internal static int MaxAgeDays = 14;

    private static readonly object Sync = new object();
    private static readonly object ErrorSync = new object();
    private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
    private static readonly Dictionary<string, int> errorCounts = new Dictionary<string, int>();
    private static readonly HashSet<string> cleanedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private static readonly Stopwatch Uptime = Stopwatch.StartNew();
    private static string primaryOverride;
    private static string fallbackOverride;
    private static long failedWrites;
    private static long primaryFailures;

    public static long FailedWrites { get { return Interlocked.Read(ref failedWrites); } }
    public static long PrimaryFailures { get { return Interlocked.Read(ref primaryFailures); } }
    public static long UptimeMs { get { return Uptime.ElapsedMilliseconds; } }

    public static string DirectoryPath { get { return ResolvePrimary(); } }
    public static string FallbackDirectory { get { return ResolveFallback(); } }

    public static string CurrentLogPath(string fileName)
    {
        return Path.Combine(DirectoryPath, fileName);
    }

    public static void Configure(string primary)
    {
        Configure(primary, null);
    }

    public static void Configure(string primary, string fallback)
    {
        lock (Sync)
        {
            primaryOverride = string.IsNullOrEmpty(primary) ? null : primary;
            fallbackOverride = string.IsNullOrEmpty(fallback) ? null : fallback;
            cleanedDirs.Clear();
        }
    }

    private static string ResolvePrimary()
    {
        lock (Sync)
        {
            if (!string.IsNullOrEmpty(primaryOverride)) return primaryOverride;
            try
            {
                string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(root)) return Path.Combine(Path.Combine(root, "BatteryStrings"), "Logs");
            }
            catch { }
            return ResolveFallback();
        }
    }

    private static string ResolveFallback()
    {
        string fb;
        lock (Sync) fb = fallbackOverride;
        if (!string.IsNullOrEmpty(fb)) return fb;
        try { return Path.Combine(Path.Combine(Path.GetTempPath(), "BatteryStrings"), "Logs"); }
        catch { return null; }
    }

    public static bool Write(string eventName, params object[] keyValues)
    {
        return WriteCore(AppFile, eventName, keyValues);
    }

    public static bool Crash(string eventName, params object[] keyValues)
    {
        return WriteCore(CrashFile, eventName, keyValues);
    }

    // 相同异常只记录首次及 10 的幂次，退出时补一条汇总，避免异常风暴拖慢 UI。
    public static bool Error(string eventName, params object[] keyValues)
    {
        try
        {
            string fingerprint = eventName;
            if (keyValues != null)
            {
                for (int i = 0; i + 1 < keyValues.Length; i += 2)
                    if (Convert.ToString(keyValues[i], CultureInfo.InvariantCulture) == "fingerprint")
                        fingerprint = Convert.ToString(keyValues[i + 1], CultureInfo.InvariantCulture);
            }
            int occurrence;
            lock (ErrorSync)
            {
                errorCounts.TryGetValue(fingerprint, out occurrence);
                occurrence++;
                errorCounts[fingerprint] = occurrence;
            }
            if (!IsPowerOfTen(occurrence)) return true;
            var fields = new List<object>(keyValues ?? new object[0]);
            fields.Add("fingerprint");
            fields.Add(fingerprint);
            fields.Add("occurrences");
            fields.Add(occurrence);
            return WriteCore(ErrorFile, eventName, fields.ToArray());
        }
        catch
        {
            Interlocked.Increment(ref primaryFailures);
            return false;
        }
    }

    private static bool IsPowerOfTen(int value)
    {
        if (value <= 0) return false;
        while (value % 10 == 0) value /= 10;
        return value == 1;
    }

    public static void FlushErrorSummary()
    {
        try
        {
            var snapshot = new List<KeyValuePair<string, int>>();
            lock (ErrorSync)
            {
                foreach (var kv in errorCounts) snapshot.Add(kv);
                errorCounts.Clear();
            }
            foreach (var kv in snapshot)
            {
                WriteCore(ErrorFile, "error_summary", new object[] { "fingerprint", kv.Key, "occurrences", kv.Value });
            }
        }
        catch { }
    }

    private static bool WriteCore(string fileName, string eventName, object[] keyValues)
    {
        try
        {
            if (string.IsNullOrEmpty(eventName) || keyValues == null || (keyValues.Length & 1) != 0)
                return false;
            string line = BuildLine(eventName, keyValues);
            string primary = ResolvePrimary();
            string fallback = ResolveFallback();
            bool wrote = false;
            lock (Sync)
            {
                if (!string.IsNullOrEmpty(primary))
                {
                    if (TryWrite(primary, fileName, line)) wrote = true;
                    else Interlocked.Increment(ref primaryFailures);
                }
                if (!wrote && !string.IsNullOrEmpty(fallback) &&
                    !string.Equals(primary, fallback, StringComparison.OrdinalIgnoreCase))
                {
                    if (TryWrite(fallback, fileName, line)) wrote = true;
                }
            }
            if (!wrote) Interlocked.Increment(ref failedWrites);
            return wrote;
        }
        catch
        {
            Interlocked.Increment(ref failedWrites);
            return false;
        }
    }

    private static bool TryWrite(string directory, string fileName, string line)
    {
        try
        {
            Directory.CreateDirectory(directory);
            CleanupOldLogsOncePerDay(directory);
            byte[] bytes = Utf8NoBom.GetBytes(line + Environment.NewLine);
            string path = Path.Combine(directory, fileName);
            var info = new FileInfo(path);
            if (info.Exists && info.Length > 0 && info.Length + bytes.Length > MaxFileBytes)
                Rotate(directory, fileName);
            using (var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                fs.Write(bytes, 0, bytes.Length);
            return true;
        }
        catch { return false; }
    }

    private static void Rotate(string directory, string fileName)
    {
        string oldest = Path.Combine(directory, fileName + "." + MaxRotations);
        if (File.Exists(oldest)) File.Delete(oldest);
        for (int i = MaxRotations - 1; i >= 1; i--)
        {
            string from = Path.Combine(directory, fileName + "." + i);
            string to = Path.Combine(directory, fileName + "." + (i + 1));
            if (File.Exists(from)) File.Move(from, to);
        }
        string current = Path.Combine(directory, fileName);
        if (File.Exists(current)) File.Move(current, current + ".1");
    }

    private static void CleanupOldLogsOncePerDay(string directory)
    {
        try
        {
            string key = directory + "|" + DateTime.Today.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            if (cleanedDirs.Contains(key)) return;
            cleanedDirs.Add(key);
            DateTime cutoff = DateTime.Now.AddDays(-MaxAgeDays);
            foreach (string pattern in new[] { "app.log*", "error.log*", "crash.log*" })
            {
                foreach (string file in Directory.GetFiles(directory, pattern))
                {
                    try { if (File.GetLastWriteTime(file) < cutoff) File.Delete(file); }
                    catch { }
                }
            }
        }
        catch { }
    }

    private static string BuildLine(string eventName, object[] keyValues)
    {
        var sb = new StringBuilder(384);
        sb.Append('{');
        AppendProperty(sb, "ts", DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture), true);
        AppendProperty(sb, "build", BuildInfo.Number, false);
        AppendProperty(sb, "uptimeMs", UptimeMs, false);
        AppendProperty(sb, "pid", DiagNative.GetCurrentProcessId(), false);
        AppendProperty(sb, "event", eventName, false);
        for (int i = 0; i + 1 < keyValues.Length; i += 2)
            AppendProperty(sb, Convert.ToString(keyValues[i], CultureInfo.InvariantCulture), keyValues[i + 1], false);
        sb.Append('}');
        return sb.ToString();
    }

    private static void AppendProperty(StringBuilder sb, string key, object value, bool first)
    {
        if (!first) sb.Append(',');
        AppendString(sb, key);
        sb.Append(':');
        AppendValue(sb, value);
    }

    private static void AppendValue(StringBuilder sb, object value)
    {
        if (value == null) { sb.Append("null"); return; }
        string s = value as string;
        if (s != null) { AppendString(sb, s); return; }
        if (value is bool) { sb.Append((bool)value ? "true" : "false"); return; }
        if (value is char) { AppendString(sb, value.ToString()); return; }
        if (value is byte || value is sbyte || value is short || value is ushort || value is int || value is uint ||
            value is long || value is ulong || value is float || value is double || value is decimal)
        {
            sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
            return;
        }
        var rc = value as ResourceCounts;
        if (rc != null)
        {
            sb.Append('{');
            AppendProperty(sb, "gdi", rc.Gdi, true);
            AppendProperty(sb, "user", rc.User, false);
            AppendProperty(sb, "handles", rc.Handles, false);
            AppendProperty(sb, "threads", rc.Threads, false);
            AppendProperty(sb, "privateMemoryBytes", rc.PrivateMemoryBytes, false);
            AppendProperty(sb, "workingSetBytes", rc.WorkingSetBytes, false);
            AppendProperty(sb, "managedHeapBytes", rc.ManagedHeapBytes, false);
            sb.Append('}');
            return;
        }
        var dict = value as IDictionary;
        if (dict != null)
        {
            sb.Append('{');
            bool first = true;
            foreach (DictionaryEntry e in dict)
            {
                AppendProperty(sb, Convert.ToString(e.Key, CultureInfo.InvariantCulture), e.Value, first);
                first = false;
            }
            sb.Append('}');
            return;
        }
        var seq = value as IEnumerable;
        if (seq != null)
        {
            sb.Append('[');
            bool first = true;
            foreach (object item in seq)
            {
                if (!first) sb.Append(',');
                first = false;
                AppendValue(sb, item);
            }
            sb.Append(']');
            return;
        }
        AppendString(sb, Convert.ToString(value, CultureInfo.InvariantCulture));
    }

    private static void AppendString(StringBuilder sb, string value)
    {
        sb.Append('"');
        if (value != null)
        {
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
        }
        sb.Append('"');
    }
}

internal static class DiagNative
{
    [DllImport("kernel32.dll")]
    public static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentProcessId();

    [DllImport("user32.dll")]
    public static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetProcessHandleCount(IntPtr hProcess, out uint pdwHandleCount);
}

