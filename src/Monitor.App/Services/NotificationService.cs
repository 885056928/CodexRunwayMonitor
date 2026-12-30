using System.Collections.Generic;
using System.Media;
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

    private sealed class PendingNotice(ResetEvent item)
    {
        public ResetEvent Item { get; set; } = item;
        public int RepeatCount { get; set; }
        public DateTimeOffset? TimedOutAt { get; set; }
        public ITimer? Timer { get; set; }
        public string LogLabel => $"事件 ID {Item.Id}，阶段 {Item.Stage}，重复次数 {RepeatCount}";
    }

    private readonly Dispatcher dispatcher;
    private readonly Func<AppSettings> settings;
    private readonly LoggingService log;
    private readonly TimeProvider clock;
    private readonly Queue<string> queue = new();
    private readonly HashSet<string> seen = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingNotice> pending = new(StringComparer.Ordinal);
    private NotificationWindow? active;
    private bool disposed;

    public void Enqueue(ResetEvent value)
    {
        if (disposed || dispatcher.HasShutdownStarted)
        {
            return;
        }
        dispatcher.BeginInvoke(() =>
        {
            if (disposed)
            {
                return;
            }
            if (!settings().EnableNotification)
            {
                ApplySettings();
                return;
            }
            if (!seen.Add(value.SignalKey) || !settings().ShouldNotify(value))
            {
                return;
            }
            pending.Add(value.SignalKey, new PendingNotice(value));
            queue.Enqueue(value.SignalKey);
            ShowNext();
        });
    }

    public void ApplySettings()
    {
        if (disposed)
        {
            return;
        }
        var current = settings();
        if (!current.EnableNotification)
        {
            ClearPending();
            active?.CloseFromService("已关闭提醒");
            return;
        }
        RemovePending(notice => !current.ShouldNotify(notice.Item) ||
            (notice.TimedOutAt.HasValue && !current.CanRepeatReminder(notice.RepeatCount)));
        if (active?.DataContext is EventViewModel model && !pending.ContainsKey(model.Item.SignalKey))
        {
            active.CloseFromService("已关闭分类提醒");
        }
        active?.UpdateReminderHint(current);
        foreach (var notice in pending.Values)
        {
            if (notice.Timer is not null)
            {
                // 修改间隔后从上一次超时点重新计算，不因保存其他设置而推迟下一次提醒。
                notice.Timer.Change(RemainingDelay(notice), Timeout.InfiniteTimeSpan);
            }
        }
    }

    public void UpdateSchedules(RecordPage page)
    {
        // 公告进入发放、完成或撤回后，旧阶段的重复提醒应立即失效。
        RemovePending(notice => notice.Item.IsSchedule &&
            !page.Items.Any(current => current.IsPending && current.SignalKey == notice.Item.SignalKey));
        if (active?.DataContext is EventViewModel { Item.IsSchedule: true } model && !pending.ContainsKey(model.Item.SignalKey))
        {
            // 手动关闭模式下，已失效的预告也不能挡住后续的完成提醒。
            active.CloseFromService("预告已失效");
        }
        foreach (var current in page.Items)
        {
            if (pending.TryGetValue(current.SignalKey, out var notice))
            {
                // 同一公告的译文或预计时间可能被修订，重复提醒使用最新正文。
                notice.Item = current;
                if (active?.DataContext is EventViewModel displayed && displayed.Item.SignalKey == current.SignalKey)
                {
                    active.DataContext = new EventViewModel(current, clock);
                }
            }
        }
    }

    private void RemovePending(Func<PendingNotice, bool> shouldRemove)
    {
        foreach (var notice in pending.Values.Where(shouldRemove).ToArray())
        {
            pending.Remove(notice.Item.SignalKey);
            notice.Timer?.Dispose();
            notice.Timer = null;
        }
    }

    private void ShowNext()
    {
        if (disposed || active is not null || queue.Count == 0)
        {
            return;
        }
        if (!settings().EnableNotification)
        {
            ApplySettings();
            return;
        }
        var key = queue.Dequeue();
        if (!pending.TryGetValue(key, out var notice))
        {
            dispatcher.BeginInvoke(ShowNext);
            return;
        }
        if (notice.TimedOutAt.HasValue)
        {
            // 计时结束后可能还在其他窗口后面排队，显示前再检查设置及已用次数。
            if (!settings().CanRepeatReminder(notice.RepeatCount))
            {
                pending.Remove(key);
                dispatcher.BeginInvoke(ShowNext);
                return;
            }
            if (RemainingDelay(notice) > TimeSpan.Zero)
            {
                ScheduleReminder(notice);
                dispatcher.BeginInvoke(ShowNext);
                return;
            }
            notice.TimedOutAt = null;
            notice.RepeatCount++;
        }
        try
        {
            var window = new NotificationWindow(notice.Item, settings(), notice.RepeatCount,
                message => log.Write($"{notice.LogLabel}，{message}"), clock);
            active = window;
            window.Closed += (_, _) => OnWindowClosed(window, notice);
            window.Show();
            log.Write($"{notice.LogLabel}，显示重置提醒");
            if (settings().EnableSound)
            {
                try
                {
                    SystemSounds.Asterisk.Play();
                }
                catch (Exception e)
                {
                    log.WriteError("系统声音失败", e);
                }
            }
        }
        catch (Exception e)
        {
            active = null;
            pending.Remove(key);
            log.WriteError($"{notice.LogLabel}，提醒窗口创建失败", e);
            dispatcher.BeginInvoke(ShowNext);
        }
    }

    private void OnWindowClosed(NotificationWindow window, PendingNotice notice)
    {
        if (ReferenceEquals(active, window))
        {
            active = null;
        }
        if (disposed)
        {
            return;
        }

        // 只允许自然超时的窗口进入下一轮。手动关闭、预告撤销和关闭分类都终止本条提醒。
        var key = notice.Item.SignalKey;
        if (window.TimedOut && pending.ContainsKey(key) && settings().CanRepeatReminder(notice.RepeatCount))
        {
            notice.TimedOutAt = clock.GetUtcNow();
            ScheduleReminder(notice);
        }
        else
        {
            pending.Remove(key);
        }
        dispatcher.BeginInvoke(ShowNext);
    }

    private TimeSpan RemainingDelay(PendingNotice notice)
    {
        var due = notice.TimedOutAt!.Value.AddMinutes(settings().ReminderIntervalMinutes);
        var remaining = due - clock.GetUtcNow();
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    private void ScheduleReminder(PendingNotice notice)
    {
        notice.Timer = clock.CreateTimer(OnReminderTimer, notice, RemainingDelay(notice), Timeout.InfiniteTimeSpan);
        log.Write($"{notice.LogLabel}，超时后间隔 {settings().ReminderIntervalMinutes} 分钟再次提醒");
    }

    private void OnReminderTimer(object? state)
    {
        if (dispatcher.HasShutdownStarted)
        {
            return;
        }
        var notice = (PendingNotice)state!;
        try
        {
            // 时钟回调可能运行在线程池；队列、窗口和待确认状态只在 UI 线程访问。
            dispatcher.BeginInvoke(() => Repeat(notice));
        }
        catch (InvalidOperationException error)
        {
            log.WriteError($"事件 {notice.Item.Id} 再次提醒派发失败", error);
        }
    }

    private void Repeat(PendingNotice notice)
    {
        // 关闭提醒后，先前已进入 Dispatcher 的回调也不得再次入队。
        if (disposed || notice.Timer is null)
        {
            return;
        }
        notice.Timer.Dispose();
        notice.Timer = null;
        queue.Enqueue(notice.Item.SignalKey);
        ShowNext();
    }

    private void ClearPending()
    {
        queue.Clear();
        RemovePending(_ => true);
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        ClearPending();
        try
        {
            active?.CloseFromService("程序退出");
        }
        catch (Exception e)
        {
            log.WriteError("提醒关闭失败", e);
        }
    }
}
