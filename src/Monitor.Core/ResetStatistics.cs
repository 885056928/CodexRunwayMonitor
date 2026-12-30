namespace Monitor.Core;

public sealed record ResetDayEntry(ResetEvent Item, DateTimeOffset? ActualTime, ResetEvent[] RelatedSchedules)
{
    public DateTimeOffset? ReferenceTime { get; init; }
    public DateTimeOffset? CountedAt => ActualTime ?? ReferenceTime;
    public bool IsAutomatic => CountedAt.HasValue && Item.ResetType is "global" or "global_and_banked";
    public bool IsCard => CountedAt.HasValue && Item.ResetType is "banked" or "global_and_banked";
    // 保留实际时间相同的多来源去重。不同公告同时发帖，不能据此认定是同一次到账。
    public (DateTimeOffset? Time, string? Signal) CountKey => (CountedAt, ReferenceTime.HasValue ? Item.SignalKey : null);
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
        var distinct = records.GroupBy(item => (item.Kind, item.SignalId ?? item.Id))
            .Select(group => group.FirstOrDefault(item => !item.IsSchedule && item.EffectiveAt.HasValue)
                ?? group.FirstOrDefault(item => !item.IsSchedule && item.AnnouncedAt.HasValue)
                ?? group.First())
            .ToArray();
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
            // 只有完成记录缺少实际时间时才借用该记录自己的发帖时间，不能提前计算未来事件。
            DateTimeOffset? actual = item.EffectiveAt is { } time && time <= now ? Beijing(time) : null;
            entries.Add(new ResetDayEntry(item, actual, matches)
            {
                ReferenceTime = item.EffectiveAt is null && item.AnnouncedAt is { } sent && sent <= now ? Beijing(sent) : null
            });
        }

        var dated = entries.Select(entry => (Entry: entry, Time: CalendarTime(entry)))
            .Where(row => row.Time.HasValue && row.Time <= now)
            .OrderBy(row => row.Entry.Item.IsSchedule).ThenByDescending(row => row.Time);
        Days = dated.ToLookup(row => DateOnly.FromDateTime(Beijing(row.Time!.Value).DateTime), row => row.Entry);

        // 统一使用北京时间归日、排序和算间隔，并为每个结果保留是否采用公告时间的标记。
        var resets = OrderedEvents(entries.Where(entry => entry.IsAutomatic));
        var cards = OrderedEvents(entries.Where(entry => entry.IsCard));
        LastReset = resets.LastOrDefault()?.CountedAt;
        LastCard = cards.LastOrDefault()?.CountedAt;
        LastResetIsReference = resets.LastOrDefault()?.ReferenceTime.HasValue == true;
        LastCardIsReference = cards.LastOrDefault()?.ReferenceTime.HasValue == true;
        var recent = resets.Where(entry => entry.CountedAt >= StartTime).ToArray();
        var recentCards = cards.Where(entry => entry.CountedAt >= StartTime).ToArray();
        ResetCount = recent.Length;
        CardCount = recentCards.Length;
        ReferenceResetCount = recent.Count(entry => entry.ReferenceTime.HasValue);
        ReferenceCardCount = recentCards.Count(entry => entry.ReferenceTime.HasValue);
        if (recent.Length < 2)
        {
            return;
        }

        var intervals = recent.Zip(recent.Skip(1), (left, right) => (
            Duration: right.CountedAt!.Value - left.CountedAt!.Value,
            IsReference: left.ReferenceTime.HasValue || right.ReferenceTime.HasValue))
            .OrderBy(interval => interval.Duration).ToArray();
        Minimum = intervals[0].Duration;
        Maximum = intervals[^1].Duration;
        MinimumIsReference = intervals[0].IsReference;
        MaximumIsReference = intervals[^1].IsReference;
        var lower = intervals[(intervals.Length - 1) / 2];
        var upper = intervals[intervals.Length / 2];
        Median = lower.Duration + (upper.Duration - lower.Duration) / 2;
        MedianIsReference = lower.IsReference || upper.IsReference;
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
    public int ReferenceResetCount { get; }
    public int ReferenceCardCount { get; }
    public DateTimeOffset? LastReset { get; }
    public DateTimeOffset? LastCard { get; }
    public bool LastResetIsReference { get; }
    public bool LastCardIsReference { get; }
    public TimeSpan? Minimum { get; }
    public TimeSpan? Maximum { get; }
    public TimeSpan? Median { get; }
    public bool MinimumIsReference { get; }
    public bool MaximumIsReference { get; }
    public bool MedianIsReference { get; }

    public static DateTimeOffset Beijing(DateTimeOffset time)
    {
        return time.ToOffset(BeijingOffset);
    }

    private static DateTimeOffset? CalendarTime(ResetDayEntry entry)
    {
        // 预告按发帖日展示，跨日预计窗口只写入详情。仅有核实时间的记录可以查阅，不推断到账时间。
        var item = entry.Item;
        return entry.CountedAt ?? item.AnnouncedAt ?? (item.IsSchedule ? item.WindowStart ?? item.EffectiveAt : item.CompletedAt);
    }

    private static ResetDayEntry[] OrderedEvents(IEnumerable<ResetDayEntry> entries)
    {
        return entries.DistinctBy(entry => entry.CountKey).OrderBy(entry => entry.CountedAt)
            .ThenBy(entry => entry.ActualTime.HasValue).ToArray();
    }
}
