using System.Collections.Generic;
using System.Media;
using System.Text.Json;
using System.Windows.Threading;

namespace Monitor.App;

public sealed class NotificationService : IDisposable
{
    public NotificationService(Dispatcher dispatcher, Func<AppSettings> settings, LoggingService log)
        : this(dispatcher, settings, log, TimeProvider.System)
    {
    }

    public NotificationService(Dispatcher dispatcher, Func<AppSettings> settings, LoggingService log, TimeProvider clock)
    {
        this.dispatcher = dispatcher;
        this.settings = settings;
        this.log = log;
        this.clock = clock;
    }

    public NotificationService(Dispatcher dispatcher, Func<AppSettings> settings, LoggingService log, TimeProvider clock,
        Action<NotificationWindow> showWindow) : this(dispatcher, settings, log, clock)
    {
        this.showWindow = showWindow;
    }

    private enum Phase { Queued, Showing, Waiting, Finished, Acknowledged, Skipped, Failed }

    private sealed record Notice(ResetEvent Item, Phase State = Phase.Queued, int RepeatCount = 0,
        DateTimeOffset? ShownAt = null, DateTimeOffset? TimedOutAt = null, string? Reason = null);

    private readonly Dispatcher dispatcher;
    private readonly Func<AppSettings> settings;
    private readonly LoggingService log;
    private readonly TimeProvider clock;
    private readonly Action<NotificationWindow> showWindow = window => window.Show();
    private readonly Dictionary<string, Notice> notices = new(StringComparer.Ordinal);
    private JsonStore<Notice[]>? store;
    private Task saving = Task.CompletedTask;
    private ITimer? timer;
    private NotificationWindow? active;
    private NotificationWindow? testWindow;
    private string? activeKey;
    private bool verified = true;
    private bool disposed;
    public event Action? Changed;
    public event Action<string>? Warning;

    public async Task InitializeAsync(string directory, Action<string> warning, Action<string, Exception> invalidContent)
    {
        store = new JsonStore<Notice[]>(Path.Combine(directory, "notifications.json"), () => [], Validate, warning, invalidContent);
        // 缓存只能用来展示状态，首次成功同步后才能恢复预告，防止离线期间排期已撤销。
        verified = false;
        foreach (var notice in await store.LoadAsync())
        {
            notices.Add(notice.Item.SignalKey, notice);
        }
    }

    private static void Validate(Notice[] values)
    {
        var keys = new HashSet<string>();
        foreach (var notice in values)
        {
            if (notice?.Item is not { } item || string.IsNullOrWhiteSpace(item.Id) ||
                item.Kind is not ("reset_scheduled" or "reset_completed") || !keys.Add(item.SignalKey) ||
                !Enum.IsDefined(notice.State) || notice.RepeatCount < 0 ||
                (notice.State is Phase.Waiting or Phase.Finished && notice.TimedOutAt is null))
            {
                throw new ArgumentException("提醒记录无效");
            }
        }
    }

    private void Save()
    {
        if (store is not null)
        {
            // 状态是不可变快照，按 UI 操作顺序写入，避免较早的超时记录覆盖手动确认。
            saving = SaveAsync(saving, notices.Values.ToArray());
        }
    }

    private async Task SaveAsync(Task previous, Notice[] snapshot)
    {
        await previous;
        try
        {
            await store!.SaveAsync(snapshot);
        }
        catch (Exception error)
        {
            log.WriteError("保存提醒记录失败", error);
            Warning?.Invoke("提醒状态保存失败，重启后可能重复提醒。请检查磁盘和权限。");
        }
    }

    public Task FlushAsync()
    {
        return saving;
    }

    internal static DateTimeOffset? Start(ResetEvent item)
    {
        return !item.IsPending || item.IsDeadline || item.IsRollingOut ? null :
            item.WindowStart ?? (item.DateOnly ? null : item.EffectiveAt);
    }

    private static DateTimeOffset? Expiry(ResetEvent item)
    {
        if (!item.IsSchedule || item.IsRollingOut)
        {
            return null;
        }
        return item.WindowEnd ?? (item.DateOnly ? null : item.EffectiveAt);
    }

    private string? Blocked(ResetEvent item)
    {
        if (item.IsSchedule && (!item.IsPending || Expiry(item) <= clock.GetUtcNow()))
        {
            return "预告已失效";
        }
        if (!settings().EnableNotification)
        {
            return "已关闭通知";
        }
        return settings().ShouldNotify(item) ? null : "已关闭该分类提醒";
    }

    private string Key(ResetEvent item)
    {
        if (notices.ContainsKey(item.SignalKey))
        {
            return item.SignalKey;
        }
        // 接口补填或修订 signalId 时，同一阶段的原帖仍沿用原确认结果。
        return notices.FirstOrDefault(pair => pair.Value.Item.RecordKey == item.RecordKey).Key ?? item.SignalKey;
    }

    public string Describe(ResetEvent item)
    {
        if (!notices.TryGetValue(Key(item), out var notice))
        {
            return "未提醒 · " + (Blocked(item) ?? (!verified ? "等待首次同步" : "历史完成记录"));
        }
        var shown = notice.ShownAt is { } time ? $"已提醒 {time.ToLocalTime():MM-dd HH:mm:ss}" : "未提醒";
        if (notice.State == Phase.Acknowledged)
        {
            return $"已确认 · {shown}";
        }
        if (notice.State == Phase.Skipped)
        {
            return $"{shown} · {notice.Reason}";
        }
        if (!verified)
        {
            return $"{shown} · 等待同步后恢复";
        }
        if (notice.State == Phase.Failed)
        {
            return $"{shown} · 弹窗失败，下次检查重试";
        }
        if (notice.State == Phase.Queued)
        {
            return $"{shown} · 排队中";
        }
        if (notice.State == Phase.Showing)
        {
            return $"{shown} · 正在显示";
        }
        var (due, lead) = Next(notice);
        if (due.HasValue)
        {
            var label = lead > 0 ? $"提前 {lead} 分钟提醒" : $"等待重复（第 {notice.RepeatCount + 1} 次）";
            return $"{shown} · {label} {due.Value.ToLocalTime():MM-dd HH:mm:ss}";
        }
        return $"{shown} · {notice.Reason ?? "重复提醒已结束"}";
    }

    public void Enqueue(ResetEvent item)
    {
        if (disposed || dispatcher.HasShutdownStarted)
        {
            return;
        }
        dispatcher.BeginInvoke(() =>
        {
            if (!disposed && !notices.ContainsKey(Key(item)))
            {
                Add(item);
                Save();
                Pump();
            }
        });
    }

    private void Add(ResetEvent item)
    {
        var reason = Blocked(item);
        notices[item.SignalKey] = reason is null ? new Notice(item) : new Notice(item, Phase.Skipped, Reason: reason);
    }

    public void UpdateSchedules(RecordPage page, IReadOnlySet<string>? notificationKeys = null, ResetEvent? latest = null)
    {
        if (disposed)
        {
            return;
        }
        var firstSync = !verified;
        var previousWindow = active;
        verified = true;
        var current = page.Items.Where(item => !item.IsSchedule || item.IsPending)
            .DistinctBy(item => item.SignalKey).ToArray();
        var present = new HashSet<string>();
        foreach (var item in current)
        {
            var key = Key(item);
            if (!present.Add(key))
            {
                continue;
            }
            if (notices.TryGetValue(key, out var existing))
            {
                if (key != item.SignalKey)
                {
                    notices.Remove(key);
                    present.Add(item.SignalKey);
                    if (activeKey == key)
                    {
                        activeKey = item.SignalKey;
                    }
                }
                notices[item.SignalKey] = existing with { Item = item };
                if (activeKey == item.SignalKey && active is not null)
                {
                    active.DataContext = new EventViewModel(item, clock);
                }
            }
            else if (item.IsPending || notificationKeys?.Contains(item.SignalKey) == true)
            {
                // 旧客户端没有投递记录，仍有效的预告补一次，历史完成事件不能补发。
                Add(item);
            }
        }
        foreach (var (key, notice) in notices.ToArray())
        {
            if (!present.Contains(key))
            {
                if (notice.Item.IsSchedule && notice.State is not (Phase.Acknowledged or Phase.Skipped))
                {
                    Skip(key, notice, "预告已撤回、完成或进入下一阶段");
                    continue;
                }
                if (!notice.Item.IsSchedule && key != latest?.SignalKey &&
                    notice.State is Phase.Acknowledged or Phase.Finished or Phase.Skipped)
                {
                    notices.Remove(key);
                    continue;
                }
            }
            // 重新显示退出时仍打开的窗口不增加重复计数。失败的重复提醒重新校验到期时间。
            if ((firstSync && notice.State == Phase.Showing) || notice.State == Phase.Failed)
            {
                notices[key] = notice with { State = notice.TimedOutAt is null ? Phase.Queued : Phase.Waiting };
            }
        }
        ApplySettings();
        foreach (var item in page.Items)
        {
            if (ReferenceEquals(previousWindow, active) || activeKey != item.SignalKey || !current.Contains(item))
            {
                log.Write($"事件 ID {item.Id}，阶段 {item.Stage}，本轮未直接弹窗：{Describe(item)}");
            }
        }
    }

    private void Skip(string key, Notice notice, string reason)
    {
        notices[key] = notice with { State = Phase.Skipped, Reason = reason };
        log.Write($"事件 ID {notice.Item.Id}，阶段 {notice.Item.Stage}，取消提醒：{reason}");
        if (activeKey == key)
        {
            active?.CloseFromService(reason);
        }
    }

    public void ApplySettings()
    {
        if (disposed)
        {
            return;
        }
        foreach (var (key, notice) in notices.ToArray())
        {
            if (notice.State is Phase.Skipped or Phase.Acknowledged)
            {
                continue;
            }
            if (Blocked(notice.Item) is { } reason)
            {
                Skip(key, notice, reason);
            }
            else if (notice.State == Phase.Waiting && !settings().CanRepeatReminder(notice.RepeatCount))
            {
                notices[key] = Finish(notice);
            }
        }
        active?.UpdateReminderHint(settings());
        Save();
        Pump();
    }

    private Notice Finish(Notice notice)
    {
        var reason = notice.RepeatCount >= settings().MaxReminderRepeats ? "已达到重复上限" : "未开启超时重复";
        return notice with { State = Phase.Finished, Reason = reason };
    }

    private (DateTimeOffset? Due, int Lead) Next(Notice notice)
    {
        if (notice.TimedOutAt is not { } timeout)
        {
            return (null, 0);
        }
        var config = settings();
        DateTimeOffset? due = notice.State == Phase.Waiting && config.CanRepeatReminder(notice.RepeatCount)
            ? timeout.AddMinutes(config.ReminderIntervalMinutes) : null;
        var now = clock.GetUtcNow();
        if (Start(notice.Item) is not { } start || start <= now)
        {
            return (due, 0);
        }
        // 首次弹窗已覆盖过去的节点。休眠跨过多个节点时只展示最近的一次，到点重合时合并。
        var early = start.AddMinutes(-30);
        var late = start.AddMinutes(-10);
        var allowEarly = config.Remind30MinutesBefore && early > timeout;
        var allowLate = config.Remind10MinutesBefore && late > timeout;
        if (allowLate && late <= now)
        {
            return (late, 10);
        }
        if (allowEarly && (early <= now || due is null || early <= due))
        {
            return (early, 30);
        }
        if (allowLate && (due is null || late <= due))
        {
            return (late, 10);
        }
        return (due, 0);
    }

    private void Pump()
    {
        if (disposed)
        {
            return;
        }
        timer?.Dispose();
        timer = null;
        if (!verified)
        {
            Changed?.Invoke();
            return;
        }
        var now = clock.GetUtcNow();
        DateTimeOffset? wake = null;
        foreach (var (key, notice) in notices.ToArray())
        {
            if (notice.State is Phase.Skipped or Phase.Acknowledged)
            {
                continue;
            }
            if (Blocked(notice.Item) is { } reason)
            {
                Skip(key, notice, reason);
                Save();
                continue;
            }
            if (Expiry(notice.Item) is { } end && (wake is null || end < wake))
            {
                wake = end;
            }
            if (active is not null || notice.State is Phase.Failed or Phase.Showing)
            {
                continue;
            }
            if (notice.State == Phase.Queued)
            {
                Show(notice, 0, false);
                continue;
            }
            var (due, lead) = Next(notice);
            if (due <= now)
            {
                Show(notice, lead, lead == 0);
            }
            else if (due.HasValue && (wake is null || due < wake))
            {
                wake = due;
            }
        }
        if (wake.HasValue)
        {
            // 一次只等待最近节点，长排期分段等待，避免超出系统计时器上限。
            var delay = wake.Value - clock.GetUtcNow();
            timer = clock.CreateTimer(OnTimer, null, TimeSpan.FromMilliseconds(Math.Clamp(delay.TotalMilliseconds,
                1, TimeSpan.FromDays(1).TotalMilliseconds)), Timeout.InfiniteTimeSpan);
        }
        Changed?.Invoke();
    }

    private void OnTimer(object? state)
    {
        if (dispatcher.HasShutdownStarted)
        {
            return;
        }
        try
        {
            // 即使旧回调已经入队，也要在 UI 线程重新核对最新的确认状态、排期与设置。
            dispatcher.BeginInvoke(Pump);
        }
        catch (InvalidOperationException error)
        {
            log.WriteError("派发提醒失败", error);
        }
    }

    private void Show(Notice notice, int lead, bool repeat)
    {
        var item = notice.Item;
        var count = notice.RepeatCount + (repeat ? 1 : 0);
        var label = $"事件 ID {item.Id}，阶段 {item.Stage}，重复次数 {count}";
        NotificationWindow? window = null;
        try
        {
            window = new NotificationWindow(item, settings(), count, message => log.Write($"{label}，{message}"), clock);
            if (lead > 0)
            {
                window.Heading.Text = $"预告 · 开始前 {lead} 分钟提醒";
            }
            showWindow(window);
            if (!window.IsVisible)
            {
                throw new InvalidOperationException("提醒窗口未能显示");
            }
        }
        catch (Exception error)
        {
            notices[item.SignalKey] = notice with { State = Phase.Failed };
            log.WriteError($"{label}，弹窗失败，下次同步重试", error);
            window?.CloseFromService("显示失败");
            Save();
            return;
        }
        // 构造或显示失败都不能消耗重复次数，也不能写入成功时间。
        active = window;
        activeKey = item.SignalKey;
        window.Closed += OnClosed;
        notices[activeKey] = new Notice(item, Phase.Showing, count, clock.GetUtcNow());
        Save();
        log.Write($"{label}，显示重置提醒" + (lead > 0 ? $"（提前 {lead} 分钟）" : ""));
        PlaySound();
    }

    private void PlaySound()
    {
        if (settings().EnableSound)
        {
            try
            {
                SystemSounds.Asterisk.Play();
            }
            catch (Exception error)
            {
                log.WriteError("系统声音失败", error);
            }
        }
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        if (sender is not NotificationWindow window || activeKey is not { } key || !ReferenceEquals(window, active))
        {
            return;
        }
        window.Closed -= OnClosed;
        active = null;
        activeKey = null;
        if (disposed)
        {
            return;
        }
        var notice = notices[key];
        if (window.IsAcknowledged)
        {
            notices[key] = notice with { State = Phase.Acknowledged };
        }
        else if (window.TimedOut)
        {
            var waiting = notice with { State = Phase.Waiting, TimedOutAt = clock.GetUtcNow() };
            notices[key] = settings().CanRepeatReminder(notice.RepeatCount) ? waiting : Finish(waiting);
        }
        log.Write($"事件 ID {notice.Item.Id}，阶段 {notice.Item.Stage}，{Describe(notice.Item)}");
        Save();
        dispatcher.BeginInvoke(Pump);
    }

    public void Remind(ResetEvent item)
    {
        if (disposed)
        {
            return;
        }
        if (!verified || Blocked(item) is not null)
        {
            var reason = Blocked(item) ?? "请先立即检查以确认公告状态";
            log.Write($"事件 ID {item.Id}，手动提醒未显示：{reason}");
            Warning?.Invoke(reason);
            return;
        }
        if (activeKey == Key(item))
        {
            active?.Activate();
            return;
        }
        notices.Remove(Key(item));
        Add(item);
        log.Write($"事件 ID {item.Id}，手动重新提醒");
        Save();
        Pump();
    }

    public void Test()
    {
        if (disposed)
        {
            return;
        }
        if (testWindow is not null)
        {
            testWindow.Activate();
            return;
        }
        var sample = new ResetEvent("test", "reset_completed", "global", clock.GetUtcNow(), null,
            "这是一条本地测试消息，没有发生真实重置。关闭不会影响任何实际提醒。", JsonSerializer.SerializeToElement(new { }));
        try
        {
            testWindow = new NotificationWindow(sample, settings() with { EnableRepeatReminder = false }, 0,
                message => log.Write("测试弹窗，" + message), clock);
            testWindow.Heading.Text = "测试弹窗 · 本地示例";
            testWindow.Title = "测试弹窗";
            testWindow.Closed += (_, _) => testWindow = null;
            showWindow(testWindow);
            PlaySound();
        }
        catch (Exception error)
        {
            testWindow?.CloseFromService("显示失败");
            testWindow = null;
            log.WriteError("测试弹窗失败", error);
            Warning?.Invoke("测试弹窗失败，请查看日志。");
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        timer?.Dispose();
        active?.CloseFromService("程序退出");
        testWindow?.CloseFromService("程序退出");
    }
}
