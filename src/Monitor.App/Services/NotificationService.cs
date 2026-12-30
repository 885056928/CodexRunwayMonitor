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

    public const int ReminderIntervalMinutes = 15;

    private readonly Dispatcher dispatcher;
    private readonly Func<AppSettings> settings;
    private readonly LoggingService log;
    private readonly TimeProvider clock;
    private readonly Queue<string> queue = new();
    private readonly HashSet<string> seen = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ResetEvent> pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ITimer> reminders = new(StringComparer.Ordinal);
    private NotificationWindow? active;
    private bool disposed;

    public void Enqueue(ResetEvent value)
    {
        if (disposed || dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke(() =>
        {
            if (disposed) return;
            if (!settings().EnableNotification)
            {
                ApplySettings();
                return;
            }
            if (!seen.Add(value.SignalKey) || !settings().ShouldNotify(value))
            {
                return;
            }
            pending.Add(value.SignalKey, value);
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
        if (!settings().EnableNotification)
        {
            ClearPending();
            return;
        }
        RemovePending(item => !settings().ShouldNotify(item));
    }

    public void UpdateSchedules(RecordPage page)
    {
        // 公告进入发放、完成或撤回后，旧阶段的重复提醒应立即失效。
        RemovePending(item => item.IsSchedule && !page.Items.Any(current => current.IsPending && current.SignalKey == item.SignalKey));
        if (active?.DataContext is EventViewModel { Item.IsSchedule: true } model && !pending.ContainsKey(model.Item.SignalKey))
        {
            // 手动关闭模式下，已失效的预告也不能挡住后续的完成提醒。
            active.Close();
        }
        foreach (var current in page.Items)
        {
            if (pending.ContainsKey(current.SignalKey))
            {
                // 同一公告的译文或预计时间可能被修订，重复提醒使用最新正文。
                pending[current.SignalKey] = current;
                if (active?.DataContext is EventViewModel displayed && displayed.Item.SignalKey == current.SignalKey)
                {
                    active.DataContext = new EventViewModel(current, clock);
                }
            }
        }
    }

    private void RemovePending(Func<ResetEvent, bool> shouldRemove)
    {
        foreach (var item in pending.Values.Where(shouldRemove).ToArray())
        {
            pending.Remove(item.SignalKey);
            if (reminders.Remove(item.SignalKey, out var timer))
            {
                timer.Dispose();
            }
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
        if (!pending.TryGetValue(key, out var value))
        {
            dispatcher.BeginInvoke(ShowNext);
            return;
        }
        try
        {
            var window = new NotificationWindow(value, settings().AutoCloseNotificationSeconds, message => log.Write(message), clock);
            active = window;
            window.Closed += (_, _) => OnWindowClosed(window, value);
            window.Show();
            log.Write("显示重置提醒");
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
            log.WriteError("提醒窗口创建失败", e);
            ScheduleReminder(value);
            dispatcher.BeginInvoke(ShowNext);
        }
    }

    private void OnWindowClosed(NotificationWindow window, ResetEvent value)
    {
        if (ReferenceEquals(active, window)) active = null;
        if (disposed) return;
        if (window.IsAcknowledged)
        {
            pending.Remove(value.SignalKey);
        }
        else
        {
            ScheduleReminder(value);
        }
        dispatcher.BeginInvoke(ShowNext);
    }

    private void ScheduleReminder(ResetEvent value)
    {
        if (disposed) return;
        if (!settings().EnableNotification)
        {
            ApplySettings();
            return;
        }
        if (!pending.ContainsKey(value.SignalKey))
        {
            return;
        }
        if (reminders.Remove(value.SignalKey, out var previous))
        {
            previous.Dispose();
        }
        // 每次未确认关闭后重新计时，而不是从首次弹窗起累积固定周期。
        reminders[value.SignalKey] = clock.CreateTimer(OnReminderTimer, value, TimeSpan.FromMinutes(ReminderIntervalMinutes), Timeout.InfiniteTimeSpan);
        log.Write($"事件 {value.SignalKey} 尚未确认，{ReminderIntervalMinutes} 分钟后再次提醒");
    }

    private void OnReminderTimer(object? state)
    {
        if (dispatcher.HasShutdownStarted) return;
        try
        {
            // 时钟回调可能运行在线程池；队列、窗口和待确认状态只在 UI 线程访问。
            dispatcher.BeginInvoke(() => Repeat((ResetEvent)state!));
        }
        catch (InvalidOperationException error)
        {
            log.WriteError("再次提醒派发失败", error);
        }
    }

    private void Repeat(ResetEvent value)
    {
        if (disposed || !reminders.Remove(value.SignalKey, out var timer))
        {
            return;
        }
        timer.Dispose();
        if (!settings().EnableNotification)
        {
            ApplySettings();
            return;
        }
        if (!pending.ContainsKey(value.SignalKey))
        {
            return;
        }
        // 重提醒复用原事件，不重新请求 API，也不改变事件持久化去重状态。
        queue.Enqueue(value.SignalKey);
        ShowNext();
    }

    private void ClearPending()
    {
        queue.Clear();
        pending.Clear();
        foreach (var timer in reminders.Values) timer.Dispose();
        reminders.Clear();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        ClearPending();
        try
        {
            active?.Close();
        }
        catch (Exception e)
        {
            log.WriteError("提醒关闭失败", e);
        }
    }
}
