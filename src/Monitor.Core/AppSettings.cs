namespace Monitor.Core;

public sealed record AppSettings
{
    // 界面输入与持久化校验共用边界，避免修改设置范围时两处规则不一致。
    public const int MinimumCheckIntervalMinutes = 3;
    public const int MaximumCheckIntervalMinutes = 1440;
    public const int MinimumRequestTimeoutSeconds = 5;
    public const int MaximumRequestTimeoutSeconds = 120;
    public const int MinimumAutoCloseNotificationSeconds = 0;
    public const int MaximumAutoCloseNotificationSeconds = 3600;

    public const int MinimumReminderIntervalMinutes = 1;
    public const int MaximumReminderIntervalMinutes = 1440;
    public const int MinimumReminderRepeats = 1;
    public const int MaximumReminderRepeats = 99;

    public const int RequestsPerHour = 60;

    public string ApiBaseUrl { get; init; } = "https://www.codexrunway.com/openapi/v1";
    public int CheckIntervalMinutes { get; init; } = 5;
    public int RequestTimeoutSeconds { get; init; } = 30;
    public bool AutoStartMonitoring { get; init; } = true;
    public bool SilentStart { get; init; }
    public bool StartWithWindows { get; init; }
    public bool MinimizeToTray { get; init; } = true;
    public bool EnableNotification { get; init; } = true;
    public bool NotifyGlobal { get; init; } = true;
    public bool NotifyBanked { get; init; } = true;
    public bool NotifyCombined { get; init; } = true;
    public bool NotifyScheduled { get; init; } = true;
    public bool Remind30MinutesBefore { get; init; } = true;
    public bool Remind10MinutesBefore { get; init; } = true;
    public bool NotifyRollout { get; init; } = true;
    public bool EnableSound { get; init; } = true;
    public bool EnableLogging { get; init; } = true;
    public bool EnableUsageReporting { get; init; } = true;
    public int AutoCloseNotificationSeconds { get; init; } = 10;
    public bool EnableRepeatReminder { get; init; } = true;
    public int ReminderIntervalMinutes { get; init; } = 15;
    public int MaxReminderRepeats { get; init; } = 3;
    public bool FirstRunSilent { get; init; } = true;

    public bool CanRepeatReminder(int repeatCount)
    {
        // 首次弹窗不占用重复次数。改为手动关闭后，先前排定的重提醒也应失效。
        return EnableNotification && EnableRepeatReminder && AutoCloseNotificationSeconds > 0 && repeatCount < MaxReminderRepeats;
    }

    public bool ShouldNotify(ResetEvent value)
    {
        if (!EnableNotification)
        {
            return false;
        }
        if (value.IsSchedule)
        {
            return value.IsPending && (value.IsRollingOut ? NotifyRollout : NotifyScheduled);
        }
        return value.ResetType switch
        {
            "global" => NotifyGlobal,
            "banked" => NotifyBanked,
            "global_and_banked" => NotifyCombined,
            _ => false
        };
    }

    public void Validate()
    {
        if (!Uri.TryCreate(ApiBaseUrl, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("API 地址须为 HTTPS，且不包含用户名、密码、查询参数或片段。");
        if (CheckIntervalMinutes is < MinimumCheckIntervalMinutes or > MaximumCheckIntervalMinutes)
            throw new ArgumentException($"检查间隔须为 {MinimumCheckIntervalMinutes}–{MaximumCheckIntervalMinutes} 分钟。");
        if (RequestTimeoutSeconds is < MinimumRequestTimeoutSeconds or > MaximumRequestTimeoutSeconds)
            throw new ArgumentException($"请求超时须为 {MinimumRequestTimeoutSeconds}–{MaximumRequestTimeoutSeconds} 秒。");
        if (AutoCloseNotificationSeconds is < MinimumAutoCloseNotificationSeconds or > MaximumAutoCloseNotificationSeconds)
            throw new ArgumentException($"自动关闭须为 {MinimumAutoCloseNotificationSeconds}–{MaximumAutoCloseNotificationSeconds} 秒，0 表示手动关闭。");
        if (ReminderIntervalMinutes is < MinimumReminderIntervalMinutes or > MaximumReminderIntervalMinutes)
        {
            throw new ArgumentException($"重复间隔须为 {MinimumReminderIntervalMinutes}–{MaximumReminderIntervalMinutes} 分钟。");
        }
        if (MaxReminderRepeats is < MinimumReminderRepeats or > MaximumReminderRepeats)
        {
            throw new ArgumentException($"最多重复次数须为 {MinimumReminderRepeats}–{MaximumReminderRepeats} 次。");
        }
    }
}
