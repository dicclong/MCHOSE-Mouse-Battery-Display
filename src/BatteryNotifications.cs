using System;
using System.Collections.Generic;

internal enum BatteryNotificationLevel
{
    Low20,
    Low10,
    Low5,
    FullyCharged
}

internal sealed class BatteryNotification
{
    public string DeviceId = "";
    public string DeviceName = "";
    public int Battery;
    public BatteryNotificationLevel Level;
    public string Title = "";
    public string Text = "";
}

internal sealed class BatteryNotificationBatch
{
    public readonly List<BatteryNotification> Notifications = new List<BatteryNotification>();
    public bool StateChanged;
}

// 纯状态机：UI 只负责展示和保存。每台物理设备独立记录已提醒档位。
internal sealed class BatteryNotificationManager
{
    private const int Low20Mask = 1;
    private const int Low10Mask = 2;
    private const int Low5Mask = 4;
    private const int FullMask = 8;
    private readonly AppSettings settings;

    public BatteryNotificationManager(AppSettings appSettings)
    {
        if (appSettings == null) throw new ArgumentNullException("appSettings");
        settings = appSettings;
        if (settings.notifications == null) settings.notifications = new NotificationSettings();
        if (settings.notificationState == null)
            settings.notificationState = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    }

    public BatteryNotificationBatch Evaluate(IEnumerable<DeviceState> devices)
    {
        var batch = new BatteryNotificationBatch();
        if (devices == null) return batch;
        foreach (DeviceState device in devices) EvaluateDevice(device, batch);
        return batch;
    }

    public BatteryNotificationBatch EvaluateDevice(DeviceState device)
    {
        var batch = new BatteryNotificationBatch();
        EvaluateDevice(device, batch);
        return batch;
    }

    private void EvaluateDevice(DeviceState device, BatteryNotificationBatch batch)
    {
        if (device == null || string.IsNullOrWhiteSpace(device.DeviceId)) return;
        int oldMask;
        settings.notificationState.TryGetValue(device.DeviceId, out oldMask);
        int mask = oldMask & 15;
        bool valid = IsValidBattery(device);

        if (valid)
        {
            // 回差：20/10/5 档分别在至少 25/15/10% 时恢复资格。
            if (device.Battery >= 25) mask &= ~Low20Mask;
            if (device.Battery >= 15) mask &= ~Low10Mask;
            if (device.Battery >= 10) mask &= ~Low5Mask;
            if (device.Battery < 100) mask &= ~FullMask;
        }
        if (device.Charging && !device.Full) mask &= ~FullMask;

        if (valid && CanNotifyLowBattery(device))
        {
            int crossed = 0;
            if (device.Battery <= 20) crossed |= Low20Mask;
            if (device.Battery <= 10) crossed |= Low10Mask;
            if (device.Battery <= 5) crossed |= Low5Mask;
            int newlyCrossed = crossed & ~mask;
            if (newlyCrossed != 0)
            {
                // 即使对应开关关闭，也记录已经跨过的档位；单次跨多档只发最高严重等级。
                mask |= crossed;
                if ((newlyCrossed & Low5Mask) != 0 && settings.notifications.low5)
                    AddNotification(batch, device, BatteryNotificationLevel.Low5);
                else if ((newlyCrossed & Low10Mask) != 0 && settings.notifications.low10)
                    AddNotification(batch, device, BatteryNotificationLevel.Low10);
                else if ((newlyCrossed & Low20Mask) != 0 && settings.notifications.low20)
                    AddNotification(batch, device, BatteryNotificationLevel.Low20);
            }
        }

        if (valid && IsConfirmedFull(device) && (mask & FullMask) == 0)
        {
            mask |= FullMask;
            if (settings.notifications.fullyCharged)
                AddNotification(batch, device, BatteryNotificationLevel.FullyCharged);
        }

        if (mask != oldMask || !settings.notificationState.ContainsKey(device.DeviceId))
        {
            settings.notificationState[device.DeviceId] = mask;
            batch.StateChanged = true;
        }
    }

    private static bool IsValidBattery(DeviceState device)
    {
        return !device.MouseOffline && !device.ReadError && device.Battery >= 0 && device.Battery <= 100 &&
            device.Kind != DeviceStatusKind.Unknown && device.Kind != DeviceStatusKind.Offline &&
            device.Kind != DeviceStatusKind.ReadError;
    }

    private static bool CanNotifyLowBattery(DeviceState device)
    {
        return device.Kind != DeviceStatusKind.Charging && device.Kind != DeviceStatusKind.Full;
    }

    private static bool IsConfirmedFull(DeviceState device)
    {
        return device.Kind == DeviceStatusKind.Full && device.Full && device.ChargeStatus == 2 && device.Battery == 100;
    }

    private static void AddNotification(BatteryNotificationBatch batch, DeviceState device, BatteryNotificationLevel level)
    {
        var notification = new BatteryNotification
        {
            DeviceId = device.DeviceId,
            DeviceName = string.IsNullOrWhiteSpace(device.DisplayLabel) ? device.BaseName : device.DisplayLabel,
            Battery = device.Battery,
            Level = level
        };
        switch (level)
        {
            case BatteryNotificationLevel.Low5:
                notification.Title = "鼠标电量即将耗尽";
                notification.Text = notification.DeviceName + " 当前剩余电量 " + device.Battery + "%，请立即充电。";
                break;
            case BatteryNotificationLevel.Low10:
                notification.Title = "鼠标电量不足";
                notification.Text = notification.DeviceName + " 当前剩余电量 " + device.Battery + "%，请尽快为鼠标充电。";
                break;
            case BatteryNotificationLevel.Low20:
                notification.Title = "鼠标电量较低";
                notification.Text = notification.DeviceName + " 当前剩余电量 " + device.Battery + "%，建议充电。";
                break;
            default:
                notification.Title = "鼠标已充满";
                notification.Text = notification.DeviceName + " 已充满，可以取下充电设备。";
                break;
        }
        batch.Notifications.Add(notification);
    }
}
