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
    private bool updatingCalendar;
    private double? calendarOffset;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ScreenPlacement.Clamp(this);
        model.Load();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!updatingCalendar && (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(StatisticsViewModel.SelectedDay)))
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
            // 末尾的多天可能只能滚到同一位置。记住实际目标，避免异步滚动通知覆盖用户点选的日期。
            var offset = Math.Min(card.TranslatePoint(new Point(), DetailsList).Y, DetailsScroll.ScrollableHeight);
            calendarOffset = offset == DetailsScroll.VerticalOffset ? null : offset;
            DetailsScroll.ScrollToVerticalOffset(offset);
        }
    }

    private void OnDetailsScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource != DetailsScroll || e.VerticalChange == 0 || DetailsList.ItemsSource != model.Details || model.IsEmpty)
        {
            return;
        }

        var target = calendarOffset;
        calendarOffset = null;
        if (target.HasValue && Math.Abs(e.VerticalOffset - target.Value) < 1)
        {
            return;
        }

        // 到底时最早一条记录可能无法顶对齐，其余位置跟随顶部正在阅读的卡片。
        var date = model.Details[^1].Date;
        if (e.VerticalOffset < DetailsScroll.ScrollableHeight)
        {
            for (var i = 0; i < model.Details.Length; i++)
            {
                if (DetailsList.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement card &&
                    card.TranslatePoint(new Point(0, card.ActualHeight), DetailsList).Y > e.VerticalOffset)
                {
                    date = model.Details[i].Date;
                    break;
                }
            }
        }

        // 仅同步选中项，禁止选择通知反向触发滚动，否则读到卡片中部时会跳回首条。
        updatingCalendar = true;
        try
        {
            model.SelectTimelineDate(date);
        }
        finally
        {
            updatingCalendar = false;
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        model.PropertyChanged -= OnChanged;
        model.Dispose();
    }
}
