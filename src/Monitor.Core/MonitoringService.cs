namespace Monitor.Core;

public sealed record RequestLedger
{
    public List<DateTimeOffset> Requests { get; init; } = [];
    public DateTimeOffset? CooldownUntil { get; init; }
    public void Validate() { if (Requests is null || Requests.Count > 100) throw new ArgumentException("请求额度记录无效"); }
}
public sealed record MonitorStatus(bool Running = false, bool Busy = false, DateTimeOffset? LastCheck = null,
    DateTimeOffset? LastSuccess = null, DateTimeOffset? NextCheck = null, DateTimeOffset? BlockedUntil = null,
    string Message = "尚未检查", bool Error = false, ResetEvent? Latest = null)
{
    public IReadOnlySet<string> NotificationKeys { get; init; } = new HashSet<string>();
    public RecordPage? Recent { get; init; }
}

public sealed class MonitoringService : IAsyncDisposable
{
    public MonitoringService(HttpClient client, AppSettings settings, EventProcessor processor, IStateStore<RequestLedger> ledgerStore,
        RequestLedger ledger, Action<string, bool>? log = null, TimeProvider? clock = null)
    {
        settings.Validate(); ledger.Validate();
        this.client = client; this.settings = settings; this.processor = processor;
        this.ledgerStore = ledgerStore; this.ledger = ledger; this.log = log ?? ((_, _) => { }); this.clock = clock ?? TimeProvider.System;
        status = new MonitorStatus(Latest: processor.State.Latest) { Recent = processor.State.Recent };
    }

    private static readonly TimeSpan RequestWindow = TimeSpan.FromHours(1);
    private static readonly TimeSpan CooldownBoundaryMargin = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ResumeCheckInterval = TimeSpan.FromSeconds(30);

    private readonly HttpClient client;
    private AppSettings settings;
    private readonly EventProcessor processor;
    private readonly IStateStore<RequestLedger> ledgerStore;
    private RequestLedger ledger;
    private readonly Action<string, bool> log;
    private readonly TimeProvider clock;
    private readonly SemaphoreSlim checkGate = new(1, 1);
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private readonly object sync = new();
    private readonly CancellationTokenSource shutdown = new();
    private CancellationTokenSource? loopCancellation;
    private CancellationTokenSource? activeRequest;
    private Task loop = Task.CompletedTask;
    private MonitorStatus status;
    private bool disposed;
    public MonitorStatus Status => Volatile.Read(ref status);
    public event Action<MonitorStatus>? StatusChanged;
    public event Action<ResetEvent>? EventDetected;

    private void Change(Func<MonitorStatus, MonitorStatus> update)
    {
        MonitorStatus snapshot;
        lock (sync) { status = update(status); snapshot = status; }
        try
        {
            StatusChanged?.Invoke(snapshot);
        }
        catch (Exception e)
        {
            log("状态展示失败：" + e, true);
        }
    }

    public Task CheckAsync(CancellationToken ct = default)
    {
        return CheckCoreAsync(0, ct);
    }

    private async Task CheckCoreAsync(int waitMilliseconds, CancellationToken ct)
    {
        if (disposed || !await checkGate.WaitAsync(waitMilliseconds, ct).ConfigureAwait(false))
        {
            return;
        }
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct, shutdown.Token);
        lock (sync)
        {
            activeRequest = request;
        }
        try
        {
            request.Token.ThrowIfCancellationRequested();
            Change(s => s with { Busy = true });
            var blocked = await ReserveRequestAsync(request.Token).ConfigureAwait(false);
            if (blocked.HasValue)
            {
                Change(s => s with { BlockedUntil = blocked, Message = $"请求冷却中，可检查时间：{blocked.Value.ToLocalTime():HH:mm:ss}", Error = false });
                return;
            }
            Change(s => s with { LastCheck = clock.GetUtcNow(), BlockedUntil = null, Message = "正在检查…", Error = false });
            log("发起 API 请求 GET /records?kind=all&page=1&pageSize=10&lang=zh-CN", false);
            var page = await CreateApi().GetPageAsync(1, request.Token).ConfigureAwait(false);
            request.Token.ThrowIfCancellationRequested();
            var notices = await processor.ProcessPageAsync(page, settings.FirstRunSilent, request.Token).ConfigureAwait(false);
            var message = notices.Count > 0 ? $"检测到 {notices.Count} 条新动态" :
                page.Items.Length == 0 ? "连接正常，暂无公开记录" : "连接正常，已同步最新动态";
            log("HTTP 200，" + message, false);
            foreach (var removed in page.Items.Except(processor.State.Recent!.Items))
            {
                log($"事件 ID {removed.Id}，阶段 {removed.Stage}，不弹窗：已有对应完成记录", false);
            }
            Change(s => s with
            {
                NotificationKeys = processor.State.NotificationKeys,
                LastSuccess = clock.GetUtcNow(), Latest = processor.State.Latest, Recent = processor.State.Recent,
                Error = false, Message = message
            });
            foreach (var value in notices)
            {
                if (!settings.ShouldNotify(value))
                {
                    continue;
                }
                try
                {
                    EventDetected?.Invoke(value);
                }
                catch (Exception e)
                {
                    log("通知派发失败：" + e, true);
                }
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            Change(s => s with { Message = "检查已取消", Error = false });
            log("检查已取消", false);
        }
        catch (Exception e)
        {
            if (e is ApiException { StatusCode: 429 } limited)
            {
                await ApplyCooldownAsync(limited).ConfigureAwait(false);
            }

            var message = e switch
            {
                ApiException => e.Message,
                TimeoutException => "请求超时，等待下次检查",
                HttpRequestException => "网络连接失败，等待下次检查",
                IOException or UnauthorizedAccessException => "本地状态保存失败，请检查磁盘与权限",
                _ => "检查失败：" + e.GetType().Name
            };
            Change(s => s with { Message = message, Error = true });
            log(message + " [" + e + "]", true);
        }
        finally
        {
            lock (sync)
            {
                activeRequest = null;
            }
            Change(s => s with { Busy = false });
            checkGate.Release();
        }
    }

    private ApiService CreateApi()
    {
        return new ApiService(client, new Uri(settings.ApiBaseUrl), TimeSpan.FromSeconds(settings.RequestTimeoutSeconds));
    }

    private async Task<DateTimeOffset?> ReserveRequestAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var recent = ledger.Requests.Where(t => t > now - RequestWindow).Order().ToList();
        var blocked = ledger.CooldownUntil;
        if (recent.Count >= AppSettings.RequestsPerHour && (blocked is null || recent[0] + RequestWindow + CooldownBoundaryMargin > blocked))
        {
            blocked = recent[0] + RequestWindow + CooldownBoundaryMargin;
        }
        if (blocked > now)
        {
            return blocked;
        }

        recent.Add(now);
        var reserved = new RequestLedger
        {
            Requests = recent
        };
        // 先持久化本次额度占用再请求网络；重启后也不能重复使用已消耗的额度。
        await ledgerStore.SaveAsync(reserved, ct).ConfigureAwait(false);
        ledger = reserved;
        return null;
    }

    private async Task ApplyCooldownAsync(ApiException limited)
    {
        ledger = ledger with
        {
            CooldownUntil = clock.GetUtcNow() + (limited.RetryAfter ?? TimeSpan.FromMinutes(5))
        };
        Change(s => s with { BlockedUntil = ledger.CooldownUntil });
        try
        {
            await ledgerStore.SaveAsync(ledger, shutdown.Token).ConfigureAwait(false);
        }
        catch (Exception saveError)
        {
            log("限流状态保存失败：" + saveError, true);
        }
    }

    // 翻页共用同一请求锁、滚动额度与冷却记录，历史结果不进入监控基线或通知队列。
    public Task<RecordPage> GetHistoryAsync(int page, CancellationToken ct)
    {
        return ReadPageAsync(page, null, ct);
    }

    public Task<RecordPage> GetStatisticsPageAsync(int page, bool schedules, CancellationToken ct)
    {
        // 综合列表省略已兑现的预告。分别读取两类记录，保留核实时间和关联原帖。
        return ReadPageAsync(page, schedules, ct);
    }

    private async Task<RecordPage> ReadPageAsync(int page, bool? schedules, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ObjectDisposedException.ThrowIf(disposed, this);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct, shutdown.Token);
        await checkGate.WaitAsync(request.Token).ConfigureAwait(false);
        try
        {
            lock (sync)
            {
                activeRequest = request;
            }
            // 统计会连续翻页，按当前轮询频率预留一小时的自动检查额度。
            if (schedules.HasValue)
            {
                var cutoff = clock.GetUtcNow() - RequestWindow;
                var reserve = (int)Math.Ceiling(RequestWindow.TotalMinutes / settings.CheckIntervalMinutes);
                if (ledger.Requests.Count(time => time > cutoff) >= AppSettings.RequestsPerHour - reserve)
                {
                    throw new ApiException("已为自动检查预留请求额度，请稍后再刷新统计。");
                }
            }
            var blocked = await ReserveRequestAsync(request.Token).ConfigureAwait(false);
            if (blocked.HasValue)
            {
                throw new ApiException($"请求冷却中，请在 {blocked.Value.ToLocalTime():HH:mm:ss} 后重试");
            }
            var api = CreateApi();
            return schedules.HasValue
                ? await api.GetStatisticsPageAsync(page, schedules.Value, request.Token).ConfigureAwait(false)
                : await api.GetPageAsync(page, request.Token).ConfigureAwait(false);
        }
        catch (ApiException error) when (error.StatusCode == 429)
        {
            await ApplyCooldownAsync(error).ConfigureAwait(false);
            throw;
        }
        finally
        {
            lock (sync)
            {
                activeRequest = null;
            }
            checkGate.Release();
        }
    }

    public async Task StartAsync()
    {
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!disposed && !Status.Running)
                StartCore();
        }
        finally
        {
            lifecycle.Release();
        }
    }
    private void StartCore()
    {
        loopCancellation = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
        var token = loopCancellation.Token;
        Change(s => s with { Running = true });
        log("开始监控", false);
        // 保留独立调度任务，避免启动时同步完成的阶段阻塞 UI；暂停与退出必须等待该任务结束。
        loop = Task.Run(() => LoopAsync(token), CancellationToken.None);
    }
    private async Task LoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // 定时轮询遇到用户翻页时等待本次查询结束，避免丢掉本轮检查。
                await CheckCoreAsync(Timeout.Infinite, ct).ConfigureAwait(false);
                var next = clock.GetUtcNow().AddMinutes(settings.CheckIntervalMinutes);
                if (Status.BlockedUntil > next)
                    next = Status.BlockedUntil.Value;
                Change(s => s with { NextCheck = next });
                // 分段等待以便 Windows 从睡眠恢复后重新核对墙上时间，不补发睡眠期间的轮询。
                while (next > clock.GetUtcNow())
                {
                    var delay = next - clock.GetUtcNow();
                    if (delay <= TimeSpan.Zero)
                        break;
                    await Task.Delay(delay < ResumeCheckInterval ? delay : ResumeCheckInterval, clock, ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 暂停和退出主动取消调度，记录正常结束而不标记网络故障。
            log("监控调度已取消", false);
        }
        catch (Exception e)
        {
            Change(s => s with { Error = true, Message = "调度失败，请重新开始监控", Running = false });
            log("调度异常：" + e, true);
        }
    }
    public async Task PauseAsync()
    {
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            await PauseCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            lifecycle.Release();
        }
    }
    private async Task PauseCoreAsync()
    {
        loopCancellation?.Cancel();
        lock (sync) activeRequest?.Cancel();
        await loop.ConfigureAwait(false);
        await checkGate.WaitAsync().ConfigureAwait(false);
        checkGate.Release();
        loopCancellation?.Dispose(); loopCancellation = null;
        Change(s => s with { Running = false, NextCheck = null });
        log("暂停监控", false);
    }
    public async Task UpdateSettingsAsync(AppSettings value)
    {
        value.Validate();
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            var running = Status.Running;
            await PauseCoreAsync().ConfigureAwait(false);
            settings = value;
            if (running && !disposed)
                StartCore();
        }
        finally
        {
            lifecycle.Release();
        }
    }
    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true; shutdown.Cancel();
        await PauseAsync().ConfigureAwait(false);
        shutdown.Dispose();
    }
}
