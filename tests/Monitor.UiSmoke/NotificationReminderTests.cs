using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Monitor.App;
using Monitor.Core;

internal static class NotificationReminderTests
{
    public static async Task RunAsync(string directory, string screenshotPath, Action<bool, string> check)
    {
        await VerifyRemindersAsync(directory, screenshotPath, check);
        await VerifyRecoveryAsync(directory, check);
        await VerifyDisplayFailureAsync(directory, check);
        var entries = Directory.EnumerateFiles(Path.Combine(directory, "Logs"), "app.log", SearchOption.AllDirectories)
            .SelectMany(File.ReadLines).ToArray();
        check(entries.Any(line => line.Contains("事件 ID title-close") && line.Contains("手动关闭")) &&
            entries.Any(line => line.Contains("事件 ID escape") && line.Contains("原因 Esc")) &&
            entries.Any(line => line.Contains("事件 ID capped") && line.Contains("重复次数 2") && line.Contains("自动超时")),
            "Reminder log records the event ID, repeat number and close reason");
    }

    private static async Task VerifyRemindersAsync(string directory, string screenshotPath, Action<bool, string> check)
    {
        var clock = new TestClock();
        var settings = new AppSettings { EnableSound = false };
        await using var log = new LoggingService(Path.Combine(directory, "Logs"));
        using var service = new NotificationService(Dispatcher.CurrentDispatcher, () => settings, log, clock);

        service.Enqueue(Event("repeat"));
        await FlushAsync();
        check(Windows().Length == 1, "New event opens exactly one notification");
        await Program.Render(Windows().Single(), screenshotPath);
        clock.Advance(TimeSpan.FromSeconds(9));
        await FlushAsync();
        check(Windows().Length == 1, "Notification remains visible before the ten-second deadline");
        clock.Advance(TimeSpan.FromSeconds(1));
        await FlushAsync();
        check(Windows().Length == 0, "Unacknowledged notification closes at ten seconds");

        clock.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1));
        await FlushAsync();
        check(Windows().Length == 0, "Reminder does not appear before fifteen minutes after automatic close");
        clock.Advance(TimeSpan.FromSeconds(1));
        await FlushAsync();
        check(Windows().Length == 1 && EventId(Windows().Single()) == "事件 ID：repeat", "Unacknowledged event reappears at the fifteen-minute deadline");
        clock.Advance(TimeSpan.FromSeconds(10));
        await FlushAsync();
        clock.Advance(TimeSpan.FromMinutes(15));
        await FlushAsync();
        check(Windows().Length == 1, "Automatic dismissal continues below the configured limit");
        Acknowledge(Windows().Single());
        await FlushAsync();
        clock.Advance(TimeSpan.FromHours(1));
        await FlushAsync();
        check(Windows().Length == 0 && clock.PendingTimers == 0, "Explicit acknowledgement stops further reminders and releases timers");

        service.Enqueue(Event("title-close"));
        await FlushAsync();
        var titleWindow = Windows().Single();
        SystemCommands.CloseWindow(titleWindow);
        await FlushAsync();
        clock.Advance(TimeSpan.FromHours(1));
        await FlushAsync();
        check(titleWindow.IsAcknowledged && Windows().Length == 0 && clock.PendingTimers == 0,
            "System close (title bar or Alt+F4) acknowledges and releases all timers");

        service.Enqueue(Event("race"));
        await FlushAsync();
        var raceWindow = Windows().Single();
        // 超时操作已派发但尚未执行，手动关闭仍然先于自动关闭。
        clock.Advance(TimeSpan.FromSeconds(10));
        raceWindow.Close();
        await FlushAsync();
        service.Enqueue(Event("race"));
        clock.Advance(TimeSpan.FromHours(1));
        await FlushAsync();
        check(raceWindow.IsAcknowledged && Windows().Length == 0 && clock.PendingTimers == 0,
            "A pending timeout and repeated delivery cannot revive a manually closed event");

        service.Enqueue(Event("escape"));
        await FlushAsync();
        var escapeWindow = Windows().Single();
        escapeWindow.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(escapeWindow), 0, Key.Escape)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        });
        await FlushAsync();
        clock.Advance(TimeSpan.FromMinutes(15));
        await FlushAsync();
        check(escapeWindow.IsAcknowledged && Windows().Length == 0 && clock.PendingTimers == 0,
            "Escape acknowledges and prevents further reminders");

        settings = settings with { AutoCloseNotificationSeconds = 0 };
        service.Enqueue(Event("manual-only"));
        await FlushAsync();
        clock.Advance(TimeSpan.FromHours(1));
        await FlushAsync();
        check(Windows().Length == 1 && clock.PendingTimers == 0, "Manual-only mode never starts a timeout");
        Windows().Single().Close();
        await FlushAsync();
        check(clock.PendingTimers == 0, "Closing in manual-only mode never schedules a repeat");

        settings = settings with { AutoCloseNotificationSeconds = 10, MaxReminderRepeats = 2, ReminderIntervalMinutes = 3 };
        service.Enqueue(Event("capped"));
        await FlushAsync();
        for (var repeat = 1; repeat <= 2; repeat++)
        {
            clock.Advance(TimeSpan.FromSeconds(10));
            await FlushAsync();
            clock.Advance(TimeSpan.FromSeconds(179));
            await FlushAsync();
            check(Windows().Length == 0, "Custom interval has no early reminder");
            clock.Advance(TimeSpan.FromSeconds(1));
            await FlushAsync();
            var hint = (TextBlock)Windows().Single().FindName("CloseHint");
            check(hint.Text.Contains($"第 {repeat} 次") && hint.Text.Contains("超时后不再提醒") == (repeat == 2),
                $"Repeat {repeat} shows the correct limit and next action");
        }
        clock.Advance(TimeSpan.FromSeconds(10));
        await FlushAsync();
        clock.Advance(TimeSpan.FromHours(1));
        await FlushAsync();
        check(Windows().Length == 0 && clock.PendingTimers == 0, "Two repeats exclude the initial display and stop at the limit");

        service.Enqueue(Event("reschedule"));
        await FlushAsync();
        clock.Advance(TimeSpan.FromSeconds(10));
        await FlushAsync();
        clock.Advance(TimeSpan.FromMinutes(1));
        settings = settings with { ReminderIntervalMinutes = 2 };
        service.ApplySettings();
        clock.Advance(TimeSpan.FromSeconds(59));
        await FlushAsync();
        service.Enqueue(Event("new-event"));
        await FlushAsync();
        var newer = Windows().Single();
        clock.Advance(TimeSpan.FromSeconds(1));
        await FlushAsync();
        check(Windows().Length == 1 && ReferenceEquals(Windows().Single(), newer), "Due reminder queues behind an already visible notification");
        Acknowledge(newer);
        await FlushAsync();
        check(EventId(Windows().Single()) == "事件 ID：reschedule", "Changed interval counts from timeout and preserves the initial queue");
        Windows().Single().Close();
        await FlushAsync();
        check(clock.PendingTimers == 0, "Manual close also stops an already repeated reminder");

        service.Enqueue(Event("cancel-repeat"));
        await FlushAsync();
        clock.Advance(TimeSpan.FromSeconds(10));
        await FlushAsync();
        clock.Advance(TimeSpan.FromMinutes(2));
        settings = settings with { EnableRepeatReminder = false };
        service.ApplySettings();
        await FlushAsync();
        check(Windows().Length == 0 && clock.PendingTimers == 0, "Repeat opt-out cancels a dispatched timer");
        service.Enqueue(Event("once"));
        await FlushAsync();
        check(EventId(Windows().Single()) == "事件 ID：once", "Repeat opt-out preserves first notifications");
        clock.Advance(TimeSpan.FromSeconds(10));
        await FlushAsync();
        check(Windows().Length == 0 && clock.PendingTimers == 0, "Disabled repeat has no pending timer");

        settings = settings with { EnableRepeatReminder = true, ReminderIntervalMinutes = 15 };
        service.Enqueue(Event("disabled-active"));
        service.Enqueue(Event("disabled-queued"));
        await FlushAsync();
        settings = settings with { EnableNotification = false };
        service.ApplySettings();
        settings = settings with { EnableNotification = true };
        service.ApplySettings();
        await FlushAsync();
        clock.Advance(TimeSpan.FromHours(1));
        await FlushAsync();
        check(Windows().Length == 0 && clock.PendingTimers == 0, "Disabling notifications drops active and queued unacknowledged reminders without replay");

        service.Enqueue(Event("disabled-timer"));
        await FlushAsync();
        clock.Advance(TimeSpan.FromSeconds(10));
        await FlushAsync();
        // 先让定时回调排入 Dispatcher，再禁用通知，覆盖已派发回调的取消边界。
        clock.Advance(TimeSpan.FromMinutes(15));
        settings = settings with { EnableNotification = false };
        service.ApplySettings();
        settings = settings with { EnableNotification = true };
        service.ApplySettings();
        clock.Advance(TimeSpan.FromMinutes(15));
        await FlushAsync();
        check(Windows().Length == 0 && clock.PendingTimers == 0, "Disabling notifications also cancels an already scheduled reminder timer");

        var preview = Event("same-post") with
        {
            Kind = "reset_scheduled",
            Raw = JsonSerializer.SerializeToElement(new { scheduleState = "pending", signalId = "same-signal" })
        };
        service.Enqueue(preview);
        await FlushAsync();
        service.UpdateSchedules(new RecordPage([Event("same-post")], 1, false));
        service.Enqueue(Event("same-post"));
        await FlushAsync();
        check(Windows().Single().Title == "全局重置已完成", "Completion supersedes a visible preview without waiting for manual close");
        Acknowledge(Windows().Single());
        await FlushAsync();

        service.Enqueue(Event("banked") with { ResetType = "banked" });
        await FlushAsync();
        clock.Advance(TimeSpan.FromSeconds(10));
        await FlushAsync();
        settings = settings with { NotifyBanked = false };
        service.ApplySettings();
        settings = settings with { NotifyBanked = true };
        service.ApplySettings();
        clock.Advance(TimeSpan.FromMinutes(15));
        await FlushAsync();
        check(Windows().Length == 0 && clock.PendingTimers == 0, "Disabling a category cancels its reminders without replay");

        service.Enqueue(Event("exit"));
        await FlushAsync();
        clock.Advance(TimeSpan.FromSeconds(10));
        await FlushAsync();
        check(clock.PendingTimers > 0, "Automatic close owns a pending reminder timer");
        service.Enqueue(Event("exit-active"));
        await FlushAsync();
        clock.Advance(TimeSpan.FromMinutes(15));
        service.Dispose();
        clock.Advance(TimeSpan.FromHours(1));
        await FlushAsync();
        check(Windows().Length == 0 && clock.PendingTimers == 0, "Disposal cancels pending reminders without reopening windows");
    }

    private static async Task VerifyDisplayFailureAsync(string directory, Action<bool, string> check)
    {
        var clock = new TestClock();
        var settings = new AppSettings { EnableSound = false, MaxReminderRepeats = 1 };
        await using var log = new LoggingService(Path.Combine(directory, "Logs"));
        var fail = true;
        void ShowWindow(NotificationWindow window)
        {
            if (fail)
            {
                throw new InvalidOperationException("模拟窗口显示失败");
            }
            window.Show();
        }

        using var service = new NotificationService(Dispatcher.CurrentDispatcher, () => settings, log, clock, ShowWindow);
        var item = Event("retry-after-failure");
        var page = new RecordPage([item], 1, false);
        service.Enqueue(item);
        await FlushAsync();
        check(Windows().Length == 0 && service.Describe(item).StartsWith("未提醒 · 弹窗失败"),
            "A failed window is never recorded as displayed");
        fail = false;
        service.UpdateSchedules(page);
        await FlushAsync();
        check(Windows().Length == 1 && service.Describe(item).StartsWith("已提醒"), "Next sync retries a failed delivery");
        clock.Advance(TimeSpan.FromSeconds(10));
        await FlushAsync();
        fail = true;
        clock.Advance(TimeSpan.FromMinutes(15));
        await FlushAsync();
        check(Windows().Length == 0 && service.Describe(item).Contains("弹窗失败"), "Failed repeat waits for a fresh sync without a retry loop");
        fail = false;
        service.UpdateSchedules(page);
        await FlushAsync();
        check(((TextBlock)Windows().Single().FindName("CloseHint")).Text.Contains("第 1 次"), "Failed repeat does not consume its only repeat slot");
        Windows().Single().Close();
        await FlushAsync();
    }

    private static async Task VerifyRecoveryAsync(string directory, Action<bool, string> check)
    {
        var clock = new TestClock();
        var settings = new AppSettings { EnableSound = false, EnableRepeatReminder = false };
        await using var log = new LoggingService(Path.Combine(directory, "Logs"));
        var start = clock.GetUtcNow().AddHours(2);
        var preview = Event("global-preview") with
        {
            Kind = "reset_scheduled",
            Raw = JsonSerializer.SerializeToElement(new
            {
                scheduleState = "pending", schedulePrecision = "date",
                scheduleWindow = new { startAt = start, endAt = start.AddDays(1) }
            })
        };
        var page = new RecordPage([preview, Event("historical")], 1, false);
        async Task<NotificationService> OpenAsync()
        {
            var service = new NotificationService(Dispatcher.CurrentDispatcher, () => settings, log, clock);
            await service.InitializeAsync(directory, message => throw new Exception(message),
                (message, error) => throw new Exception(message, error));
            return service;
        }

        using (var first = await OpenAsync())
        {
            first.UpdateSchedules(page);
            await FlushAsync();
            check(Windows().Length == 1 && first.Describe(preview).Contains("正在显示") &&
                first.Describe(page.Items[1]).Contains("历史完成"), "Existing pending preview is delivered independently of historical IDs");
            first.UpdateSchedules(page);
            check(Windows().Length == 1, "Second sync never duplicates a visible preview");
            first.Dispose();
            await first.FlushAsync();
        }
        using (var restored = await OpenAsync())
        {
            check(Windows().Length == 0, "Startup waits for a fresh page before replaying a preview");
            restored.UpdateSchedules(page);
            await FlushAsync();
            check(Windows().Length == 1, "An open unacknowledged preview is restored after restart");
            clock.Advance(TimeSpan.FromSeconds(10));
            await FlushAsync();
            check(restored.Describe(preview).Contains("提前 30"), "Advance timers are independent of timeout repeats");
            clock.Advance(start.AddMinutes(-30) - clock.GetUtcNow() - TimeSpan.FromSeconds(1));
            await FlushAsync();
            check(Windows().Length == 0, "No early 30-minute alert");
            clock.Advance(TimeSpan.FromSeconds(1));
            await FlushAsync();
            check(((TextBlock)Windows().Single().FindName("Heading")).Text.Contains("30 分钟"), "Date window uses its explicit start for the 30-minute reminder");
            clock.Advance(TimeSpan.FromSeconds(10));
            await FlushAsync();
            clock.Advance(start.AddMinutes(-10) - clock.GetUtcNow());
            await FlushAsync();
            check(((TextBlock)Windows().Single().FindName("Heading")).Text.Contains("10 分钟"), "Ten-minute advance alert fires once");
            Windows().Single().Close();
            await FlushAsync();
            restored.Dispose();
            await restored.FlushAsync();
        }
        using (var confirmed = await OpenAsync())
        {
            confirmed.UpdateSchedules(page);
            await FlushAsync();
            check(Windows().Length == 0 && clock.PendingTimers == 0 && confirmed.Describe(preview).Contains("已确认"),
                "Manual acknowledgement survives restart and cancels every remaining timer");
            settings = settings with { EnableRepeatReminder = true };
            confirmed.Enqueue(Event("waiting"));
            confirmed.Enqueue(Event("queued"));
            confirmed.Enqueue(Event("queued-next"));
            await FlushAsync();
            clock.Advance(TimeSpan.FromSeconds(10));
            await FlushAsync();
            check(EventId(Windows().Single()).EndsWith("queued"), "Second notification is visible when exiting");
            confirmed.Dispose();
            await confirmed.FlushAsync();
        }
        using var last = await OpenAsync();
        clock.Advance(TimeSpan.FromMinutes(3));
        last.UpdateSchedules(page);
        await FlushAsync();
        check(EventId(Windows().Single()).EndsWith("queued"), "Restart restores visible completion before remaining queue");
        Windows().Single().Close();
        await FlushAsync();
        check(EventId(Windows().Single()).EndsWith("queued-next"), "Queued notification survives restart");
        Windows().Single().Close();
        await FlushAsync();
        clock.Advance(TimeSpan.FromMinutes(12) - TimeSpan.FromSeconds(1));
        await FlushAsync();
        check(Windows().Length == 0, "Restart preserves the original timeout deadline");
        clock.Advance(TimeSpan.FromSeconds(1));
        await FlushAsync();
        check(EventId(Windows().Single()).EndsWith("waiting"), "Waiting completion repeats at original deadline");
        Windows().Single().Close();
        await FlushAsync();
        var expired = preview with { Id = "expired", EffectiveAt = clock.GetUtcNow().AddMinutes(-1),
            Raw = JsonSerializer.SerializeToElement(new { scheduleState = "pending" }) };
        var future = expired with { Id = "future", EffectiveAt = clock.GetUtcNow().AddMinutes(40) };
        settings = settings with { EnableRepeatReminder = false, Remind30MinutesBefore = false };
        last.UpdateSchedules(new RecordPage([expired, future], 1, false));
        await FlushAsync();
        check(last.Describe(expired).Contains("失效") && EventId(Windows().Single()).EndsWith("future"),
            "An expired pending schedule cannot block a valid future schedule");
        clock.Advance(TimeSpan.FromSeconds(10));
        await FlushAsync();
        clock.Advance(TimeSpan.FromMinutes(10));
        await FlushAsync();
        check(Windows().Length == 0 && last.Describe(future).Contains("提前 10"), "Disabling only the 30-minute lead leaves the ten-minute trigger");
        last.UpdateSchedules(new RecordPage([], 1, false));
        clock.Advance(TimeSpan.FromMinutes(25));
        await FlushAsync();
        check(Windows().Length == 0 && clock.PendingTimers == 0, "Withdrawing a preview cancels pending advance reminders");
        last.Dispose();
        await last.FlushAsync();
    }

    private static ResetEvent Event(string id)
        => new(id, "reset_completed", "global", null, null, null, JsonSerializer.SerializeToElement(new { id }));

    private static NotificationWindow[] Windows() => Application.Current.Windows.OfType<NotificationWindow>().ToArray();
    private static string EventId(NotificationWindow window)
    {
        var card = (EventCard)window.FindName("NoticeCard");
        return ((TextBox)card.FindName("EventId")).Text;
    }
    private static async Task FlushAsync() => await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

    private static void Acknowledge(NotificationWindow window)
    {
        Program.InvokeButton(Program.Descendants<Button>(window).Single());
    }
}
