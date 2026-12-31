using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Monitor.App;
using Monitor.Core;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/CodexRunwayMonitor;component/Resources/Theme.xaml") });
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var frame = new DispatcherFrame(); int result = 1;
        Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
        {
            try
            {
                await RunAsync(args.FirstOrDefault(a => !a.StartsWith("--")) ?? Path.GetFullPath("artifacts/ui-smoke"), args.Contains("--extended"), args.Contains("--startup-registry"));
                result = 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL " + ex);
            }
            finally
            {
                frame.Continue = false;
            }
        });
        Dispatcher.PushFrame(frame);
        return result;
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS " + message); }
    private static async Task Until(Func<bool> predicate) { using var ct = new CancellationTokenSource(5000); while (!predicate()) await Task.Delay(15, ct.Token); }
    internal static async Task Render(Window window, string path)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        var root = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        var image = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(root); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path); encoder.Save(file);
    }
    private static async Task RunAsync(string output, bool extended, bool startupRegistry)
    {
        Directory.CreateDirectory(output);
        var temp = Path.Combine(Path.GetTempPath(), "MonitorUiSmoke-" + Guid.NewGuid());
        string id = "smoke-baseline"; HttpStatusCode status = HttpStatusCode.OK;
        var client = new HttpClient(new Handler(() => new HttpResponseMessage(status)
        {
            Content = new StringContent($$"""
                {"ok":true,"data":{"page":1,"hasNext":false,"items":[
                {"id":"{{id}}","kind":"reset_completed","resetType":"global","effectiveAt":null,
                 "announcedAt":"2026-09-12T08:09:17.000Z","text":"测试来源说明：实际重置时间为空时，不使用公告时间代替。"}
                ]
                }
                }
                """)
        }));
        await using var controller = await AppController.CreateAsync(temp, client);
        try
        {
            await controller.SaveSettingsAsync(controller.Settings with { EnableSound = false, AutoCloseNotificationSeconds = 1 });
            var main = new MainWindow(controller);
            controller.Attach(main);
            main.Show();
            Check(main.FontSize == 14 && main.FontFamily.Source == "Microsoft YaHei UI", "Derived WPF window uses shared theme and typography");
            await controller.Monitor.StartAsync();
            await Until(() => controller.Monitor.Status.LastSuccess.HasValue);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(controller.ViewModel.State == "监控中" && controller.ViewModel.LatestTime == "实际重置时间未知", "Main window shows monitoring and honest unknown time");
            Check(!Application.Current.Windows.OfType<NotificationWindow>().Any(), "First successful event is silent");
            await Render(main, Path.Combine(output, "main.png"));
            var eventDetails = (StackPanel)main.FindName("EventDetails");
            Check(eventDetails.IsVisible && controller.ViewModel.LocalLastCheck?.Offset == controller.Monitor.Status.LastCheck?.ToLocalTime().Offset,
                "A completed record shows its details and local check time");
            var settings = new SettingsWindow(controller)
            {
                Owner = main
            };
            var settingsActions = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
            {
                try
                {
                    var interval = (TextBox)settings.FindName("Interval");
                    var save = (Button)settings.FindName("SaveButton");
                    var repeat = (CheckBox)settings.FindName("RepeatReminder");
                    var minutes = (TextBox)settings.FindName("ReminderInterval");
                    var repeats = (TextBox)settings.FindName("MaxRepeats");
                    var autoClose = (TextBox)settings.FindName("AutoClose");
                    Check(repeat.IsChecked == true && minutes.Text == "15" && repeats.Text == "3", "Repeat preferences load default values");
                    await Render(settings, Path.Combine(output, "reminder-settings.png"));
                    repeat.IsChecked = false;
                    Check(!minutes.IsEnabled && !repeats.IsEnabled, "Disabling repeat disables its input fields");
                    repeat.IsChecked = true;
                    autoClose.Text = "0";
                    Check(!repeat.IsEnabled && !minutes.IsEnabled, "Manual close disables repeat preferences");
                    autoClose.Text = "1";
                    interval.Text = "0";
                    InvokeButton(save);
                    await Until(() => ((TextBlock)settings.FindName("ErrorText")).Text.Contains("3–1440"));
                    Check(((TextBlock)settings.FindName("ErrorText")).Text.Contains("3–1440"), "Settings validation preserves invalid input and displays correction");
                    await Render(settings, Path.Combine(output, "settings-validation.png"));
                    settings.Width = settings.MinWidth;
                    settings.Height = settings.MinHeight;
                    await Render(settings, Path.Combine(output, "settings-minimum.png"));
                    Check(save.IsVisible && save.TranslatePoint(new Point(0, save.ActualHeight), settings).Y <= settings.ActualHeight,
                        "Settings actions stay in the minimum window after validation");
                    interval.Text = "7";
                    var errorText = (TextBlock)settings.FindName("ErrorText");
                    minutes.Text = "0";
                    InvokeButton(save);
                    await Until(() => errorText.Text.Contains("重复间隔"));
                    Check(controller.Settings.ReminderIntervalMinutes == 15, "Invalid interval does not modify active settings");
                    minutes.Text = "6";
                    repeats.Text = "100";
                    InvokeButton(save);
                    await Until(() => errorText.Text.Contains("最多重复次数"));
                    Check(controller.Settings.MaxReminderRepeats == 3, "Invalid repeat limit keeps the prior value");
                    repeats.Text = "2";
                    ((CheckBox)settings.FindName("SilentStart")).IsChecked = true;
                    ((CheckBox)settings.FindName("NotifyBanked")).IsChecked = false;
                    ((CheckBox)settings.FindName("Lead30")).IsChecked = false;
                    InvokeButton(save);
                    settingsActions.SetResult();
                }
                catch (Exception error)
                {
                    settingsActions.SetException(error);
                    settings.Close();
                }
            });
            var saved = settings.ShowDialog();
            await settingsActions.Task;
            Check(saved == true && controller.Settings.CheckIntervalMinutes == 7, "Valid settings persist and close the modal");
            Check(controller.Settings.SilentStart, "Saving settings checkbox enables silent startup");
            var savedSettings = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(await File.ReadAllTextAsync(Path.Combine(temp, "settings.json")))!;
            Check(savedSettings.EnableRepeatReminder && savedSettings.ReminderIntervalMinutes == 6 && savedSettings.MaxReminderRepeats == 2,
                "Custom reminder interval and count persist");
            Check(!savedSettings.Remind30MinutesBefore && savedSettings.Remind10MinutesBefore, "Advance reminder settings persist independently");
            Check(!savedSettings.NotifyBanked && savedSettings.NotifyGlobal && savedSettings.NotifyCombined &&
                savedSettings.NotifyScheduled && savedSettings.NotifyRollout, "Category preferences persist independently");
            await controller.Monitor.PauseAsync();
            id = "smoke-new";
            await controller.Monitor.CheckAsync();
            await Until(() => Application.Current.Windows.OfType<NotificationWindow>().Any());
            var notification = Application.Current.Windows.OfType<NotificationWindow>().Single();
            Check(notification.Topmost && notification.IsVisible, "New event opens visible topmost WPF notification");
            var bounds = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
            var dpi = VisualTreeHelper.GetDpi(notification);
            GetWindowRect(new System.Windows.Interop.WindowInteropHelper(notification).Handle, out var rectangle);
            var center = new Point((rectangle.Left + rectangle.Right) / 2.0, (rectangle.Top + rectangle.Bottom) / 2.0);
            Check(Math.Abs(center.X - (bounds.Left + bounds.Width / 2.0)) < 4 * dpi.DpiScaleX && Math.Abs(center.Y - (bounds.Top + bounds.Height / 2.0)) < 4 * dpi.DpiScaleY, "Notification is centered in primary screen work area");
            await Render(notification, Path.Combine(output, "notification.png"));
            await Until(() => !Application.Current.Windows.OfType<NotificationWindow>().Any());
            Check(true, "Notification automatically closes");
            await controller.Monitor.CheckAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(!Application.Current.Windows.OfType<NotificationWindow>().Any(), "Repeated event does not open another notification");
            Check(controller.ViewModel.LatestEvent!.ReminderStatus.Contains("等待重复"), "Main card reports pending repeat after timeout");
            InvokeButton(Descendants<Button>(main).Single(button => Equals(button.Content, "重新提醒")));
            await Until(() => Application.Current.Windows.OfType<NotificationWindow>().Any());
            Application.Current.Windows.OfType<NotificationWindow>().Single().Close();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(controller.ViewModel.LatestEvent.ReminderStatus.Contains("已确认"), "Manual replay can be confirmed on the main card");
            InvokeButton(Descendants<Button>(main).Single(button => Equals(button.Content, "测试弹窗")));
            await Until(() => Application.Current.Windows.OfType<NotificationWindow>().Any());
            var sample = Application.Current.Windows.OfType<NotificationWindow>().Single();
            Check(sample.Title == "测试弹窗", "Test button opens a local sample");
            sample.Close();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(controller.ViewModel.LatestEvent.ReminderStatus.Contains("已确认"), "Testing does not change the real acknowledgement");
            status = HttpStatusCode.BadGateway;
            await controller.Monitor.CheckAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(controller.ViewModel.HasError && controller.ViewModel.EventId == "smoke-new", "HTTP failure remains visible and preserves last valid event");
            main.Width = 640;
            main.Height = 520;
            await Render(main, Path.Combine(output, "main-narrow-error.png"));
            var details = (ScrollViewer)main.FindName("MonitorDetails");
            details.ScrollToEnd();
            await Render(main, Path.Combine(output, "main-narrow-event.png"));
            var checkButton = Descendants<Button>(main).Single(item => Equals(item.Content, "立即检查"));
            Check(eventDetails.IsVisible && checkButton.TranslatePoint(new Point(), main).Y >= 0 &&
                checkButton.TranslatePoint(new Point(0, checkButton.ActualHeight), main).Y <= details.TranslatePoint(new Point(), main).Y,
                "Checking stays available above the scrollable event after an error");
            main.Close();
            Check(!main.IsVisible && !controller.Exiting, "Main close hides to tray without stopping application");
            controller.ShowMain();
            Check(main.IsVisible, "Main window restores from tray action");
            await controller.DisposeAsync();
            Check(!main.IsVisible && !controller.Monitor.Status.Running, "Exit closes windows, stops monitor and disposes tray");
            await using var closeController = await AppController.CreateAsync(Path.Combine(temp, "close-test"), new HttpClient(new Handler(() => new HttpResponseMessage())));
            await closeController.SaveSettingsAsync(closeController.Settings with { MinimizeToTray = false });
            var closeWindow = new MainWindow(closeController);
            closeController.Attach(closeWindow, false);
            closeWindow.Show();
            closeWindow.Close();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(!closeWindow.IsVisible, "Title-bar close while paused and tray disabled completes without recursive close");
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelController = await AppController.CreateAsync(Path.Combine(temp, "cancel-test"), new HttpClient(new AsyncHandler(async ct =>
            {
                entered.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                    await released.Task;
                    throw;
                }

                return new HttpResponseMessage();
            })));
            await cancelController.Monitor.StartAsync();
            await entered.Task;
            var firstExit = cancelController.DisposeAsync().AsTask();
            var secondExit = cancelController.DisposeAsync().AsTask();
            var bothWait = !firstExit.IsCompleted && !secondExit.IsCompleted;
            released.SetResult();
            await Task.WhenAll(firstExit, secondExit);
            Check(bothWait, "Repeated disposal waits for the same in-flight cancellation and log flush");
            await using var silentController = await AppController.CreateAsync(Path.Combine(temp, "silent-start"), new HttpClient(new Handler(() => new HttpResponseMessage { Content = new StringContent("""{"ok":true,"data":{"page":1,"hasNext":false,"items":[]}}""") })));
            var silentSettings = new SettingsWindow(silentController);
            var silentOption = silentSettings.FindName("SilentStart") as CheckBox;
            Check(silentOption is not null, "Settings exposes silent startup option");
            var startupOption = (CheckBox)silentSettings.FindName("WindowsStartup");
            var optionsPanel = (StackPanel)startupOption.Parent;
            Check(optionsPanel.Children.IndexOf(silentOption!) + 1 == optionsPanel.Children.IndexOf(startupOption), "Silent startup appears immediately above Windows startup");
            silentSettings.Close();
            await silentController.SaveSettingsAsync(silentController.Settings with { SilentStart = true, AutoStartMonitoring = false });
            var savedSilent = await new JsonStore<AppSettings>(Path.Combine(temp, "silent-start", "settings.json"), () => new()).LoadAsync();
            Check(savedSilent.SilentStart, "Silent startup setting persists to JSON");
            var silentMain = new MainWindow(silentController);
            silentController.Attach(silentMain, false);
            await silentController.StartAsync();
            Check(!silentMain.IsVisible && silentController.Monitor.Status.Running, "Silent startup hides main window and starts monitoring even when auto-monitor is off");
            await Until(() => silentController.Monitor.Status.LastSuccess.HasValue);
            silentController.ShowMain();
            Check(silentMain.IsVisible, "Silent startup still allows opening main window from tray");
            await silentController.DisposeAsync();
            var legacy = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"AutoStartMonitoring\":false}")!;
            Check(!legacy.SilentStart, "Existing settings without SilentStart keep normal window startup");
            // 实际重置和公告分属两个时刻，避免界面误用公告时间。
            const string completed = """
                {"ok":true,"data":{"page":1,"hasNext":false,"items":[{"id":"smoke-completed","kind":"reset_completed","resetType":"global",
                "effectiveAt":"2026-09-12T08:00:00Z","announcedAt":"2026-09-12T08:09:17Z","text":"测试记录：已完成全局额度重置。"}]}}
                """;
            await using var normalController = await AppController.CreateAsync(Path.Combine(temp, "normal-start"),
                new HttpClient(new Handler(() => new HttpResponseMessage { Content = new StringContent(completed) })));
            await normalController.SaveSettingsAsync(legacy);
            var normalMain = new MainWindow(normalController);
            normalController.Attach(normalMain, false);
            await normalController.StartAsync();
            Check(normalMain.IsVisible && !normalController.Monitor.Status.Running, "Disabled silent startup preserves visible paused startup preference");
            await Render(normalMain, Path.Combine(output, "main-paused.png"));
            Check(((TextBlock)normalMain.FindName("EmptyEvent")).Text == "等待首次成功检查",
                "Paused startup with no event is waiting for its first check");
            await normalController.Monitor.StartAsync();
            await Until(() => normalController.ViewModel.LocalNextCheck.HasValue && normalController.ViewModel.HasEvent);
            await Render(normalMain, Path.Combine(output, "main-completed.png"));
            var resetTime = new DateTimeOffset(2026, 9, 12, 8, 0, 0, TimeSpan.Zero);
            Check(((TextBlock)((EventCard)normalMain.FindName("LatestCard")).FindName("TimeText")).Text == Display.Time(resetTime) &&
                normalController.ViewModel.Announcement == Display.Time(resetTime.AddMinutes(9).AddSeconds(17)),
                "The event time and the later announcement are distinct in the monitor");
            await normalController.DisposeAsync();
            await VerifyOperationDiagnosticsAsync(Path.Combine(temp, "operation-error"));
            await VerifyCheckCommandAsync(Path.Combine(temp, "command-test"));
            await VerifySettingsFailureAsync(Path.Combine(temp, "settings-failure"));
            await VerifyAsyncCommandErrorAsync();
            await VerifySettingsBusyAsync(Path.Combine(temp, "settings-busy"));
            await VerifyInitializationDiagnosticsAsync(Path.Combine(temp, "initialization-error"));
            await VerifyRecoveryFeedbackAsync(Path.Combine(temp, "recovery-feedback"));
            await NotificationReminderTests.RunAsync(Path.Combine(temp, "notification-reminder"), Path.Combine(output, "notification-reminder.png"), Check);
            await UsageSettingsTests.RunAsync();
            await VerifyStatisticsAsync(Path.Combine(temp, "statistics"), output);
            await VerifySignalsAsync(Path.Combine(temp, "signals"), output);
            await VerifyLegacyPreviewAsync(Path.Combine(temp, "legacy-preview"), output);
            if (extended)
                await ExtendedAsync(output, temp);
            if (startupRegistry)
                TestStartupRegistry(output);
            Console.WriteLine("WPF smoke tests completed; snapshots: " + output);
        }
        finally
        {
            await controller.DisposeAsync();
            if (Directory.Exists(temp))
                Directory.Delete(temp, true);
        }
    }
    private static async Task VerifyStatisticsAsync(string directory, string output)
    {
        var day = ResetStatistics.Beijing(DateTimeOffset.UtcNow).Date.AddDays(-1);
        string Stamp(int days, int hour, int minute = 0)
        {
            return new DateTimeOffset(day.AddDays(days).AddHours(hour).AddMinutes(minute), TimeSpan.FromHours(8))
                .UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ");
        }

        var pages = new System.Collections.Generic.Queue<string>();
        pages.Enqueue($$$"""
            {"ok":true,"data":{"page":1,"hasNext":true,"items":[
              {"id":"manual:1","kind":"reset_completed","resetType":"global","effectiveAt":"{{{Stamp(0,7,32)}}}","relatedRecordIds":["a"]},
              {"id":"2","kind":"reset_completed","resetType":"banked","effectiveAt":null,"announcedAt":"{{{Stamp(-3,12)}}}"},
              {"id":"3","kind":"reset_completed","resetType":"global","effectiveAt":null,"announcedAt":"{{{Stamp(-5,8)}}}"},
              {"id":"4","kind":"reset_completed","resetType":"global_and_banked","effectiveAt":"{{{Stamp(-14,9)}}}"}
            ]}}
            """);
        pages.Enqueue($$$"""
            {"ok":true,"data":{"page":2,"hasNext":false,"items":[
              {"id":"5","kind":"reset_completed","resetType":"global","effectiveAt":"{{{Stamp(-20,11)}}}"},
              {"id":"6","kind":"reset_completed","resetType":"global","effectiveAt":"{{{Stamp(-43,8)}}}","text":"跨月滚动测试记录。\n第一段说明。\n第二段说明。\n第三段说明。\n已完成重置。"},
              {"id":"7","kind":"reset_completed","resetType":"global_and_banked","effectiveAt":"{{{Stamp(-50,10)}}}"},
              {"id":"boundary","kind":"reset_completed","resetType":"banked","effectiveAt":null,"announcedAt":"{{{Stamp(-88,0)}}}"},
              {"id":"outside","kind":"reset_completed","resetType":"global","effectiveAt":"{{{Stamp(-89,23,59)}}}"}
            ]}}
            """);
        pages.Enqueue($$$"""
            {"ok":true,"data":{"page":1,"hasNext":false,"items":[
              {"id":"a","kind":"reset_scheduled","resetType":"global","scheduleState":"fulfilled","effectiveAt":"{{{Stamp(0,8)}}}",
               "announcedAt":"{{{Stamp(-1,21,3)}}}","completedAt":"{{{Stamp(0,8,57)}}}","author":{"displayName":"示例发布者"},
               "source":{"handle":"example","url":"https://x.com/example/status/12345"},
               "text":"The reset is scheduled for tomorrow.","translatedText":"我们计划明天进行一次额度重置。"},
              {"id":"b","signalId":"upcoming","kind":"reset_scheduled","resetType":"global","scheduleState":"pending","effectiveAt":"{{{Stamp(0,16)}}}",
               "announcedAt":"{{{Stamp(0,8,58)}}}","schedulePrecision":"date","scheduleWindow":{"startAt":"{{{Stamp(0,16)}}}","endAt":"{{{Stamp(1,16)}}}"},
               "text":"We will reset again tomorrow.","translatedText":"我们明天会再重置一次。","author":{"displayName":"示例发布者"},
               "source":{"handle":"example","url":"https://x.com/example/status/67890"}}
            ]}}
            """);
        var initialPages = pages.ToArray();
        using var client = new HttpClient(new Handler(() => pages.Count > 0
            ? new HttpResponseMessage { Content = new StringContent(pages.Dequeue()) }
            : new HttpResponseMessage(HttpStatusCode.BadGateway)));
        await using var controller = await AppController.CreateAsync(directory, client);
        var window = new StatisticsWindow(controller);
        var model = (StatisticsViewModel)window.DataContext;
        window.Show();
        await Until(() => !model.IsBusy);
        Check(model.Data is { ResetCount: 6, CardCount: 4, ReferenceResetCount: 1, ReferenceCardCount: 2 } && model.Days.Length == 42 &&
            model.SelectedDay is { HasReset: true, HasSchedule: true } && controller.Monitor.Status.Latest is null,
            "Statistics collects paged records without changing monitoring state");
        Check(model.LastCard.Contains("参考时间") && !model.LastReset.Contains("参考时间") &&
            model.MinimumLabel.Contains("参考") && !model.MaximumLabel.Contains("参考"),
            "Only metrics that use an announcement time display the reference label");
        var timeline = model.Details;
        var reference = timeline.Single(detail => detail.Post.Item.Id == "2");
        Check(reference.Status == "已确认发卡" && reference.Timing.Contains("参考时间 12:00:00") &&
            reference.Timing.Contains("实际时间未知"), "A completed card announcement is counted without claiming an actual receipt time");
        Check(timeline.Length == 10 && timeline[^1].Date == model.Data!.Start && timeline[^1].Post.Item.Id == "boundary" &&
            timeline.Select(item => item.Date).SequenceEqual(timeline.Select(item => item.Date).OrderDescending()),
            "Timeline spans the inclusive 90-day window, including undated completions by announcement date");
        Check(model.Details[0].IsRelated && model.Details[0].Post.HasOriginal &&
            model.Details[0].Timing.Contains("08:57") && model.Details[1].Timing.Contains("16:00"),
            "Day detail shows verified time, linked original and Beijing schedule window");
        await Render(window, Path.Combine(output, "statistics.png"));
        var scroll = (ScrollViewer)window.FindName("DetailsScroll");
        var list = (ItemsControl)window.FindName("DetailsList");
        var calendar = (ListBox)window.FindName("CalendarDays");
        await VerifyStatisticsLayoutAsync(window, model, scroll, list, calendar);
        var original = Descendants<Expander>(list).First(expander => expander.IsVisible);
        original.IsExpanded = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        model.LastCardCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var target = (FrameworkElement)list.ItemContainerGenerator.ContainerFromItem(reference);
        Check(model.SelectedDay!.HasCard && model.SelectedDay.Hint.Contains("发卡 1 次") && model.SelectedDay.Hint.Contains("含参考时间") &&
            model.SelectedDay.Date == reference.Date && model.Details == timeline && reference.IsSelectedDate &&
            Math.Abs(target.TranslatePoint(new Point(), scroll).Y) < 2 && scroll.VerticalOffset > 0,
            "Last reference card aligns to the correct date after expanding an earlier post");

        var offset = scroll.VerticalOffset;
        model.PreviousCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(model.NextCommand.CanExecute(null) && scroll.VerticalOffset == offset && model.SelectedDay is null,
            "Switching months alone keeps the reading position");
        model.TodayCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(model.SelectedDay!.IsToday && model.SelectedDay.Entries.Length == 0 && model.Details == timeline &&
            model.TimelineSummary.Contains("暂无记录") && scroll.VerticalOffset == offset && !timeline.Any(detail => detail.IsSelectedDate),
            "An empty day keeps all records and the reading position and explains the missing match");

        model.LastCardCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        scroll.ScrollToTop();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(model.SelectedDay?.Date == timeline[0].Date && calendar.SelectedItem == model.SelectedDay &&
            timeline[0].IsSelectedDate && timeline[1].IsSelectedDate && !reference.IsSelectedDate,
            "Scrolling back to the top selects the newest date and highlights all its entries");
        if (model.Days.All(d => !d.InMonth || d.Date != reference.Date))
        {
            model.PreviousCommand.Execute(null);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
        var correctDay = model.Days.Single(d => d.Date == reference.Date);
        calendar.SetCurrentValue(ListBox.SelectedItemProperty, correctDay);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(model.SelectedDay == correctDay && scroll.VerticalOffset == offset && Math.Abs(target.TranslatePoint(new Point(), scroll).Y) < 2 &&
            original.IsExpanded && model.Details == timeline && list.Items.Count == timeline.Length,
            "Selecting a calendar cell scrolls to its record and preserves the entire expanded timeline");
        await Render(window, Path.Combine(output, "statistics-jump.png"));

        // 上条记录只露出一小截时应切换到面积最大的记录，日历联动不能反向拉动列表。
        var earlier = timeline.Single(detail => detail.Post.Item.Id == "6");
        var earlierCard = (FrameworkElement)list.ItemContainerGenerator.ContainerFromItem(earlier);
        var cardTop = earlierCard.TranslatePoint(new Point(), list).Y;
        var readingOffset = cardTop - 8;
        scroll.ScrollToVerticalOffset(readingOffset);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(model.SelectedDay is { InMonth: true } selected && selected.Date == earlier.Date &&
            calendar.SelectedItem == selected && model.Month == earlier.Date.ToString("yyyy 年 M 月") &&
            earlier.IsSelectedDate && Math.Abs(scroll.VerticalOffset - readingOffset) < 2 && original.IsExpanded &&
            model.Details == timeline, "A sliver of the previous record does not block selection of the largest record across months");
        var sameMonth = model.Days;
        scroll.ScrollToVerticalOffset(readingOffset + 10);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(model.Days == sameMonth && Math.Abs(scroll.VerticalOffset - readingOffset - 10) < 2,
            "Reading within a card keeps the calendar and the exact scroll position");
        scroll.ScrollToBottom();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(earlier.IsSelectedDate && calendar.SelectedItem == model.SelectedDay && !timeline[^1].IsSelectedDate,
            "The largest visible card still determines the date at the end of the list");

        // 缩小可视区后，同样滚到底部，面积最大的记录变成最后一条。
        scroll.Height = 160;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        scroll.ScrollToBottom();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(model.SelectedDay?.Date == timeline[^1].Date && calendar.SelectedItem == model.SelectedDay &&
            timeline[^1].IsSelectedDate, "The oldest date is selected when its card occupies most of the viewport");

        // 让相邻两条记录各占一半，分别从两侧滚到分界位置。
        var split = cardTop - scroll.ViewportHeight / 2;
        var preceding = timeline.Single(detail => detail.Post.Item.Id == "5");
        scroll.ScrollToVerticalOffset(split + 2);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(earlier.IsSelectedDate, "The lower card wins as soon as it occupies more visible space");
        scroll.ScrollToVerticalOffset(split);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(earlier.IsSelectedDate, "An equal split keeps the selected lower card");
        scroll.ScrollToVerticalOffset(split - 2);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(preceding.IsSelectedDate, "The upper card wins as soon as it occupies more visible space");
        scroll.ScrollToVerticalOffset(split);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(preceding.IsSelectedDate, "An equal split also keeps the selected upper card");
        // 先回到跨月记录，再让发卡记录独占大部分可视区，避免同时完整显示多条等高记录。
        scroll.ScrollToVerticalOffset(cardTop + 25);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(earlier.IsSelectedDate && calendar.SelectedItem == model.SelectedDay,
            "The calendar follows the record when scrolling inside the longer card");
        scroll.ScrollToVerticalOffset(offset);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(model.SelectedDay?.Date == reference.Date && calendar.SelectedItem == model.SelectedDay &&
            reference.IsSelectedDate, "Scrolling up restores the corresponding more recent month and day");
        scroll.ClearValue(FrameworkElement.HeightProperty);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        while (model.Days.All(d => !d.InMonth || d.Date != timeline[^2].Date) && model.PreviousCommand.CanExecute(null))
        {
            model.PreviousCommand.Execute(null);
        }
        calendar.SetCurrentValue(ListBox.SelectedItemProperty, model.Days.Single(d => d.Date == timeline[^2].Date));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(timeline[^2].IsSelectedDate && !timeline[^1].IsSelectedDate && Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 2,
            "Calendar navigation near the bottom retains the explicitly chosen date");
        while (model.Days.All(d => !d.InMonth || d.Date != timeline[^1].Date) && model.PreviousCommand.CanExecute(null))
        {
            model.PreviousCommand.Execute(null);
        }
        calendar.SetCurrentValue(ListBox.SelectedItemProperty, model.Days.Single(d => d.Date == timeline[^1].Date));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(timeline[^1].IsSelectedDate && Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 2,
            "The earliest record remains visible when its top cannot reach the top of the viewport");

        model.LastResetCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(model.Details == timeline && scroll.VerticalOffset == 0 && timeline[0].IsSelectedDate && timeline[1].IsSelectedDate &&
            timeline.Count(detail => detail.IsSelectedDate) == 2 && original.IsExpanded,
            "Same-day entries are highlighted together with the first completion at the top");
        original.IsExpanded = false;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        await Render(window, Path.Combine(output, "statistics-small.png"));
        await VerifyStatisticsRefreshAsync(model, scroll, list, calendar, pages, initialPages, Stamp(1, 0));
        var previous = model.Data;
        var previousOffset = scroll.VerticalOffset;
        var previousSelection = model.SelectedDay;
        model.RefreshCommand.Execute(null);
        await Until(() => model.HasError);
        Check(model.Data == previous && model.Status.Contains("保留"), "Refresh failure keeps the last complete statistics");
        Check(scroll.VerticalOffset == previousOffset && previousOffset > 0 && model.SelectedDay == previousSelection &&
            Descendants<Expander>(list).Count(item => item.IsExpanded) == 2,
            "Refresh failure keeps the reading position, selection and expanded originals");
        window.Close();
        var cached = new StatisticsWindow(controller);
        cached.Show();
        Check(cached.DataContext is StatisticsViewModel { IsBusy: false, HasError: false } reused && reused.Data == previous,
            "Reopening statistics reuses the completed snapshot");
        cached.Close();

        var completed = """
            {"ok":true,"data":{"page":1,"hasNext":false,"items":[
              {"id":"manual","kind":"reset_completed","resetType":"global","effectiveAt":"2001-01-01T00:00:00Z"}
            ]}}
            """;
        var requests = 0;
        using var partialClient = new HttpClient(new Handler(() => ++requests == 1
            ? new HttpResponseMessage { Content = new StringContent(completed) }
            : new HttpResponseMessage(HttpStatusCode.BadGateway)));
        await using var partialController = await AppController.CreateAsync(Path.Combine(directory, "partial"), partialClient);
        var partial = new StatisticsWindow(partialController);
        partial.Show();
        var partialModel = (StatisticsViewModel)partial.DataContext;
        await Until(() => partialModel.HasError);
        Check(partialModel.Data?.LastReset?.Year == 2001 && partialModel.IsEmpty && partialModel.Status.Contains("预告暂不可用"),
            "An unavailable schedule feed still allows a complete count of actual resets");
        partial.Close();

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var slowClient = new HttpClient(new AsyncHandler(async token =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage();
        }));
        await using var slowController = await AppController.CreateAsync(Path.Combine(directory, "slow"), slowClient);
        var closing = new StatisticsWindow(slowController);
        closing.Show();
        var loading = (StatisticsViewModel)closing.DataContext;
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        closing.Close();
        await Until(() => !loading.IsBusy);
        Check(loading.Data is null && !loading.RefreshCommand.CanExecute(null), "Closing statistics cancels the in-flight page without showing zero counts");
    }

    private static async Task VerifyStatisticsRefreshAsync(StatisticsViewModel model, ScrollViewer scroll, ItemsControl list,
        ListBox calendar, System.Collections.Generic.Queue<string> pages, string[] initialPages, string newRecordTime)
    {
        Expander OriginalAt(int index)
        {
            var card = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(index);
            return Descendants<Expander>(card).Single(item => item.IsVisible);
        }

        // 完成记录借用了另一张预告卡片的帖子，展开状态必须按记录独立保留。
        OriginalAt(0).SetCurrentValue(Expander.IsExpandedProperty, true);
        OriginalAt(1).SetCurrentValue(Expander.IsExpandedProperty, true);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var post = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(2);
        var offset = post.TranslatePoint(new Point(), list).Y + 23;
        scroll.ScrollToVerticalOffset(offset);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var date = model.Details[2].Date;
        model.TodayCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(model.SelectedDay!.IsToday && model.SelectedDay.Date != date && scroll.VerticalOffset == offset,
            "An empty date leaves the post partially scrolled before refresh");

        foreach (var page in initialPages)
        {
            pages.Enqueue(page);
        }
        var before = model.Data;
        model.RefreshCommand.Execute(null);
        await Until(() => !model.IsBusy);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(!model.HasError && before != model.Data && scroll.VerticalOffset == offset &&
            model.SelectedDay?.Date == date && calendar.SelectedItem == model.SelectedDay,
            "An unchanged refresh keeps the exact offset and selects the most visible record");
        Check(OriginalAt(0).IsExpanded && OriginalAt(1).IsExpanded && !OriginalAt(2).IsExpanded,
            "Refresh preserves independent originals even when a completion and schedule share a post");

        // 在阅读位置上方插入记录，原预告更换来源帖子但保持同一信号。
        var updated = JsonNode.Parse(initialPages[0])!;
        updated["data"]!["items"]!.AsArray().Insert(0, new JsonObject
        {
            ["id"] = "newer",
            ["kind"] = "reset_completed",
            ["resetType"] = "global",
            ["effectiveAt"] = newRecordTime
        });
        pages.Enqueue(updated.ToJsonString());
        pages.Enqueue(initialPages[1]);
        pages.Enqueue(initialPages[2].Replace("\"id\":\"b\"", "\"id\":\"replacement\""));
        model.RefreshCommand.Execute(null);
        await Until(() => !model.IsBusy);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var moved = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(3);
        Check(!model.HasError && model.Details.Length == 11 && model.Details[0].Post.Item.Id == "newer" &&
            model.Details[3].IsSelectedDate && model.SelectedDay?.Date == date && scroll.VerticalOffset > offset &&
            Math.Abs(moved.TranslatePoint(new Point(), list).Y - scroll.VerticalOffset + 23) < 1,
            "A new record above the viewport keeps the same post and intra-card reading position");
        Check(model.Details[2].Post.Item.Id == "replacement" &&
            OriginalAt(1).IsExpanded && OriginalAt(2).IsExpanded && !OriginalAt(3).IsExpanded,
            "Expanded originals follow their records when indexes and source post IDs change");

        // 在顶部刷新保持置顶，即使首条记录已经变化。
        scroll.ScrollToTop();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        foreach (var page in initialPages)
        {
            pages.Enqueue(page);
        }
        model.RefreshCommand.Execute(null);
        await Until(() => !model.IsBusy);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(!model.HasError && model.Details.Length == 10 && scroll.VerticalOffset == 0 &&
            model.Details[0].IsSelectedDate && OriginalAt(0).IsExpanded && OriginalAt(1).IsExpanded,
            "Refreshing at the top keeps the latest post visible and restores both originals");

        // 末尾多条记录移出统计范围时，原偏移会超出新列表，用新的底部位置重新计算日历。
        scroll.ScrollToBottom();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var oldEnd = scroll.VerticalOffset;
        var oldDate = model.SelectedDay!.Date;
        pages.Enqueue(initialPages[0]);
        pages.Enqueue("""{"ok":true,"data":{"page":2,"hasNext":false,"items":[]}}""");
        pages.Enqueue(initialPages[2]);
        model.RefreshCommand.Execute(null);
        await Until(() => !model.IsBusy);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(!model.HasError && model.Details.Length == 6 && model.SelectedDay?.Date != oldDate &&
            model.Details.Any(detail => detail.IsSelectedDate) && calendar.SelectedItem == model.SelectedDay &&
            scroll.VerticalOffset == scroll.ScrollableHeight && scroll.VerticalOffset < oldEnd,
            "A shorter refresh clamps the offset and selects a remaining visible date");
    }

    private static async Task VerifyStatisticsLayoutAsync(StatisticsWindow window, StatisticsViewModel model,
        ScrollViewer scroll, ItemsControl list, ListBox calendar)
    {
        var timeline = model.Details;
        var upper = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(1);
        var lower = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(2);
        var original = Descendants<Expander>(upper).Single(expander => expander.IsVisible);
        var height = window.Height;
        var width = window.Width;

        // 让下条记录略多于半屏。展开上条原文后，两条记录的可见面积应反转，滚动位置不变。
        var offset = lower.TranslatePoint(new Point(), list).Y - Math.Floor(scroll.ViewportHeight / 2) + 6;
        scroll.ScrollToVerticalOffset(offset);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(timeline[1].Date != timeline[2].Date && timeline[2].IsSelectedDate && !timeline[1].IsSelectedDate,
            "The lower post initially occupies more than half the viewport");
        original.IsExpanded = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(timeline[1].IsSelectedDate && calendar.SelectedItem == model.SelectedDay &&
            Math.Abs(scroll.VerticalOffset - offset) < 1 && original.IsExpanded,
            "Expanding the original selects the larger upper post without scrolling");
        original.IsExpanded = false;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(timeline[2].IsSelectedDate && calendar.SelectedItem == model.SelectedDay &&
            Math.Abs(scroll.VerticalOffset - offset) < 1,
            "Collapsing the original restores the larger lower post without scrolling");

        window.Height = window.MinHeight;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(timeline[1].IsSelectedDate && Math.Abs(scroll.VerticalOffset - offset) < 1,
            "Reducing the window height updates the visible date at the same offset");
        window.Height = height;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(timeline[2].IsSelectedDate && Math.Abs(scroll.VerticalOffset - offset) < 1,
            "Restoring the window height reselects the larger lower post");

        scroll.ScrollToTop();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        model.TodayCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.Width = window.MinWidth;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(timeline[0].IsSelectedDate && calendar.SelectedItem == model.SelectedDay &&
            scroll.VerticalOffset == 0 && model.Details == timeline,
            "Width-only resizing synchronizes the calendar without rebuilding the timeline");
        window.Width = width;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static async Task VerifyLegacyPreviewAsync(string directory, string output)
    {
        Directory.CreateDirectory(directory);
        var start = DateTime.UtcNow.AddHours(2);
        var response = $$"""
            {"ok":true,"data":{"page":1,"hasNext":false,"items":[
              {"id":"preview","signalId":"global","kind":"reset_scheduled","resetType":"global","scheduleState":"pending",
               "effectiveAt":null,"announcedAt":"{{DateTime.UtcNow.AddHours(-1):O}}","schedulePrecision":"date",
               "scheduleWindow":{"startAt":"{{start:O}}","endAt":"{{start.AddDays(1):O}}"},"translatedText":"全局重置预告（测试数据）"},
              {"id":"old","kind":"reset_completed","resetType":"global","effectiveAt":null,"announcedAt":null}
            ]}
            }
            """;
        // 模拟旧客户端已保存检测结果，但没有任何弹窗投递记录。
        await File.WriteAllTextAsync(Path.Combine(directory, "events.json"),
            """{"ProcessedIds":["old"],"ProcessedSignals":["scheduled:signal:global","scheduled:id:preview","completed:id:old"]}""");
        await File.WriteAllTextAsync(Path.Combine(directory, "settings.json"),
            """{"EnableSound":false,"EnableUsageReporting":false,"AutoCloseNotificationSeconds":0}""");
        for (var run = 0; run < 2; run++)
        {
            using var client = new HttpClient(new Handler(() => new HttpResponseMessage { Content = new StringContent(response) }));
            await using var controller = await AppController.CreateAsync(directory, client);
            var window = new MainWindow(controller);
            controller.Attach(window, false);
            window.Show();
            await controller.Monitor.CheckAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(controller.Monitor.Status.LastSuccess.HasValue, "Legacy page sync " + controller.Monitor.Status.Message);
            var preview = controller.ViewModel.Upcoming.Single();
            if (run == 0)
            {
                var popup = Application.Current.Windows.OfType<NotificationWindow>().Single();
                Check(popup.Title == "全局重置 · 预告" && preview.ReminderStatus.Contains("正在显示"),
                    "Legacy processed signal still delivers a pending global reset through the real controller");
                await Render(window, Path.Combine(output, "legacy-preview.png"));
                popup.Close();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
            Check(!Application.Current.Windows.OfType<NotificationWindow>().Any() && preview.ReminderStatus.Contains("已确认"),
                $"Global preview confirmation remains effective on run {run + 1}");
        }
    }

    private static async Task VerifySignalsAsync(string directory, string output)
    {
        const string page = """
            {"ok":true,"data":{"page":1,"hasNext":true,"items":[
              {"id":"scheduled","kind":"reset_scheduled","resetType":"global","scheduleState":"pending",
               "effectiveAt":"2026-09-15T01:00:00Z","announcedAt":"2026-09-15T00:00:00Z",
               "text":"Scheduled reset.","translatedText":"预计一小时后进行全局重置。","scope":{"plans":["all"],"windows":["unknown"]}},
              {"id":"card","kind":"reset_completed","resetType":"banked","effectiveAt":"2026-09-14T22:00:00Z",
               "announcedAt":"2026-09-14T22:01:00Z","text":"A banked reset is now available.",
               "translatedText":"本次发放一张重置卡，可在需要时使用。","confidence":0.96,
               "scope":{"plans":["plus","pro","business"],"windows":["five_hour","weekly"]},
               "source":{"origin":"x","handle":"example","url":"https://x.com/example/status/12345"}}
            ]}}
            """;
        var response = page;
        using var client = new HttpClient(new Handler(() => new HttpResponseMessage { Content = new StringContent(response) }));
        await using var controller = await AppController.CreateAsync(directory, client);
        await controller.Monitor.CheckAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var model = controller.ViewModel;
        var card = model.LatestEvent!;
        Check(card.Title == "重置卡已发放" && card.HasSource && card.HasOriginal && card.Summary.Contains("重置卡") &&
            card.Scope.Contains("Plus") && card.Scope.Contains("5 小时") && card.Scope.Contains("每周"), "Banked reset shows translation, original, source and scope");
        var invalid = card.Item with
        {
            Raw = System.Text.Json.JsonSerializer.SerializeToElement(new { source = new { url = "file:///C:/test.exe" } })
        };
        Check(!new EventViewModel(invalid).OpenSourceCommand.CanExecute(null), "Local or untrusted source URLs cannot launch");
        var clock = new TestClock();
        var schedule = new EventViewModel(model.Upcoming.Single().Item, clock);
        Check(schedule.Countdown.Contains("01:00:00"), "Schedule countdown uses the expected time");
        var popup = new NotificationWindow(schedule.Item, 0, Console.WriteLine, clock);
        popup.Show();
        await Render(popup, Path.Combine(output, "schedule.png"));
        popup.Close();
        clock.Advance(TimeSpan.FromHours(1));
        schedule.UpdateCountdown();
        Check(schedule.Countdown.Contains("等待确认") && !schedule.Title.Contains("已完成"), "A due schedule never confirms itself");
        var windowed = new EventViewModel(schedule.Item with
        {
            Raw = System.Text.Json.JsonSerializer.SerializeToElement(new
            {
                scheduleState = "pending",
                schedulePrecision = "date",
                scheduleWindow = new { startAt = "2026-09-15T00:00:00Z", endAt = "2026-09-15T23:59:59Z" }
            })
        }, clock);
        Check(windowed.TimeText.Contains(" 至 ") && windowed.Countdown.Contains("进入预计时段"), "Date-only schedules retain the entire window");
        var rolling = new EventViewModel(schedule.Item with
        {
            Raw = System.Text.Json.JsonSerializer.SerializeToElement(new
            {
                scheduleState = "pending", rolloutAnnouncedAt = "2026-09-15T01:00:00Z"
            })
        }, clock);
        Check(rolling.Title.Contains("正在发放") && rolling.Countdown.Contains("等待完成确认"), "Rollout is announced separately from completion");
        var banked = new NotificationWindow(card.Item, 0, Console.WriteLine);
        banked.Show();
        await Render(banked, Path.Combine(output, "banked.png"));
        banked.Close();
        var history = new HistoryWindow(controller);
        history.Show();
        await Render(history, Path.Combine(output, "history.png"));
        var viewModel = (HistoryViewModel)history.DataContext;
        Check(viewModel.Items.Length == 2 && viewModel.NextCommand.CanExecute(null), "History opens from the cached snapshot");
        response = """
            {"ok":true,"data":{"page":2,"hasNext":false,"items":[
              {"id":"old","kind":"reset_completed","resetType":"global_and_banked","effectiveAt":null}]}}
            """;
        await viewModel.NextCommand.ExecuteAsync();
        Check(viewModel.Items.Single().Title == "全局重置＋重置卡已完成" && model.LatestEvent?.Item.Id == "card" &&
            !viewModel.NextCommand.CanExecute(null), "Older combined reset does not replace latest or retrigger notifications");
        response = page;
        await viewModel.PreviousCommand.ExecuteAsync();
        Check(viewModel.Items.Length == 2 && !viewModel.PreviousCommand.CanExecute(null), "History returns to page one");
        history.Close();
    }

    private sealed class Handler(Func<HttpResponseMessage> response) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(response()); }
    private sealed class AsyncHandler(Func<CancellationToken, Task<HttpResponseMessage>> response) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => response(ct); }

    private static async Task VerifyOperationDiagnosticsAsync(string directory)
    {
        var controller = await AppController.CreateAsync(directory, new HttpClient(new Handler(() => new HttpResponseMessage())));
        try
        {
            await controller.RunAsync(() => throw new IOException("测试操作故障", new InvalidOperationException("测试内部原因")));
            Check(controller.ViewModel.Feedback.Contains("操作失败"), "Operation failure remains visible in the main view model");
        }
        finally
        {
            await controller.DisposeAsync();
        }
        var log = await File.ReadAllTextAsync(Directory.GetFiles(directory, "error.log", SearchOption.AllDirectories).Single());
        Check(log.Contains("测试操作故障") && log.Contains("测试内部原因") && log.Contains("RunAsync"), "Operation error log retains the cause and stack");
    }

    private static async Task VerifyCheckCommandAsync(string directory)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        using var client = new HttpClient(new AsyncHandler(async ct =>
        {
            Interlocked.Increment(ref calls);
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return new HttpResponseMessage { Content = new StringContent("""{"ok":true,"data":{"page":1,"hasNext":false,"items":[]}}""") };
        }));
        await using var controller = await AppController.CreateAsync(directory, client);
        var main = new MainWindow(controller);
        controller.Attach(main, false);
        main.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        try
        {
            var button = Descendants<Button>(main).Single(item => Equals(item.Content, "立即检查"));
            Check(button.Command is not null, "Main check action is available through a bound command");
            var command = button.Command!;
            command.Execute(null);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            command.Execute(null);
            Check(calls == 1 && !command.CanExecute(null), "Busy command rejects duplicate checks");
            release.TrySetResult();
            await Until(() => controller.Monitor.Status.LastSuccess.HasValue && command.CanExecute(null));
            Check(calls == 1, "Check command becomes available again after completion");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(((TextBlock)main.FindName("EmptyEvent")).Text == "暂无完成记录" && !((StackPanel)main.FindName("EventDetails")).IsVisible,
                "A successful empty response differs from waiting for a first check and hides empty metadata");
        }
        finally
        {
            release.TrySetResult();
        }
    }

    private static async Task VerifySettingsFailureAsync(string directory)
    {
        await using var controller = await AppController.CreateAsync(directory, new HttpClient(new Handler(() => new HttpResponseMessage())));
        var window = new SettingsWindow(controller);
        window.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var save = (Button)window.FindName("SaveButton");
        try
        {
            Check(save.Command is not null, "Settings save is available through a bound command");
            var fields = new[]
            {
                ("Interval", "1441", "3–1440"),
                ("TimeoutSeconds", "121", "5–120"),
                ("AutoClose", "3601", "0–3600")
            };
            foreach (var (name, invalid, range) in fields)
            {
                var field = (TextBox)window.FindName(name);
                var previous = field.Text;
                field.Text = invalid;
                InvokeButton(save);
                await Until(() => ((TextBlock)window.FindName("ErrorText")).Text.Contains(range));
                Check(field.IsKeyboardFocused && field.Text == invalid, "Invalid " + name + " is retained and focused");
                field.Text = previous;
            }

            var settingsPath = Path.Combine(directory, "settings.json");
            var preserved = settingsPath + ".preserved";
            File.Move(settingsPath, preserved);
            Directory.CreateDirectory(settingsPath);
            try
            {
                ((TextBox)window.FindName("Interval")).Text = "9";
                InvokeButton(save);
                await Until(() => ((TextBlock)window.FindName("ErrorText")).Text.Contains("保存失败"));
                Check(window.IsVisible && controller.Settings.CheckIntervalMinutes == 5 && ((TextBox)window.FindName("Interval")).Text == "9" && save.IsEnabled, "Failed settings save retains input and prior settings and allows retry");
            }
            finally
            {
                Directory.Delete(settingsPath);
                File.Move(preserved, settingsPath);
            }
        }
        finally
        {
            window.Close();
        }
    }

    internal static void InvokeButton(Button button)
    {
        var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(button);
        ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
    }

    private static async Task VerifyAsyncCommandErrorAsync()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? reported = null;
        async Task FailAsync()
        {
            await release.Task;
            throw new IOException("测试命令故障", new InvalidOperationException("测试命令内部原因"));
        }
        void ReportError(Exception error) => reported = error;

        var command = new AsyncRelayCommand(FailAsync, ReportError);
        command.Execute(null);
        Check(!command.CanExecute(null), "Async command is disabled until the awaited operation ends");
        release.TrySetResult();
        await Until(() => reported is not null && command.CanExecute(null));
        Check(reported is IOException { InnerException: InvalidOperationException } && reported.StackTrace?.Contains("FailAsync") == true,
            "ICommand entry reports the original exception and restores availability");
    }

    private static async Task VerifyInitializationDiagnosticsAsync(string directory)
    {
        foreach (var enabled in new[] { false, true })
        {
            var data = Path.Combine(directory, enabled ? "enabled" : "disabled");
            await new JsonStore<AppSettings>(Path.Combine(data, "settings.json"), () => new()).SaveAsync(new AppSettings { EnableLogging = enabled });
            Directory.CreateDirectory(Path.Combine(data, "events.json"));
            Exception? failure = null;
            try
            {
                await using var unexpected = await AppController.CreateAsync(data, new HttpClient(new Handler(() => new HttpResponseMessage())));
            }
            catch (IOException error)
            {
                failure = error;
            }
            Check(failure is not null, "Initialization failure propagates without returning a controller");
            var logs = Path.Combine(data, "Logs");
            if (enabled)
            {
                var files = Directory.Exists(logs) ? Directory.GetFiles(logs, "error.log", SearchOption.AllDirectories) : [];
                Check(files.Length == 1 && (await File.ReadAllTextAsync(files[0])).Contains("JsonStore"), "Initialization error is logged before the logger is disposed");
            }
            else
            {
                Check(!Directory.Exists(logs) || Directory.GetFiles(logs, "*.log", SearchOption.AllDirectories).Length == 0,
                    "Initialization failure honors the loaded logging-off setting");
            }
        }
    }

    private static async Task VerifyRecoveryFeedbackAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "settings.json"), "{\"CheckIntervalMinutes\":0}");
        var controller = await AppController.CreateAsync(directory, new HttpClient(new Handler(() => new HttpResponseMessage())));
        try
        {
            Check(controller.ViewModel.Feedback.Contains("settings.json") && !controller.ViewModel.Feedback.Contains("ArgumentException"),
                "Recovery feedback names the file without exposing exception details");
        }
        finally
        {
            await controller.DisposeAsync();
        }
        var log = await File.ReadAllTextAsync(Directory.GetFiles(directory, "error.log", SearchOption.AllDirectories).Single());
        Check(log.Contains("检查间隔须为") && log.Contains("Validate"), "Recovery diagnostics retain the validation reason and stack");
    }

    private static async Task VerifySettingsBusyAsync(string directory)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        using var client = new HttpClient(new AsyncHandler(async ct =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                entered.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                    await release.Task;
                    throw;
                }
            }
            return new HttpResponseMessage { Content = new StringContent("""{"ok":true,"data":{"page":1,"hasNext":false,"items":[]}}""") };
        }));
        await using var controller = await AppController.CreateAsync(directory, client);
        try
        {
            await controller.Monitor.StartAsync();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var viewModel = new SettingsViewModel(controller) { IntervalText = "9" };
            var save = viewModel.SaveCommand.ExecuteAsync();
            await Until(() => viewModel.IsSaving);
            Check(!viewModel.CanClose && !viewModel.SaveCommand.CanExecute(null), "Settings cannot close or submit again while cancellation is pending");
            release.TrySetResult();
            await save.WaitAsync(TimeSpan.FromSeconds(3));
            Check(!viewModel.IsSaving && viewModel.CanClose && viewModel.SaveCommand.CanExecute(null) && controller.Settings.CheckIntervalMinutes == 9,
                "Settings finish saving after monitor cancellation and restore controls");
        }
        finally
        {
            release.TrySetResult();
        }
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr handle, out Rect rect);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int width, int height, uint flags);

    private static async Task ExtendedAsync(string output, string temp)
    {
        await using var controller = await AppController.CreateAsync(Path.Combine(temp, "extended"), new HttpClient(new Handler(() => new HttpResponseMessage())));
        var main = new MainWindow(controller); controller.Attach(main, false); main.Show();
        var screens = System.Windows.Forms.Screen.AllScreens;
        Check(screens.Length >= 2, "Dual-monitor acceptance requires at least two connected displays");
        var topology = new System.Collections.Generic.List<object>();
        foreach (var screen in screens)
        {
            SetWindowPos(new System.Windows.Interop.WindowInteropHelper(main).Handle, IntPtr.Zero, screen.WorkingArea.Left + 40, screen.WorkingArea.Top + 40, 0, 0, 0x0001 | 0x0004);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var dpi = VisualTreeHelper.GetDpi(main);
            topology.Add(new { screen.DeviceName, screen.Primary, X = screen.Bounds.X, Y = screen.Bounds.Y, screen.Bounds.Width, screen.Bounds.Height, Scale = dpi.DpiScaleX });
            Check(System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(main).Handle).DeviceName == screen.DeviceName, "Main window moved to " + screen.DeviceName);
            var value = new ResetEvent("dual-screen-" + screen.DeviceName, "reset_completed", "global", DateTimeOffset.UtcNow, null, null, System.Text.Json.JsonSerializer.SerializeToElement(new { test = true }));
            var notice = new NotificationWindow(value, 0, _ => { }) { Owner = main };
            notice.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            GetWindowRect(new System.Windows.Interop.WindowInteropHelper(notice).Handle, out var r);
            var primary = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
            Check(Math.Abs((r.Left + r.Right) / 2.0 - (primary.Left + primary.Width / 2.0)) < 4 && Math.Abs((r.Top + r.Bottom) / 2.0 - (primary.Top + primary.Height / 2.0)) < 4,
                "Notification triggered from " + screen.DeviceName + " stays centered on primary screen");
            var dismiss = Descendants<Button>(notice).Single();
            Check(new System.Windows.Automation.Peers.ButtonAutomationPeer(dismiss).GetName() == "知道了", "Notification button exposes localized accessibility name");
            notice.Activate(); dismiss.Focus();
            Check(dismiss.IsKeyboardFocused, "Notification dismiss button accepts keyboard focus");
            ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(dismiss).GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
            await Until(() => !notice.IsVisible);
            Check(true, "Accessibility Invoke dismisses notification");
        }
        await File.WriteAllTextAsync(Path.Combine(output, "monitor-topology.json"), System.Text.Json.JsonSerializer.Serialize(topology, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        var settings = new SettingsWindow(controller) { Owner = main }; settings.Show();
        foreach (var field in Descendants<TextBox>(settings))
            Check(!string.IsNullOrWhiteSpace(new System.Windows.Automation.Peers.TextBoxAutomationPeer(field).GetName()), "Settings field has accessibility name: " + field.Name);
        var interval = (TextBox)settings.FindName("Interval"); settings.Activate(); interval.Focus();
        Check(interval.IsKeyboardFocused, "Settings input accepts keyboard focus");
        interval.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next));
        Check(((TextBox)settings.FindName("TimeoutSeconds")).IsKeyboardFocused, "Tab order moves from interval to timeout");
        await Render(settings, Path.Combine(output, "settings-accessibility.png")); settings.Close();
        await controller.DisposeAsync();
    }

    internal static System.Collections.Generic.IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); if (child is T value) yield return value; foreach (var nested in Descendants<T>(child)) yield return nested; }
    }

    private static void TestStartupRegistry(string output)
    {
        const string keyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string valueName = "CodexRunwayMonitor";
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(keyPath, true);
        var exists = key.GetValueNames().Contains(valueName, StringComparer.OrdinalIgnoreCase);
        var previous = key.GetValue(valueName, null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames);
        var kind = exists ? key.GetValueKind(valueName) : Microsoft.Win32.RegistryValueKind.None;
        File.WriteAllText(Path.Combine(output, "startup-registry-backup.json"), System.Text.Json.JsonSerializer.Serialize(new { Exists = exists, RawValue = previous, Kind = kind.ToString() }));
        try
        {
            StartupService.Set(true);
            Check(StartupService.Read() == "\"" + Environment.ProcessPath + "\" --tray", "Startup registration quotes executable and passes --tray");
            StartupService.Set(false);
            Check(StartupService.Read() is null, "Disabling startup removes only application Run value");
        }
        finally
        {
            if (exists)
                key.SetValue(valueName, previous!, kind);
            else
                key.DeleteValue(valueName, false);
        }
        var restoredExists = key.GetValueNames().Contains(valueName, StringComparer.OrdinalIgnoreCase);
        var restoredValue = key.GetValue(valueName, null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames);
        Check(restoredExists == exists && (!exists || key.GetValueKind(valueName) == kind) &&
            System.Text.Json.JsonSerializer.Serialize(restoredValue) == System.Text.Json.JsonSerializer.Serialize(previous),
            "Original startup registration raw value and kind restored after test");
    }
}
