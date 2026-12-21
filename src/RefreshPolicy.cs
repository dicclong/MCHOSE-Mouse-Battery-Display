using System;
// PDF 07 页建议周期：前台 5 秒；后台 30 秒；充电 10 秒；低于 20% 15 秒；无设备 30 秒。
// 1.2.0-beta.2：可选自定义周期（3–3600 秒）覆盖上述间隔；仍由统一扫描调度器执行，
// 单轮在途、超时隔离与失败退避保持不变。
internal static class RefreshPolicy
{
    public const int ForegroundMs = 5000;
    public const int BackgroundMs = 30000;
    public const int ChargingMs = 10000;
    public const int LowBatteryMs = 15000;
    public const int NoDeviceMs = 30000;
    public const int MinCustomSeconds = 3;
    public const int MaxCustomSeconds = 3600;

    public static int Choose(bool windowOpen, bool hasDevice, int battery, bool charging, bool offline = false)
    {
        return Choose(windowOpen, hasDevice, battery, charging, offline, 0);
    }

    public static int Choose(bool windowOpen, bool hasDevice, int battery, bool charging, bool offline, int customIntervalMs)
    {
        if (customIntervalMs > 0) return Math.Max(1000, customIntervalMs);
        if (!hasDevice) return NoDeviceMs;
        if (offline) return 60000;
        if (charging) return ChargingMs;
        if (battery >= 0 && battery < 20) return LowBatteryMs;
        return windowOpen ? ForegroundMs : BackgroundMs;
    }
}

// One bounded burst on the existing automatic timer. No additional worker or timer.
internal sealed class ChargeProbe
{
    private static readonly int[] delays = { 600, 1100, 1800 };
    private int index = delays.Length;
    private DateTime expires;
    public void Arm(DateTime now)
    {
        if (index < delays.Length && now < expires) return;
        index = 0;
        expires = now.AddSeconds(6);
    }
    public void Stop() { index = delays.Length; }
    public int Interval(int regular, DateTime now)
    {
        return index < delays.Length && now < expires ? Math.Min(regular, delays[index]) : regular;
    }
    public void Completed(string trigger)
    {
        if (trigger == "auto" && index < delays.Length) index++;
    }
}