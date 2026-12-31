using System.Net;
using Monitor.Core;

var tests = new List<(string Name, Func<Task> Run)>();
UsageReportingTests.AddTo(tests);
const string valid = """{"ok":true,"data":{"id":"2098685367058612394","kind":"reset_completed","resetType":"global","effectiveAt":null,"announcedAt":"2026-09-12T08:09:17.000Z","text":"Reset all propagated. Sweet dreams."},"meta":{}}""";
ApiService Api(string json, HttpStatusCode status = HttpStatusCode.OK) => new(new HttpClient(new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json) }))), new Uri("https://www.codexrunway.com/openapi/v1"), TimeSpan.FromSeconds(2));
tests.Add(("Real fields: string ID and explicit null effectiveAt", async () => { var e = await Api(valid).GetLatestAsync(); Check(e?.Id == "2098685367058612394" && e.EffectiveAt is null && e.AnnouncedAt.HasValue); }));
tests.Add(("Empty data is not an event", async () => Check(await Api("""{"ok":true,"data":null}""").GetLatestAsync() is null)));
foreach (var bad in new[] { "not JSON", "{}", valid.Replace("\"effectiveAt\":null,", ""), valid.Replace("\"id\":\"2098685367058612394\"", "\"id\":\"\""), valid.Replace("reset_completed", "reset_scheduled"), valid.Replace("\"effectiveAt\":null", "\"effectiveAt\":\"yesterday\"") })
    tests.Add(("Reject invalid payload: " + bad[..Math.Min(bad.Length, 35)], async () => await Throws<ApiException>(() => Api(bad).GetLatestAsync())));
foreach (var status in new[] { 422, 502, 503 }) tests.Add(($"HTTP {status} becomes typed error", async () => { var e = await Throws<ApiException>(() => Api("<html>error</html>", (HttpStatusCode)status).GetLatestAsync()); Check(e.StatusCode == status); }));
tests.Add(("429 JSON retryAfter preserved", async () => { var e = await Throws<ApiException>(() => Api("""{"ok":false,"error":"rate_limited","detail":"Request limit exceeded","retryAfter":143}""", HttpStatusCode.TooManyRequests).GetLatestAsync()); Check(e.RetryAfter == TimeSpan.FromSeconds(143)); }));
tests.Add(("Timeout interrupts request", async () => { using var c = new HttpClient(new FakeHandler(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return new(); })); var api = new ApiService(c, new("https://example.com"), TimeSpan.FromMilliseconds(30)); await Throws<TimeoutException>(() => api.GetLatestAsync()); }));
tests.Add(("Caller cancellation preserved", async () => { using var cts = new CancellationTokenSource(); cts.Cancel(); await Throws<OperationCanceledException>(() => Api(valid).GetLatestAsync(cts.Token)); }));
ResetEvent Event(string id, int? day = null) => new(id, "reset_completed", "global", day is null ? null : new DateTimeOffset(2026, 9, day.Value, 0, 0, 0, TimeSpan.Zero), null, null, System.Text.Json.JsonSerializer.SerializeToElement(new { id }));
tests.Add(("First sync alerts a pending preview but never a related or historical completion", async () =>
{
    var store = new MemoryStore<EventState>(new());
    var processor = new EventProcessor(store, new());
    var preview = Event("preview") with
    {
        Kind = "reset_scheduled",
        Raw = System.Text.Json.JsonSerializer.SerializeToElement(new { scheduleState = "pending" })
    };
    var completed = Event("baseline", 10) with
    {
        Raw = System.Text.Json.JsonSerializer.SerializeToElement(new { relatedRecordIds = new[] { "obsolete" } })
    };
    var page = new RecordPage([preview, preview with { Id = "obsolete" }, completed], 1, false);
    Check((await processor.ProcessPageAsync(page, true)).Single() == preview);
    Check(processor.State.NotificationKeys.Count == 0 && processor.State.Recent!.Items.Length == 2);
    var next = Event("new", 11);
    Check(await processor.ProcessAsync(next, true));
    processor = new EventProcessor(store, await store.LoadAsync());
    Check(!await processor.ProcessAsync(next, true) && processor.State.NotificationKeys.SetEquals([next.SignalKey]));
}));
tests.Add(("First event silent, new ID notifies, restart and rollback dedupe", async () =>
{
    var store = new MemoryStore<EventState>(new()); var processor = new EventProcessor(store, new());
    Check(!await processor.ProcessAsync(Event("a", 10), true));
    Check(await processor.ProcessAsync(Event("b", 11), true));
    processor = new(store, await store.LoadAsync());
    Check(!await processor.ProcessAsync(Event("b", 11), true));
    Check(!await processor.ProcessAsync(Event("a", 10), true));
    Check(!await processor.ProcessAsync(Event("b", 11), true));
    Check(processor.State.Latest?.Id == "b");
}
));
tests.Add(("Historical unknown ID suppressed, equal-time new ID notified", async () =>
{
    var s = new MemoryStore<EventState>(new()); var p = new EventProcessor(s, new());
    await p.ProcessAsync(Event("a", 10), true);
    Check(!await p.ProcessAsync(Event("old", 9), true));
    Check(await p.ProcessAsync(Event("same-time", 10), true));
}
));
tests.Add(("Unknown actual time processed once; repaired time is not a new event", async () =>
{
    var s = new MemoryStore<EventState>(new()); var p = new EventProcessor(s, new());
    Check(!await p.ProcessAsync(Event("a"), true));
    Check(await p.ProcessAsync(Event("b"), true));
    Check(!await p.ProcessAsync(Event("b", 13), true)); Check(p.State.Latest?.EffectiveAt?.Day == 13);
}
));
tests.Add(("Save failure leaves baseline intact and permits later retry", async () =>
{
    var s = new MemoryStore<EventState>(new()); var p = new EventProcessor(s, new());
    await p.ProcessAsync(Event("a"), true); s.Fail = true;
    await Throws<IOException>(() => p.ProcessAsync(Event("b"), true));
    Check(p.State.Latest?.Id == "a" && !p.State.ProcessedIds.Contains("b"));
    s.Fail = false; Check(await p.ProcessAsync(Event("b"), true));
}
));
tests.Add(("FirstRunSilent false allows first notification", async () => { var s = new MemoryStore<EventState>(new()); Check(await new EventProcessor(s, new()).ProcessAsync(Event("a"), false)); }));
tests.Add(("Atomic JSON store restores valid backup after corruption", async () =>
{
    var dir = Path.Combine(Path.GetTempPath(), "MonitorTests-" + Guid.NewGuid()); Directory.CreateDirectory(dir);
    try
    {
        var path = Path.Combine(dir, "state.json");
        var store = new JsonStore<EventState>(path, () => new());
        await store.SaveAsync(new EventState { ProcessedIds = ["a"], Latest = Event("a") });
        await store.SaveAsync(new EventState { ProcessedIds = ["a", "b"], Latest = Event("b") });
        await File.WriteAllTextAsync(path, "broken");
        var loaded = await store.LoadAsync();
        Check(loaded.Latest?.Id == "a");
        await store.SaveAsync(loaded);
        Check((await store.LoadAsync()).Latest?.Id == "a");
    }
    finally
    {
        Directory.Delete(dir, true);
    }
}
));
tests.Add(("Invalid settings preserved and defaulted", async () =>
{
    var dir = Path.Combine(Path.GetTempPath(), "MonitorTests-" + Guid.NewGuid()); Directory.CreateDirectory(dir);
    try
    {
        var path = Path.Combine(dir, "settings.json");
        await File.WriteAllTextAsync(path, "{\"CheckIntervalMinutes\":0}");
        var warnings = new List<string>();
        var store = new JsonStore<AppSettings>(path, () => new(), s => s.Validate(), warnings.Add);
        Check((await store.LoadAsync()).CheckIntervalMinutes == 5);
        Check(warnings.Count > 0);
        Check(warnings.Any(message => message.Contains("检查间隔须为") && message.Contains("Validate")));
        Check(Directory.GetFiles(dir, "*.corrupt-*").Length == 1);
    }
    finally
    {
        Directory.Delete(dir, true);
    }
}
));
var feed = System.Text.Json.JsonSerializer.Serialize(new
{
    ok = true,
    data = new { items = new[] { System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(valid).GetProperty("data") }, page = 1, hasNext = false }
});
MonitoringService Service(HttpClient client, MemoryStore<RequestLedger>? ledger = null, RequestLedger? initial = null) => new(client, new(), new EventProcessor(new MemoryStore<EventState>(new()), new()), ledger ?? new(new()), initial ?? new());
tests.Add(("Concurrent manual checks never overlap", async () =>
{
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); int calls = 0;
    using var c = new HttpClient(new FakeHandler(async (_, ct) => { Interlocked.Increment(ref calls); entered.TrySetResult(); await release.Task.WaitAsync(ct); return new() { Content = new StringContent(feed) }; }));
    await using var s = Service(c); var first = s.CheckAsync(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(2)); await s.CheckAsync(); Check(calls == 1); release.SetResult(); await first; Check(s.Status.LastSuccess.HasValue);
}
));
tests.Add(("Pause cancels active network and resume immediately checks", async () =>
{
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); int calls = 0;
    using var c = new HttpClient(new FakeHandler(async (_, ct) => { if (Interlocked.Increment(ref calls) == 1) { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); } return new() { Content = new StringContent(feed) }; }));
    await using var s = Service(c); await s.StartAsync(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(2)); await s.PauseAsync().WaitAsync(TimeSpan.FromSeconds(2)); Check(!s.Status.Running && !s.Status.Busy);
    await s.StartAsync(); await Until(() => s.Status.LastSuccess.HasValue); Check(calls == 2);
}
));
tests.Add(("502 leaves monitor alive and next check succeeds", async () =>
{
    int calls = 0; using var c = new HttpClient(new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(++calls == 1 ? HttpStatusCode.BadGateway : HttpStatusCode.OK) { Content = new StringContent(feed) })));
    await using var s = Service(c); await s.CheckAsync(); Check(s.Status.Error); await s.CheckAsync(); Check(!s.Status.Error && s.Status.LastSuccess.HasValue);
}
));
tests.Add(("Persistent rolling 60-request limit prevents network calls", async () =>
{
    using var c = new HttpClient(new FakeHandler((_, _) => throw new Exception("Network must not run")));
    var initial = new RequestLedger { Requests = Enumerable.Repeat(DateTimeOffset.UtcNow, 60).ToList() };
    await using var s = Service(c, initial: initial); await s.CheckAsync(); Check(s.Status.BlockedUntil > DateTimeOffset.UtcNow && s.Status.LastCheck is null);
}
));
tests.Add(("429 cooldown persists across restart and blocks manual checks", async () =>
{
    int calls = 0; using var c = new HttpClient(new FakeHandler((_, _) => { calls++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("{\"retryAfter\":300}") }); }));
    var ledger = new MemoryStore<RequestLedger>(new()); await using (var s = Service(c, ledger)) { await s.CheckAsync(); Check(s.Status.Error); }
    await using (var s = Service(c, ledger, await ledger.LoadAsync())) { await s.CheckAsync(); Check(calls == 1 && s.Status.BlockedUntil.HasValue); }
}
));
tests.Add(("Failed request ledger write never starts HTTP", async () =>
{
    int calls = 0; using var c = new HttpClient(new FakeHandler((_, _) => { calls++; return Task.FromResult(new HttpResponseMessage()); }));
    await using var s = Service(c, new MemoryStore<RequestLedger>(new()) { Fail = true }); await s.CheckAsync(); Check(s.Status.Error && calls == 0);
}
));
tests.Add(("Monitoring errors retain the original cause and stack", async () =>
{
    var errors = new List<string>();
    using var client = new HttpClient(new FakeHandler((_, _) => throw new IOException("测试读取故障", new InvalidOperationException("测试底层原因"))));
    await using var monitor = new MonitoringService(client, new(), new EventProcessor(new MemoryStore<EventState>(new()), new()),
        new MemoryStore<RequestLedger>(new()), new(), (message, error) => { if (error) errors.Add(message); });
    await monitor.CheckAsync();
    Check(monitor.Status.Error && errors.Any(message => message.Contains("测试读取故障") && message.Contains("测试底层原因") && message.Contains("SendAsync")));
}
));
tests.Add(("Malformed API payload retains the parsing exception", async () =>
{
    var error = await Throws<ApiException>(() => Api("not JSON").GetLatestAsync());
    Check(error.InnerException is System.Text.Json.JsonException);
}
));
tests.Add(("Settings enforce inclusive numeric boundaries", () =>
{
    new AppSettings { CheckIntervalMinutes = 3, RequestTimeoutSeconds = 5, AutoCloseNotificationSeconds = 0 }.Validate();
    new AppSettings { CheckIntervalMinutes = 1440, RequestTimeoutSeconds = 120, AutoCloseNotificationSeconds = 3600 }.Validate();
    foreach (var settings in new[]
    {
        new AppSettings { CheckIntervalMinutes = 2 }, new AppSettings { CheckIntervalMinutes = 1441 },
        new AppSettings { RequestTimeoutSeconds = 4 }, new AppSettings { RequestTimeoutSeconds = 121 },
        new AppSettings { AutoCloseNotificationSeconds = -1 }, new AppSettings { AutoCloseNotificationSeconds = 3601 },
        new AppSettings { ReminderIntervalMinutes = 0 }, new AppSettings { ReminderIntervalMinutes = 1441 },
        new AppSettings { MaxReminderRepeats = 0 }, new AppSettings { MaxReminderRepeats = 100 }
    })
    {
        bool rejected = false;
        try
        {
            settings.Validate();
        }
        catch (ArgumentException)
        {
            rejected = true;
        }
        Check(rejected);
    }
    return Task.CompletedTask;
}
));
tests.Add(("Chinese signal feed parses schedules, translations, sources and scope", async () =>
{
    const string json = """
        {"ok":true,"data":{"page":1,"hasNext":true,"items":[
          {"id":"p","signalId":"signal","kind":"reset_scheduled","resetType":"banked","scheduleState":"pending",
           "effectiveAt":null,"text":"Banked reset","translatedText":"重置卡","confidence":0.97,
           "scheduleWindow":{"startAt":"2026-09-14T23:00:00Z","endAt":"2026-09-15T02:00:00Z"},
           "scope":{"plans":["plus"],"windows":["five_hour","weekly"]},"source":{"url":"https://x.com/source/status/123"}},
          {"id":"g","kind":"reset_completed","resetType":"global_and_banked","effectiveAt":null}
        ]}}
        """;
    var result = await Api(json).GetPageAsync(1);
    var plan = result.Items[0];
    Check(result.HasNext && result.Items.Length == 2 && plan.IsPending && plan.SignalId == "signal");
    Check(plan.Translation == "重置卡" && plan.Text == "Banked reset" && plan.Confidence == 0.97);
    Check(plan.SourceUrl == "https://x.com/source/status/123" && plan.Plans.Single() == "plus" && plan.Windows.Length == 2);
    Check(plan.WindowEnd - plan.WindowStart == TimeSpan.FromHours(3));
    await Throws<ApiException>(() => Api(json).GetPageAsync(2));
    await Throws<ApiException>(() => Api(json.Replace("2026-09-14", "2026-09-16")).GetPageAsync(1));
    await Throws<ApiException>(() => Api(json.Replace("reset_completed", "invalid")).GetPageAsync(1));
}));
tests.Add(("Schedule, rollout and completion are distinct even on one signal and post", async () =>
{
    var store = new MemoryStore<EventState>(new());
    var processor = new EventProcessor(store, new());
    var scheduled = Event("post", 20) with
    {
        Kind = "reset_scheduled",
        Raw = System.Text.Json.JsonSerializer.SerializeToElement(new { signalId = "s", scheduleState = "pending" })
    };
    var rollout = scheduled with
    {
        Raw = System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            signalId = "s", scheduleState = "pending", rolloutAnnouncedAt = "2026-09-15T00:00:00Z"
        })
    };
    var done = Event("post", 15) with { Raw = scheduled.Raw };
    Check(!await processor.ProcessAsync(Event("baseline", 10), true));
    Check(await processor.ProcessAsync(scheduled, true) && processor.State.Latest?.Id == "baseline");
    Check(!await processor.ProcessAsync(scheduled with { Id = "other-post" }, true));
    Check(await processor.ProcessAsync(rollout, true) && !await processor.ProcessAsync(rollout, true));
    Check(await processor.ProcessAsync(done, true) && processor.State.Latest?.Id == "post");
    var restored = System.Text.Json.JsonSerializer.Deserialize<EventState>(System.Text.Json.JsonSerializer.Serialize(processor.State))!;
    restored.Validate();
    processor = new EventProcessor(store, restored);
    Check(!await processor.ProcessAsync(done with { Id = "edited", Text = "修订" }, true));
    Check(processor.State.Latest?.Text == "修订" && processor.State.Latest.Id == "edited");
    var settings = new AppSettings { NotifyGlobal = false, NotifyScheduled = false, NotifyCombined = false };
    Check(!settings.ShouldNotify(scheduled) && settings.ShouldNotify(rollout) && !settings.ShouldNotify(done));
    Check(settings.ShouldNotify(done with { ResetType = "banked" }) && !settings.ShouldNotify(done with { ResetType = "global_and_banked" }));
    Check(!(settings with { NotifyRollout = false }).ShouldNotify(rollout));
}));
tests.Add(("Upgrade baselines older records, persists a batch once and retries after failed save", async () =>
{
    var prior = new EventState { Latest = Event("prior"), ProcessedIds = ["prior"] };
    var store = new MemoryStore<EventState>(prior);
    var processor = new EventProcessor(store, prior);
    var initial = new RecordPage([Event("prior"), Event("unknown-old"), Event("archive", 5)], 1, true);
    Check((await processor.ProcessPageAsync(initial, true)).Count == 0 && processor.State.Latest?.Id == "prior");
    var shifted = new RecordPage([Event("prior"), Event("unknown-old"), Event("old-page-two")], 1, true);
    Check((await processor.ProcessPageAsync(shifted, true)).Count == 0);
    var next = new RecordPage([Event("both", 13), Event("card", 12), Event("prior")], 1, true);
    store.Fail = true;
    await Throws<IOException>(() => processor.ProcessPageAsync(next, true));
    Check(!processor.State.ProcessedIds.Contains("both") && processor.State.Latest?.Id == "prior");
    store.Fail = false;
    Check((await processor.ProcessPageAsync(next, true)).Select(item => item.Id).SequenceEqual(["both", "card"]));
    Check((await processor.ProcessPageAsync(next, true)).Count == 0 && processor.State.Latest?.Id == "both");
    Check((await processor.ProcessPageAsync(new RecordPage([], 1, false), true)).Count == 0 && processor.State.Latest?.Id == "both");
}));
tests.Add(("Paging shares the 60-call ledger without changing the latest event", async () =>
{
    var requests = new List<string>();
    using var http = new HttpClient(new FakeHandler((request, _) =>
    {
        requests.Add(request.RequestUri!.PathAndQuery);
        var json = requests.Count == 1 ? feed : feed.Replace("\"page\":1", "\"page\":2").Replace("2098685367058612394", "past");
        return Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) });
    }));
    var ledger = new RequestLedger { Requests = Enumerable.Repeat(DateTimeOffset.UtcNow, 58).ToList() };
    await using var service = Service(http, initial: ledger);
    await service.CheckAsync();
    var latest = service.Status.Latest;
    Check(latest is not null && (await service.GetHistoryAsync(2, default)).Items.Single().Id == "past");
    await service.CheckAsync();
    Check(service.Status.BlockedUntil.HasValue && service.Status.Latest == latest && requests.Count == 2);
    Check(requests[0].EndsWith("/records?kind=all&page=1&pageSize=10&lang=zh-CN") && requests[1].Contains("page=2"));
}));
tests.Add(("Closing history cancels its HTTP call and releases the gate for polling", async () =>
{
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    using var http = new HttpClient(new FakeHandler(async (request, token) =>
    {
        if (request.RequestUri!.Query.Contains("page=2"))
        {
            entered.SetResult();
            await Task.Delay(Timeout.Infinite, token);
        }
        return new HttpResponseMessage { Content = new StringContent(feed) };
    }));
    await using var service = Service(http);
    using var cts = new CancellationTokenSource();
    var history = service.GetHistoryAsync(2, cts.Token);
    await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
    await service.StartAsync();
    cts.Cancel();
    await Throws<OperationCanceledException>(() => history);
    await Until(() => service.Status.LastSuccess.HasValue);
    Check(service.Status.Latest?.Id == "2098685367058612394" && !service.Status.Error);
}));
tests.Add(("Statistics uses 90 Beijing dates and counts completed announcements with missing actual times", () =>
{
    var start = new DateTimeOffset(2026, 10, 2, 0, 0, 0, TimeSpan.FromHours(8));
    var now = start.AddDays(89).AddHours(12);
    var first = Event("first") with { EffectiveAt = start.ToUniversalTime() };
    var combined = Event("both") with { EffectiveAt = now, ResetType = "global_and_banked" };
    var statistics = new ResetStatistics([
        first, combined,
        Event("before") with { EffectiveAt = start.AddTicks(-1) },
        Event("future") with { EffectiveAt = now.AddSeconds(1) },
        Event("pending") with { Kind = "reset_scheduled", AnnouncedAt = now, EffectiveAt = now.AddDays(1) },
        Event("missing") with { AnnouncedAt = now.AddHours(-2) },
        Event("card") with { ResetType = "banked", EffectiveAt = now.AddHours(-1) },
        Event("duplicate") with { EffectiveAt = now }
    ], now);
    Check(statistics.Start == new DateOnly(2026, 10, 2) && statistics.Days[statistics.Start].Single().IsAutomatic);
    Check(statistics.ResetCount == 3 && statistics.CardCount == 2 && statistics.LastReset == now && statistics.LastCard == now);
    Check(statistics.ReferenceResetCount == 1 && statistics.ReferenceCardCount == 0 && !statistics.LastResetIsReference);
    Check(statistics.Minimum == TimeSpan.FromHours(2) && statistics.Maximum == now.AddHours(-2) - start &&
        statistics.Median == (now - start) / 2 && statistics.MinimumIsReference && statistics.MaximumIsReference && statistics.MedianIsReference);
    Check(statistics.Days[statistics.Today].Count() == 5);
    return Task.CompletedTask;
}));
tests.Add(("A dated completion supersedes a reference and future or undated records never inflate the totals", () =>
{
    var now = new DateTimeOffset(2026, 12, 30, 9, 50, 0, TimeSpan.FromHours(8));
    var reference = Event("announcement") with
    {
        AnnouncedAt = now.AddMinutes(-5),
        Raw = System.Text.Json.JsonSerializer.SerializeToElement(new { signalId = "same" })
    };
    var actual = reference with { Id = "actual", EffectiveAt = now.AddDays(-1) };
    var stats = new ResetStatistics([
        reference, actual, actual,
        Event("future") with { EffectiveAt = now.AddHours(1), AnnouncedAt = now },
        Event("future-post") with { AnnouncedAt = now.AddSeconds(1) },
        Event("no-date"),
        Event("preview") with { Kind = "reset_scheduled", AnnouncedAt = now },
        Event("too-old") with { EffectiveAt = now.AddDays(-100), AnnouncedAt = now }
    ], now);
    Check(stats.ResetCount == 1 && stats.ReferenceResetCount == 0 && stats.LastReset == actual.EffectiveAt);
    Check(!stats.Days[stats.Today].Any(entry => entry.IsAutomatic));
    return Task.CompletedTask;
}));
tests.Add(("Recent banked announcement and combined reference use Beijing dates and stable signal identities", () =>
{
    var now = new DateTimeOffset(2026, 12, 30, 9, 50, 0, TimeSpan.FromHours(8));
    var banked = Event("card") with
    {
        ResetType = "banked",
        AnnouncedAt = new DateTimeOffset(2026, 11, 26, 7, 26, 16, TimeSpan.Zero),
        Raw = System.Text.Json.JsonSerializer.SerializeToElement(new { signalId = "card-signal" })
    };
    var first = now.AddDays(-89).Date;
    var boundary = new DateTimeOffset(first, now.Offset).ToUniversalTime();
    var stats = new ResetStatistics([
        banked, banked with { Id = "replacement" },
        Event("old-card") with { ResetType = "banked", EffectiveAt = now.AddDays(-47) },
        Event("combined") with { ResetType = "global_and_banked", AnnouncedAt = boundary },
        Event("same-time") with { AnnouncedAt = boundary },
        Event("outside") with { AnnouncedAt = boundary.AddTicks(-1) }
    ], now);
    Check(stats.ResetCount == 2 && stats.ReferenceResetCount == 2 && stats.CardCount == 3 && stats.ReferenceCardCount == 2);
    Check(stats.LastCardIsReference && stats.LastCard?.Hour == 15 && stats.LastCard == banked.AnnouncedAt);
    Check(stats.Days[stats.Start].Count(entry => entry.IsAutomatic) == 2 && stats.LastResetIsReference);
    var latest = stats.Days[new DateOnly(2026, 11, 26)].Single();
    Check(latest.IsCard && latest.ActualTime is null && latest.ReferenceTime == banked.AnnouncedAt);
    return Task.CompletedTask;
}));
tests.Add(("Intervals include same-day resets, deduplicate signals and average the two middle durations", () =>
{
    var end = new DateTimeOffset(2026, 12, 30, 16, 0, 0, TimeSpan.Zero);
    var recent = Event("recent") with
    {
        EffectiveAt = end,
        Raw = System.Text.Json.JsonSerializer.SerializeToElement(new { signalId = "stable" })
    };
    var statistics = new ResetStatistics([
        recent, recent with { Id = "old-post", EffectiveAt = end.AddHours(-2) },
        Event("one") with { EffectiveAt = end.AddHours(-9) },
        Event("two") with { EffectiveAt = end.AddHours(-3) },
        Event("three") with { EffectiveAt = end.AddHours(-10) },
        Event("four") with { EffectiveAt = end.AddHours(-18) },
        Event("card") with { EffectiveAt = end.AddHours(-1), ResetType = "banked" }
    ], end);
    Check(statistics.ResetCount == 5 && statistics.Minimum == TimeSpan.FromHours(1) &&
        statistics.Maximum == TimeSpan.FromHours(8) && statistics.Median == TimeSpan.FromHours(4.5));
    Check(statistics.LastCard == end.AddHours(-1) && statistics.Today == new DateOnly(2026, 12, 31));
    return Task.CompletedTask;
}));
tests.Add(("Last actual time can precede the window, missing intervals stay unknown", () =>
{
    var now = DateTimeOffset.UtcNow;
    var statistics = new ResetStatistics([Event("old") with { EffectiveAt = now.AddDays(-100) }], now);
    Check(statistics.LastReset == now.AddDays(-100) && statistics.LastCard is null && statistics.ResetCount == 0);
    Check(statistics.Minimum is null && statistics.Maximum is null && statistics.Median is null);
    var empty = new ResetStatistics([], now);
    Check(empty.LastReset is null && empty.CardCount == 0 && !empty.Days.Any());
    return Task.CompletedTask;
}));
tests.Add(("Statistics queries both feeds and preserves the polling allowance", async () =>
{
    var queries = new List<string>();
    using var http = new HttpClient(new FakeHandler((request, _) =>
    {
        queries.Add(request.RequestUri!.Query);
        return Task.FromResult(new HttpResponseMessage { Content = new StringContent(feed) });
    }));
    var ledger = new RequestLedger { Requests = Enumerable.Repeat(DateTimeOffset.UtcNow, 46).ToList() };
    await using var service = Service(http, initial: ledger);
    await service.GetStatisticsPageAsync(1, false, default);
    await service.GetStatisticsPageAsync(1, true, default);
    await Throws<ApiException>(() => service.GetStatisticsPageAsync(1, true, default));
    Check(queries.Count == 2 && queries[0].Contains("kind=reset_completed") &&
        queries[1].Contains("kind=reset_scheduled") && queries.All(query => query.Contains("lang=zh-CN")));
    await service.CheckAsync();
    Check(queries.Count == 3 && service.Status.LastSuccess.HasValue);
}));
tests.Add(("Old settings preserve notification preferences and supply bounded repeat defaults", () =>
{
    var settings = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("""{"EnableSound":false,"AutoCloseNotificationSeconds":7}""")!;
    settings.Validate();
    Check(!settings.EnableSound && settings.AutoCloseNotificationSeconds == 7 && settings.EnableRepeatReminder);
    Check(settings.ReminderIntervalMinutes == 15 && settings.MaxReminderRepeats == 3 &&
        settings.CanRepeatReminder(2) && !settings.CanRepeatReminder(3));
    new AppSettings { ReminderIntervalMinutes = 1, MaxReminderRepeats = 1 }.Validate();
    new AppSettings { ReminderIntervalMinutes = 1440, MaxReminderRepeats = 99 }.Validate();
    return Task.CompletedTask;
}));
var failures = 0;
if (args.Contains("--live")) tests.Add(("Live official API via C# HttpClient", async () =>
{
    using var client = new HttpClient();
    var api = new ApiService(client, new("https://www.codexrunway.com/openapi/v1"), TimeSpan.FromSeconds(30));
    var result = await api.GetLatestAsync(); Check(result is not null && result.Kind == "reset_completed");
    Console.WriteLine($"LIVE id={result!.Id}, effectiveAt={result.EffectiveAt?.ToString("O") ?? "null"}, announcedAt={result.AnnouncedAt:O}");
}
    ));
tests.Add(("Virtual clock: five-minute interval, sleep recovery, no backlog", async () =>
{
    var clock = new TestClock(); int calls = 0;
    using var client = new HttpClient(new FakeHandler((_, _) => { Interlocked.Increment(ref calls); return Task.FromResult(new HttpResponseMessage() { Content = new StringContent(feed) }); }));
    await using var s = new MonitoringService(client, new(), new EventProcessor(new MemoryStore<EventState>(new()), new()), new MemoryStore<RequestLedger>(new()), new(), clock: clock);
    await s.StartAsync(); await Until(() => clock.PendingTimers > 0); Check(calls == 1);
    clock.Advance(TimeSpan.FromMinutes(4)); await Until(() => clock.PendingTimers > 0); Check(calls == 1);
    clock.Advance(TimeSpan.FromMinutes(1)); await Until(() => calls == 2 && clock.PendingTimers > 0);
    clock.Advance(TimeSpan.FromHours(12)); await Until(() => calls == 3 && clock.PendingTimers > 0); Check(calls == 3);
    await s.PauseAsync(); clock.Advance(TimeSpan.FromDays(1)); Check(calls == 3);
}
));
tests.Add(("Virtual clock: automatic poll recovers after 502", async () =>
{
    var clock = new TestClock(); int calls = 0;
    using var client = new HttpClient(new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(++calls == 1 ? HttpStatusCode.BadGateway : HttpStatusCode.OK) { Content = new StringContent(feed) })));
    await using var s = new MonitoringService(client, new(), new EventProcessor(new MemoryStore<EventState>(new()), new()), new MemoryStore<RequestLedger>(new()), new(), clock: clock);
    await s.StartAsync(); await Until(() => clock.PendingTimers > 0); Check(s.Status.Error);
    clock.Advance(TimeSpan.FromMinutes(5)); await Until(() => s.Status.LastSuccess.HasValue); Check(s.Status.Running && !s.Status.Error);
}
));
tests.Add(("Notification disabled still commits event and never replays it", async () =>
{
    int calls = 0, notices = 0; using var client = new HttpClient(new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage() { Content = new StringContent(feed.Replace("2098685367058612394", ++calls == 1 ? "baseline" : "new")) })));
    await using var s = new MonitoringService(client, new() { EnableNotification = false }, new EventProcessor(new MemoryStore<EventState>(new()), new()), new MemoryStore<RequestLedger>(new()), new());
    s.EventDetected += _ => notices++;
    await s.CheckAsync(); await s.CheckAsync(); await s.UpdateSettingsAsync(new() { EnableNotification = true }); await s.CheckAsync(); Check(notices == 0 && s.Status.Latest?.Id == "new");
}
));
tests.Add(("Log writer flushes app and error log without throwing", async () =>
{
    var dir = Path.Combine(Path.GetTempPath(), "MonitorLogTest-" + Guid.NewGuid());
    try
    {
        await using (var log = new LoggingService(dir))
        {
            log.Write("start");
            log.Write("failed", true);
            log.Enabled = false;
            log.Write("hidden");
        }

        var content = await File.ReadAllTextAsync(Directory.GetFiles(dir, "app.log", SearchOption.AllDirectories).Single());
        Check(content.Contains("start") && content.Contains("failed") && !content.Contains("hidden"));
        Check(File.ReadAllText(Directory.GetFiles(dir, "error.log", SearchOption.AllDirectories).Single()).Contains("failed"));
    }
    finally
    {
        if (Directory.Exists(dir))
            Directory.Delete(dir, true);
    }
}
));
tests.Add(("Three simulated days: 864 timer cycles without duplicate notification", async () =>
{
    var clock = new TestClock(); int calls = 0, notices = 0;
    using var client = new HttpClient(new FakeHandler((_, _) => { Interlocked.Increment(ref calls); return Task.FromResult(new HttpResponseMessage() { Content = new StringContent(feed) }); }));
    await using var s = new MonitoringService(client, new(), new EventProcessor(new MemoryStore<EventState>(new()), new()), new MemoryStore<RequestLedger>(new()), new(), clock: clock);
    s.EventDetected += _ => notices++;
    await s.StartAsync(); await Until(() => clock.PendingTimers > 0);
    for (var i = 1; i <= 864; i++) { clock.Advance(TimeSpan.FromMinutes(5)); var expected = i + 1; await Until(() => calls == expected && clock.PendingTimers > 0); }
    Check(calls == 865 && notices == 0 && s.Status.Running && !s.Status.Error);
}
));
foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine("PASS " + test.Name);
    }
    catch (Exception e)
    {
        failures++;
        Console.WriteLine("FAIL " + test.Name + ": " + e);
    }
}
Console.WriteLine($"{tests.Count - failures}/{tests.Count} passed");
return failures == 0 ? 0 : 1;

static void Check(bool value) { if (!value) throw new Exception("Assertion failed"); }
static async Task Until(Func<bool> condition) { using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3)); while (!condition()) await Task.Delay(10, timeout.Token); }
static async Task<T> Throws<T>(Func<Task> action)
    where T : Exception
{
    try
    {
        await action();
    }
    catch (T e)
    {
        return e;
    }

    throw new Exception("Expected " + typeof(T).Name);
}

sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{ protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct); }

sealed class MemoryStore<T>(T value) : IStateStore<T>
{
    public bool Fail { get; set; }
    public Task<T> LoadAsync(CancellationToken ct = default) => Task.FromResult(value);
    public Task SaveAsync(T next, CancellationToken ct = default) { if (Fail) throw new IOException("disk failure"); value = next; return Task.CompletedTask; }
}
