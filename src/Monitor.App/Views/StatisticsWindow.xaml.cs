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
        if (e.OriginalSource != DetailsScroll || DetailsList.ItemsSource != model.Details || model.IsEmpty)
        {
            return;
        }

        if (e.VerticalChange != 0)
        {
            var target = calendarOffset;
            calendarOffset = null;
            if (target.HasValue && Math.Abs(e.VerticalOffset - target.Value) < 1)
            {
                return;
            }
        }
        else if (e.ExtentHeight == e.ExtentHeightChange)
        {
            // 首次布局时保留统计数据指定的初始日期。
            return;
        }

        // 展开、收起原文或调整窗口后，内容或可视区尺寸会变化，即使滚动位置没动也要按新布局重算。
        var viewport = new Rect(e.HorizontalOffset, e.VerticalOffset, e.ViewportWidth, e.ViewportHeight);
        var detail = FindMostVisibleDetail(viewport);
        if (detail is null || detail.IsSelectedDate)
        {
            return;
        }

        // 仅同步选中项，禁止选择通知反向触发滚动，否则读到卡片中部时会跳回首条。
        updatingCalendar = true;
        try
        {
            model.SelectTimelineDate(detail.Date);
        }
        finally
        {
            updatingCalendar = false;
        }
    }

    private StatisticsDetail? FindMostVisibleDetail(Rect viewport)
    {
        StatisticsDetail? best = null;
        var largestArea = 0d;
        for (var i = 0; i < model.Details.Length; i++)
        {
            if (DetailsList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement card)
            {
                continue;
            }

            // 原文展开后各条高度不同，只计算实际落在可视区内的部分，列表末尾也遵循同一规则。
            var bounds = new Rect(card.TranslatePoint(new Point(), DetailsList), card.RenderSize);
            if (bounds.Top >= viewport.Bottom)
            {
                break;
            }
            var visible = Rect.Intersect(bounds, viewport);
            if (visible.IsEmpty || visible.Width <= 0 || visible.Height <= 0)
            {
                continue;
            }

            var area = visible.Width * visible.Height;
            var detail = model.Details[i];
            // 面积相同时优先保留当前日期，否则按列表顺序选择，避免临界位置反复切换。
            if (area > largestArea || (area == largestArea && detail.IsSelectedDate))
            {
                best = detail;
                largestArea = area;
            }
        }
        return best;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        model.PropertyChanged -= OnChanged;
        model.Dispose();
    }
}
