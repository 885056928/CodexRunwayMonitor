namespace Monitor.Core;

public sealed record ResetDayEntry(ResetEvent Item, DateTimeOffset? ActualTime, ResetEvent[] RelatedSchedules)
{
    public bool IsAutomatic => ActualTime.HasValue && Item.ResetType is "global" or "global_and_banked";
    public bool IsCard => ActualTime.HasValue && Item.ResetType is "banked" or "global_and_banked";
    public DateTimeOffset? VerifiedAt => Item.CompletedAt ?? RelatedSchedules.Max(schedule => schedule.CompletedAt);
}

public sealed class ResetStatistics
{
    public ResetStatistics(IEnumerable<ResetEvent> records, DateTimeOffset now)
    {
        AsOf = Beijing(now);
        Today = DateOnly.FromDateTime(AsOf.DateTime);
        Start = Today.AddDays(1 - WindowDays);

        // 翻页时原帖可能更换。公告与完成分别去重，避免同一信号遮掉另一个阶段。
        var distinct = records.DistinctBy(item => (item.Kind, item.SignalId ?? item.Id)).ToArray();
        var schedules = distinct.Where(item => item.IsSchedule).ToArray();
        var entries = new List<ResetDayEntry>();
        foreach (var item in distinct)
        {
            if (item.IsSchedule)
            {
                entries.Add(new ResetDayEntry(item, null, []));
                continue;
            }

            var related = item.RelatedIds;
            var matches = schedules.Where(s => s.CompletionRecordId == item.Id || related.Contains(s.Id)).ToArray();
            // 不能用公告、核实时间代替实际到账，也不能提前计算未来事件。
            DateTimeOffset? actual = item.EffectiveAt is { } time && time <= now ? Beijing(time) : null;
            entries.Add(new ResetDayEntry(item, actual, matches));
        }

        var dated = entries.Select(entry => (Entry: entry, Time: CalendarTime(entry)))
            .Where(row => row.Time.HasValue && row.Time <= now)
            .OrderBy(row => row.Entry.Item.IsSchedule).ThenByDescending(row => row.Time);
        Days = dated.ToLookup(row => DateOnly.FromDateTime(Beijing(row.Time!.Value).DateTime), row => row.Entry);

        // 同一时刻的多条来源只计一次，合并事件分别进入自动重置和发卡序列。
        var resets = Times(entries.Where(entry => entry.IsAutomatic));
        var cards = Times(entries.Where(entry => entry.IsCard));
        LastReset = resets.Length == 0 ? null : resets[^1];
        LastCard = cards.Length == 0 ? null : cards[^1];
        var recent = resets.Where(time => time >= StartTime).ToArray();
        ResetCount = recent.Length;
        CardCount = cards.Count(time => time >= StartTime);
        if (recent.Length < 2)
        {
            return;
        }

        var intervals = recent.Zip(recent.Skip(1), (left, right) => right - left).Order().ToArray();
        Minimum = intervals[0];
        Maximum = intervals[^1];
        var lower = intervals[(intervals.Length - 1) / 2];
        var upper = intervals[intervals.Length / 2];
        Median = lower + (upper - lower) / 2;
    }

    private const int WindowDays = 90;
    private static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);
    private DateTimeOffset StartTime => new(Start.ToDateTime(TimeOnly.MinValue), BeijingOffset);
    public DateTimeOffset AsOf { get; }
    public DateOnly Today { get; }
    public DateOnly Start { get; }
    public ILookup<DateOnly, ResetDayEntry> Days { get; }
    public int ResetCount { get; }
    public int CardCount { get; }
    public DateTimeOffset? LastReset { get; }
    public DateTimeOffset? LastCard { get; }
    public TimeSpan? Minimum { get; }
    public TimeSpan? Maximum { get; }
    public TimeSpan? Median { get; }

    public static DateTimeOffset Beijing(DateTimeOffset time)
    {
        return time.ToOffset(BeijingOffset);
    }

    private static DateTimeOffset? CalendarTime(ResetDayEntry entry)
    {
        // 预告按发帖日展示，跨日预计窗口只写入详情。实际时间未知的完成公告也可按发帖日查阅。
        var item = entry.Item;
        return entry.ActualTime ?? item.AnnouncedAt ?? (item.IsSchedule ? item.WindowStart ?? item.EffectiveAt : item.CompletedAt);
    }

    private static DateTimeOffset[] Times(IEnumerable<ResetDayEntry> entries)
    {
        return entries.Select(entry => entry.ActualTime!.Value).Distinct().Order().ToArray();
    }
}
