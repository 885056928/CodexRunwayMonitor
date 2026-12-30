using System.ComponentModel;
using System.Globalization;
using System.Windows.Media;
using static Monitor.Core.ResetStatistics;

namespace Monitor.App;

public sealed class StatisticsDetail : INotifyPropertyChanged
{
    public StatisticsDetail(ResetDayEntry entry, DateOnly date)
    {
        Date = date;
        var item = entry.Item;
        // 与统计去重使用同一标识。完成记录可能借用预告原帖，不能用展示帖子的 ID 区分两张卡片。
        Key = (item.Kind, item.SignalId ?? item.Id);
        Accent = EventViewModel.AccentFor(item);
        Title = item.ResetType switch
        {
            "global" => "Codex 自动重置",
            "banked" => "Codex 重置卡发放",
            "global_and_banked" => "Codex 自动重置＋重置卡",
            _ => "Codex 其他重置"
        };
        Status = item.IsSchedule ? item.ScheduleState switch
        {
            "fulfilled" => "重置预告 · 已兑现",
            "elapsed" => "重置预告 · 已过期，待确认",
            "pending" when item.IsRollingOut => "重置预告 · 正在发放",
            _ => "重置预告"
        } : entry.CountedAt is null ? "完成公告 · 未计入统计" :
            entry.IsCard && !entry.IsAutomatic ? "已确认发卡" : "已确认重置";

        // 人工核实记录可能没有独立帖子。只引用接口明确关联的排期，保留原帖的来源和发布时间。
        var related = entry.RelatedSchedules.FirstOrDefault(s => s.Text is not null || s.Translation is not null || s.SourceUrl is not null);
        IsRelated = item.Text is null && item.Translation is null && item.SourceUrl is null && related is not null;
        var post = IsRelated ? related! : item;
        Post = new EventViewModel(post);
        Author = post.AuthorName ?? post.SourceHandle?.TrimStart('@') ?? Post.Source;
        Initial = StringInfo.GetNextTextElement(Author);
        Handle = post.SourceHandle is null ? "" : Post.Source;
        PostTime = post.AnnouncedAt is { } sent ? $"{Beijing(sent):MM/dd HH:mm}" : "发帖时间未提供";
        HasPost = post.Text is not null || post.Translation is not null || Post.HasSource;
        if (item.IsSchedule)
        {
            Timing = (item.AnnouncedAt.HasValue ? $"{Author} · {PostTime} 发帖\n" : "") + ScheduleTime(item);
        }
        else
        {
            if (entry.ReferenceTime is { } reference)
            {
                Timing = $"参考时间 {reference:HH:mm:ss}（完成公告，实际时间未知）";
            }
            else
            {
                Timing = entry.ActualTime is { } time
                    ? $"{(item.ResetType == "banked" ? "发放" : "到账")}时间 {time:HH:mm}（北京时间）"
                    : item.EffectiveAt is null ? "来源未提供实际时间和公告时间" : "来源标记的实际时间尚未到达";
            }
            if (entry.VerifiedAt is { } verified)
            {
                Timing += $" · 核实于 {Beijing(verified):MM/dd HH:mm}";
            }
        }
    }

    private bool isSelectedDate;
    public bool IsSelectedDate
    {
        get => isSelectedDate;
        internal set
        {
            if (isSelectedDate != value)
            {
                isSelectedDate = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelectedDate)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    internal (string Kind, string Id) Key { get; }
    public bool IsOriginalExpanded { get; set; }
    public DateOnly Date { get; }
    public Brush Accent { get; }
    public string Title { get; }
    public string Status { get; }
    public string Timing { get; }
    public string Author { get; }
    public string Initial { get; }
    public string Handle { get; }
    public string PostTime { get; }
    public bool IsRelated { get; }
    public bool HasPost { get; }
    public EventViewModel Post { get; }

    private static string ScheduleTime(ResetEvent item)
    {
        if (item.IsDeadline && (item.WindowEnd ?? item.EffectiveAt) is { } deadline)
        {
            return $"预计最晚 {Beijing(deadline):MM/dd HH:mm}（北京时间）";
        }
        if (item.WindowStart is { } start && item.WindowEnd is { } end && end > start)
        {
            var note = item.DateOnly ? "原帖只给了日期，折合北京时间" : "预计时段（北京时间）";
            return $"{note} {Beijing(start):MM/dd HH:mm} – {Beijing(end):MM/dd HH:mm}";
        }
        if (!item.DateOnly && (item.EffectiveAt ?? item.WindowStart) is { } estimated)
        {
            return $"预计 {Beijing(estimated):MM/dd HH:mm}（北京时间）";
        }
        return item.EffectiveAt is { } date ? $"原帖只给了日期 {date:yyyy-MM-dd}，具体时段待确认" : "预计时间待确认";
    }
}
