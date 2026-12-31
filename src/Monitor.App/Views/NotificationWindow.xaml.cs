using System.Windows.Input;

namespace Monitor.App;

public partial class NotificationWindow : Window
{
    public NotificationWindow(ResetEvent value, int autoCloseSeconds, Action<string> log)
        : this(value, autoCloseSeconds, log, TimeProvider.System)
    {
    }

    public NotificationWindow(ResetEvent value, int autoCloseSeconds, Action<string> log, TimeProvider clock)
        : this(value, new AppSettings { AutoCloseNotificationSeconds = autoCloseSeconds }, 0, log, clock)
    {
    }

    internal NotificationWindow(ResetEvent value, AppSettings settings, int repeatCount, Action<string> log, TimeProvider clock)
    {
        InitializeComponent();
        this.log = log;
        this.clock = clock;
        this.repeatCount = repeatCount;
        autoCloseDelay = TimeSpan.FromSeconds(settings.AutoCloseNotificationSeconds);
        DataContext = new EventViewModel(value, clock);
        UpdateReminderHint(settings);
        Loaded += OnLoaded;
        Closed += OnClosed;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private readonly TimeProvider clock;
    private readonly TimeSpan autoCloseDelay;
    private ITimer? timer;
    private readonly Action<string> log;
    private readonly int repeatCount;
    private string closeReason = "手动关闭（× 或 Alt+F4）";
    private bool serviceClosed;
    public bool IsAcknowledged { get; private set; }
    internal bool TimedOut { get; private set; }

    internal void UpdateReminderHint(AppSettings settings)
    {
        var progress = repeatCount > 0 ? $"第 {repeatCount} 次重复提醒。 " : "";
        if (autoCloseDelay == TimeSpan.Zero)
        {
            CloseHint.Text = progress + "手动关闭即确认，不再重复提醒。";
            return;
        }
        var hasLead = DataContext is EventViewModel model && NotificationService.Start(model.Item) is { } start
            && ((settings.Remind30MinutesBefore && start > clock.GetUtcNow().AddMinutes(30))
                || (settings.Remind10MinutesBefore && start > clock.GetUtcNow().AddMinutes(10)));
        var next = settings.CanRepeatReminder(repeatCount)
            ? $"超时后 {settings.ReminderIntervalMinutes} 分钟再提醒。"
            : hasLead ? "仍有提前提醒。" : "超时后不再提醒。";
        CloseHint.Text = $"{progress}{autoCloseDelay.TotalSeconds:0} 秒后自动关闭。{next}手动关闭即确认。";
    }

    internal void CloseFromService(string reason)
    {
        serviceClosed = true;
        SafeClose(reason);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ScreenPlacement.CenterPrimary(this);
        if (timer is null && autoCloseDelay > TimeSpan.Zero)
        {
            timer = clock.CreateTimer(OnAutoCloseTimer, null, autoCloseDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnAutoCloseTimer(object? state)
    {
        if (Dispatcher.HasShutdownStarted)
        {
            return;
        }
        try
        {
            Dispatcher.BeginInvoke(AutomaticallyClose);
        }
        catch (InvalidOperationException error)
        {
            log("提醒自动关闭派发失败：" + error);
        }
    }

    private void AutomaticallyClose()
    {
        // 计时器回调可能在手动关闭前就已入队，已关闭的窗口不得重新标记为超时。
        if (!IsVisible)
        {
            return;
        }
        TimedOut = true;
        SafeClose("自动超时");
    }

    private void Dismiss_Click(object sender, RoutedEventArgs e)
    {
        SafeClose("点击知道了");
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }
        e.Handled = true;
        SafeClose("Esc");
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        timer?.Dispose();
        IsAcknowledged = !TimedOut && !serviceClosed;
        log($"关闭提醒，原因 {closeReason}");
    }

    private void SafeClose(string reason)
    {
        closeReason = reason;
        try
        {
            Close();
        }
        catch (InvalidOperationException error)
        {
            log("提醒窗口关闭失败：" + error);
        }
    }
}
