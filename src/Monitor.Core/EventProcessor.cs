namespace Monitor.Core;

public sealed record EventState
{
    public HashSet<string> ProcessedIds { get; init; } = new(StringComparer.Ordinal);
    public HashSet<string> ProcessedSignals { get; init; } = new(StringComparer.Ordinal);
    // 新完成事件的派发资格随检测结果原子保存。窗口是否真正显示由客户端单独记录。
    public HashSet<string> NotificationKeys { get; init; } = new(StringComparer.Ordinal);
    public ResetEvent? Latest { get; init; }
    public RecordPage? Recent { get; init; }
    public DateTimeOffset? TimeHighWatermark { get; init; }

    public void Validate()
    {
        if (NotificationKeys is null || NotificationKeys.Any(string.IsNullOrWhiteSpace) ||
            ProcessedIds is null || ProcessedIds.Any(string.IsNullOrWhiteSpace) ||
            ProcessedSignals is null || ProcessedSignals.Any(string.IsNullOrWhiteSpace) ||
            (Latest is not null && (!ProcessedIds.Contains(Latest.Id) || Latest.Kind != "reset_completed")) ||
            (Recent is not null && (Recent.Page != 1 || Recent.Items is null || Recent.Items.Length > 10 ||
                Recent.Items.Any(item => item is null || string.IsNullOrWhiteSpace(item.Id) ||
                    item.Kind is not ("reset_scheduled" or "reset_completed") || string.IsNullOrWhiteSpace(item.ResetType)))))
        {
            throw new ArgumentException("事件状态无效");
        }
    }
}

public sealed class EventProcessor(IStateStore<EventState> store, EventState state)
{
    public EventState State { get; private set; } = state;

    public async Task<bool> ProcessAsync(ResetEvent value, bool firstRunSilent, CancellationToken ct = default)
    {
        var notifications = await ProcessPageAsync(new RecordPage([value], 1, false), firstRunSilent, ct).ConfigureAwait(false);
        return notifications.Count != 0;
    }

    public async Task<IReadOnlyList<ResetEvent>> ProcessPageAsync(RecordPage page, bool firstRunSilent, CancellationToken ct = default)
    {
        var ids = new HashSet<string>(State.ProcessedIds, StringComparer.Ordinal);
        var signals = new HashSet<string>(State.ProcessedSignals, StringComparer.Ordinal);
        var latest = State.Latest;
        var high = State.TimeHighWatermark;
        var first = ids.Count == 0 && signals.Count == 0;
        var baseline = State.Recent is null || first;
        var notices = new List<ResetEvent>();

        // 旧版只持久化完成帖 ID。补齐已知信号，并避免首次拉取整页时弹出历史记录。
        if (latest is not null)
        {
            signals.Add(latest.SignalKey);
        }
        var firstCompletion = true;
        var passedKnownCompletion = false;
        var selected = false;
        var related = page.Items.Where(item => !item.IsSchedule).SelectMany(item => item.RelatedIds).ToHashSet();
        foreach (var item in page.Items)
        {
            var known = signals.Contains(item.SignalKey) || signals.Contains(item.RecordKey);
            signals.Add(item.SignalKey);
            signals.Add(item.RecordKey);
            if (item.IsSchedule)
            {
                // 首次静默只适用于历史完成记录，进行中的公告仍需及时提醒。
                if (item.IsPending && !known && !related.Contains(item.Id))
                {
                    notices.Add(item);
                }
                continue;
            }

            known = known || ids.Contains(item.Id);
            ids.Add(item.Id);
            // 只与上一批的真实完成时间比较，同一批内多条新公告都应有机会提醒。
            // 置顶排期减少时，旧记录会从第二页移到首页。已知完成帖之后缺少实际时间的记录不补发。
            var older = item.EffectiveAt < State.TimeHighWatermark ||
                (passedKnownCompletion && item.EffectiveAt is null);
            var same = latest?.Id == item.Id || latest?.SignalKey == item.SignalKey;
            if (!selected && (same || (!known && !older) || latest is null))
            {
                latest = item;
                selected = true;
            }
            if (!known && !older && !(first && firstRunSilent) && (!baseline || firstCompletion))
            {
                notices.Add(item);
            }
            if (item.EffectiveAt is { } time && (high is null || time > high))
            {
                high = time;
            }
            passedKnownCompletion |= known;
            firstCompletion = false;
        }

        var keys = new HashSet<string>(State.NotificationKeys, StringComparer.Ordinal);
        keys.UnionWith(notices.Where(item => !item.IsSchedule).Select(item => item.SignalKey));
        keys.IntersectWith(page.Items.Select(item => item.SignalKey));
        var next = new EventState
        {
            NotificationKeys = keys,
            ProcessedIds = ids,
            ProcessedSignals = signals,
            Latest = latest,
            TimeHighWatermark = high,
            Recent = page with { Items = page.Items.Where(item => !item.IsPending || !related.Contains(item.Id)).ToArray() }
        };
        // 一次原子替换后才允许派发整批通知，避免保存失败导致半页漏报。
        await store.SaveAsync(next, ct).ConfigureAwait(false);
        State = next;
        return notices;
    }
}
