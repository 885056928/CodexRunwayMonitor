using System.Windows.Threading;

namespace Monitor.App;

public partial class EventCard : UserControl
{
    public EventCard()
    {
        InitializeComponent();
        timer.Tick += OnTick;
        IsVisibleChanged += UpdateTimer;
        DataContextChanged += UpdateTimer;
    }

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };

    private void UpdateTimer(object sender, DependencyPropertyChangedEventArgs e)
    {
        // 仅可见的排期按本地时钟刷新倒计时，切换历史页、隐藏到托盘时停止。
        timer.Stop();
        if (IsVisible && DataContext is EventViewModel { Item.IsPending: true, Item.IsRollingOut: false } item)
        {
            item.UpdateCountdown();
            timer.Start();
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (DataContext is EventViewModel item)
        {
            item.UpdateCountdown();
        }
    }
}
