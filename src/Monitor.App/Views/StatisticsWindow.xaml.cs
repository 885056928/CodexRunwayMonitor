using System.ComponentModel;
using System.Windows.Input;

namespace Monitor.App;

public partial class StatisticsWindow : Window
{
    public StatisticsWindow(AppController controller)
    {
        InitializeComponent();
        model = new StatisticsViewModel(controller);
        DataContext = model;
        model.PropertyChanged += OnChanged;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private readonly StatisticsViewModel model;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ScreenPlacement.Clamp(this);
        model.Load();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(StatisticsViewModel.SelectedDay))
        {
            ScrollToSelectedDay();
        }
    }

    private void OnCalendarMouseDown(object sender, MouseButtonEventArgs e)
    {
        // 手动滚动后重按同一天不会触发选择变更，仍需重新定位。
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(CalendarDays, source) is ListBoxItem { IsSelected: true })
        {
            ScrollToSelectedDay();
        }
    }

    private void ScrollToSelectedDay()
    {
        var first = model.Details.FirstOrDefault(detail => detail.IsSelectedDate);
        if (first is null || DetailsList.ItemsSource != model.Details)
        {
            return;
        }

        // 原文展开或窗口宽度变化都会改变卡片高度，按列表中的实际位置滚动，不移动日历焦点。
        DetailsList.UpdateLayout();
        if (DetailsList.ItemContainerGenerator.ContainerFromItem(first) is FrameworkElement card)
        {
            DetailsScroll.ScrollToVerticalOffset(card.TranslatePoint(new Point(), DetailsList).Y);
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        model.PropertyChanged -= OnChanged;
        model.Dispose();
    }
}
