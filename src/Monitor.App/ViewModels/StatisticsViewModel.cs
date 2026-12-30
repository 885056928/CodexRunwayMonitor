using System.Collections.Generic;
using System.ComponentModel;

namespace Monitor.App;

public sealed class StatisticsViewModel : INotifyPropertyChanged, IDisposable
{
    public StatisticsViewModel(AppController controller)
    {
        this.controller = controller;
        PreviousCommand = new RelayCommand(PreviousMonth, CanGoBack);
        NextCommand = new RelayCommand(NextMonth, CanGoForward);
        TodayCommand = new RelayCommand(SelectToday);
        LastResetCommand = new RelayCommand(SelectLastReset, HasLastReset);
        LastCardCommand = new RelayCommand(SelectLastCard, HasLastCard);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, ReportError, CanLoad);
        if (controller.Statistics is { } saved)
        {
            Show(saved);
        }
    }

    #region 属性

    private readonly AppController controller;
    private readonly CancellationTokenSource closed = new();
    private DateOnly month;
    private StatisticsDay? selectedDay;
    public ResetStatistics? Data { get; private set; }
    public bool HasData => Data is not null;
    public string Range => Data is null ? "近 90 天　·　北京时间" : $"近 90 天　{Data.Start:yyyy.MM.dd} — {Data.Today:yyyy.MM.dd}　·　北京时间";
    public string MaximumLabel => Data?.MaximumIsReference == true ? "最大间隔（参考）" : "最大间隔";
    public string MinimumLabel => Data?.MinimumIsReference == true ? "最小间隔（参考）" : "最小间隔";
    public string MedianLabel => Data?.MedianIsReference == true ? "中位间隔（参考）" : "中位间隔";
    public string Maximum => Duration(Data?.Maximum);
    public string Minimum => Duration(Data?.Minimum);
    public string Median => Duration(Data?.Median);
    public string LastReset => LastTime(Data?.LastReset, Data?.LastResetIsReference == true);
    public string LastCard => LastTime(Data?.LastCard, Data?.LastCardIsReference == true);
    public string Status { get; private set; } = "正在读取重置记录…";
    public bool HasError { get; private set; }
    public bool IsBusy { get; private set; }
    public string Month => month.ToString("yyyy 年 M 月");
    public StatisticsDay[] Days { get; private set; } = [];
    public StatisticsDetail[] Details { get; private set; } = [];
    public bool IsEmpty => Details.Length == 0;
    public string TimelineSummary
    {
        get
        {
            var total = $"共 {Details.Length} 条";
            if (SelectedDay is not { } day || Data is null)
            {
                return total;
            }
            if (day.Date < Data.Start)
            {
                return $"{day.Date:MM/dd} 超出范围 · {total}";
            }
            return day.Entries.Length == 0 ? $"{day.Date:MM/dd} 暂无记录 · {total}" : total;
        }
    }

    public StatisticsDay? SelectedDay
    {
        get => selectedDay;
        set
        {
            if (value is null || value == selectedDay || !value.Enabled)
            {
                return;
            }
            SetSelectedDay(value);
        }
    }
    internal event EventHandler? DetailsReplacing;
    public event PropertyChangedEventHandler? PropertyChanged;

    #endregion

    #region 命令

    public RelayCommand PreviousCommand { get; }
    public RelayCommand NextCommand { get; }
    public RelayCommand TodayCommand { get; }
    public RelayCommand LastResetCommand { get; }
    public RelayCommand LastCardCommand { get; }
    public AsyncRelayCommand RefreshCommand { get; }

    #endregion

    #region 方法

    public void Load()
    {
        // 在同一轮检查内重新打开窗口，复用已读完的分页结果。
        var now = ResetStatistics.Beijing(DateTimeOffset.UtcNow);
        if (Data is null || Data.Today != DateOnly.FromDateTime(now.DateTime) ||
            now - Data.AsOf >= TimeSpan.FromMinutes(controller.Settings.CheckIntervalMinutes) ||
            controller.Monitor.Status.LastSuccess > Data.AsOf)
        {
            RefreshCommand.Execute(null);
        }
    }

    private bool CanLoad()
    {
        return !closed.IsCancellationRequested && !controller.Exiting;
    }

    private async Task RefreshAsync()
    {
        IsBusy = true;
        HasError = false;
        Notify(nameof(HasError));
        Notify(nameof(IsBusy));
        var records = new List<ResetEvent>();
        var token = closed.Token;
        try
        {
            await ReadPagesAsync(records, false, token);
            // 预告读取失败时仍可保留完整的完成统计，不能把截断的完成列表显示成总数。
            var completedCount = records.Count;
            try
            {
                await ReadPagesAsync(records, true, token);
            }
            catch (Exception error) when (error is not OperationCanceledException && Data is null && !token.IsCancellationRequested)
            {
                Show(new ResetStatistics(records.Take(completedCount), DateTimeOffset.UtcNow));
                ReportError(error);
                return;
            }

            controller.Statistics = new ResetStatistics(records, DateTimeOffset.UtcNow);
            Show(controller.Statistics);
        }
        catch (OperationCanceledException)
        {
            Status = "统计查询已取消";
            HasError = true;
            Notify(nameof(HasError));
        }
        finally
        {
            IsBusy = false;
            Notify(nameof(IsBusy));
            Notify(nameof(Status));
        }
    }

    private async Task ReadPagesAsync(List<ResetEvent> records, bool schedules, CancellationToken token)
    {
        // 完成记录按公告和核实时间排序，不能因某条实际时间早于 90 天就提前停止。
        for (var page = 1; ; page++)
        {
            Status = $"正在读取{(schedules ? "预告" : "完成记录")} · 第 {page} 页";
            Notify(nameof(Status));
            var result = await controller.Monitor.GetStatisticsPageAsync(page, schedules, token);
            token.ThrowIfCancellationRequested();
            records.AddRange(result.Items);
            if (!result.HasNext)
            {
                return;
            }
        }
    }

    private void ReportError(Exception error)
    {
        controller.Log.WriteError("查询重置统计失败", error);
        var message = error is ApiException ? error.Message : "请检查网络后重试。";
        var prefix = Data is null ? "未能获取完整统计" :
            Data == controller.Statistics ? $"刷新失败，保留 {Data.AsOf:MM/dd HH:mm} 的统计" : "完成统计已加载，预告暂不可用";
        Status = $"{prefix} · {message}";
        HasError = true;
        Notify(nameof(Status));
        Notify(nameof(HasError));
    }

    private void Show(ResetStatistics statistics)
    {
        var details = statistics.Days
            .Where(day => day.Key >= statistics.Start && day.Key <= statistics.Today)
            .OrderByDescending(day => day.Key)
            .SelectMany(day => day.Select(entry => new StatisticsDetail(entry, day.Key)))
            .ToArray();
        if (Data is not null)
        {
            // 分页期间仍可阅读和展开原文，在成功替换前才接续用户最后的状态。
            var expanded = Details.Where(detail => detail.IsOriginalExpanded).Select(detail => detail.Key).ToHashSet();
            foreach (var detail in details)
            {
                detail.IsOriginalExpanded = detail.Post.HasOriginal && expanded.Contains(detail.Key);
            }
            DetailsReplacing?.Invoke(this, EventArgs.Empty);
        }
        Data = statistics;
        Details = details;
        var selection = SelectedDay?.Date ?? Details.FirstOrDefault()?.Date ?? statistics.Today;
        Status = $"更新于 {statistics.AsOf:MM/dd HH:mm}　·　间隔按相邻两次自动重置计算，预告不计入次数";
        if (statistics.ReferenceResetCount + statistics.ReferenceCardCount > 0)
        {
            Status += "。参考时间取自完成公告。";
        }
        SelectDate(selection > statistics.Today ? statistics.Today : selection);
        Notify(string.Empty);
        LastResetCommand.NotifyCanExecuteChanged();
        LastCardCommand.NotifyCanExecuteChanged();
    }

    private void SetSelectedDay(StatisticsDay? day)
    {
        selectedDay = day;
        foreach (var detail in Details)
        {
            detail.IsSelectedDate = detail.Date == day?.Date;
        }
        Notify(nameof(SelectedDay));
        Notify(nameof(TimelineSummary));
    }

    internal void SelectTimelineDate(DateOnly date)
    {
        if (SelectedDay?.Date == date)
        {
            return;
        }

        // 同月滚动时复用现有日历单元格，跨月才切换整页。
        if (month.Year == date.Year && month.Month == date.Month)
        {
            SelectedDay = Days.Single(day => day.Date == date);
            return;
        }
        SelectDate(date);
    }

    private void SelectDate(DateOnly date, bool selectDay = true)
    {
        if (Data is null)
        {
            return;
        }
        month = date.AddDays(1 - date.Day);
        var first = month.AddDays(-(((int)month.DayOfWeek + 6) % 7));
        Days = Enumerable.Range(0, 42).Select(i => new StatisticsDay(first.AddDays(i), month, Data)).ToArray();
        Notify(nameof(Month));
        Notify(nameof(Days));
        // 翻月只更新日历，避免擅自定位到月初或月末的一条动态。
        SetSelectedDay(selectDay ? Days.Single(day => day.Date == date) : null);
        PreviousCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
    }

    private bool CanGoBack()
    {
        return Data is not null && (month > Data.Start || Data.Days.Any(day => day.Key < month));
    }

    private bool CanGoForward()
    {
        return Data is not null && month.AddMonths(1) <= Data.Today;
    }

    private void PreviousMonth()
    {
        SelectDate(month.AddDays(-1), selectDay: false);
    }

    private void NextMonth()
    {
        SelectDate(month.AddMonths(1), selectDay: false);
    }

    private void SelectToday()
    {
        if (Data is not null)
        {
            SelectDate(Data.Today);
        }
    }

    private bool HasLastReset()
    {
        return Data?.LastReset is not null;
    }

    private bool HasLastCard()
    {
        return Data?.LastCard is not null;
    }

    private void SelectLastReset()
    {
        SelectDate(DateOnly.FromDateTime(Data!.LastReset!.Value.DateTime));
    }

    private void SelectLastCard()
    {
        SelectDate(DateOnly.FromDateTime(Data!.LastCard!.Value.DateTime));
    }

    private static string LastTime(DateTimeOffset? time, bool isReference)
    {
        if (!time.HasValue)
        {
            return "暂无记录";
        }
        return isReference ? $"{time:yyyy-MM-dd  HH:mm:ss}（参考时间）" : $"{time:yyyy-MM-dd  HH:mm}";
    }

    private static string Duration(TimeSpan? duration)
    {
        if (duration is not { } value)
        {
            return "—";
        }
        if (value == TimeSpan.Zero)
        {
            return "0 秒";
        }
        // 含秒的长间隔采用时分秒格式，窄窗口也能在同一行读完。
        if (value.Seconds > 0)
        {
            var days = value.Days > 0 ? $"{value.Days} 天 " : "";
            return $"{days}{value.Hours:00}:{value.Minutes:00}:{value.Seconds:00}";
        }
        var text = value.Days > 0 ? $"{value.Days} 天 " : "";
        if (value.Hours > 0)
        {
            text += $"{value.Hours} 时 ";
        }
        if (value.Minutes > 0)
        {
            text += $"{value.Minutes} 分 ";
        }
        return text.Length == 0 ? "不足 1 秒" : text.TrimEnd();
    }

    private void Notify(string name)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public void Dispose()
    {
        closed.Cancel();
        closed.Dispose();
    }

    #endregion
}

public sealed class StatisticsDay
{
    public StatisticsDay(DateOnly date, DateOnly month, ResetStatistics data)
    {
        Date = date;
        IsToday = date == data.Today;
        InMonth = date.Month == month.Month;
        Enabled = InMonth && date <= data.Today;
        Entries = data.Days[date].ToArray();
    }

    public DateOnly Date { get; }
    public bool InMonth { get; }
    public bool Enabled { get; }
    public bool IsToday { get; }
    public ResetDayEntry[] Entries { get; }
    public bool HasReset => Entries.Any(e => e.IsAutomatic);
    public bool HasCard => Entries.Any(e => e.IsCard);
    public bool HasSchedule => Entries.Any(e => e.Item.IsSchedule);
    public bool HasOther => Entries.Any(e => !e.Item.IsSchedule && !e.IsCard && !e.IsAutomatic);
    public string Hint => $"{Date:yyyy-MM-dd}　自动重置 {Count(true)} 次，发卡 {Count(false)} 次，预告 {Entries.Count(e => e.Item.IsSchedule)} 条" +
        (Entries.Any(e => e.ReferenceTime.HasValue) ? "（含参考时间）" : "");

    private int Count(bool automatic)
    {
        return Entries.Where(e => automatic ? e.IsAutomatic : e.IsCard).DistinctBy(e => e.CountKey).Count();
    }
}
