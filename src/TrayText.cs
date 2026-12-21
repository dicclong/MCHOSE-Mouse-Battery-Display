using System;
using System.Text;

// PDF 05 页（09/11）：传统 WinForms NotifyIcon.Text 上限 63 字符。先清理 NUL/换行/连续空白，
// 超长时只截短设备名，完整保留“电量 · 状态/连接方式”。
internal static class TrayText
{
    public const int MaxLength = 63;

    public static string Build(string deviceName, int percent, string status)
    {
        string name = Clean(deviceName);
        if (string.IsNullOrEmpty(name)) name = "鼠标电量";
        string state = Clean(status);
        string core = percent >= 0 ? percent + "% · " + state : state;
        if (core.Length > MaxLength) core = core.Substring(0, MaxLength);
        string full = name + ": " + core;
        if (full.Length <= MaxLength) return full;
        string suffix = "…: " + core;
        int room = MaxLength - suffix.Length;
        if (room <= 0) return suffix.Substring(0, MaxLength);
        string shortName = name.Length > room ? name.Substring(0, room).TrimEnd() : name;
        return shortName + suffix;
    }

    private static string Clean(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new StringBuilder(value.Length);
        bool pendingSpace = false;
        foreach (char c in value)
        {
            if (c == '\0') continue;
            if (char.IsWhiteSpace(c) || char.IsControl(c)) { pendingSpace = sb.Length > 0; continue; }
            if (pendingSpace) { sb.Append(' '); pendingSpace = false; }
            sb.Append(c);
        }
        return sb.ToString().Trim();
    }
}
