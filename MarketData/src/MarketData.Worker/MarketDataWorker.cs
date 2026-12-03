using MarketData.Abstractions;
using MarketData.Adapters.Ctp;
using MarketData.Aggregation;
using MarketData.Archive.Parquet;
using MarketData.Core;
using MarketData.Persistence.DuckDB;
using MarketData.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MarketData.Worker;

public sealed class MarketDataWorker : BackgroundService
{
    private readonly WorkerOptions _options;
    private readonly WorkerHealth _health;
    private readonly ILogger<MarketDataWorker> _logger;
    private readonly IHostEnvironment _environment;
    private DuckDbRawMarketDataStore? _store;
    private RawMarketDataWriter? _writer;
    private MinuteBarWriter? _barWriter;
    private WorkerEventRouter? _router;
    private FtdcTdSession? _tradingSession;
    private readonly List<ReconnectController> _marketControllers = [];

    public MarketDataWorker(
        IOptions<WorkerOptions> options,
        WorkerHealth health,
        ILogger<MarketDataWorker> logger,
        IHostEnvironment environment)
    {
        _options = options.Value;
        _health = health;
        _logger = logger;
        _environment = environment;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Exception? executionFailure = null;
        try
        {
            ResolveRelativePaths();
            _store = new DuckDbRawMarketDataStore(_options.DatabasePath);
            await _store.OpenAsync(stoppingToken);
            var checkpoint = await _store.GetCheckpointAsync(stoppingToken);
            var settings = WorkerOptionsLoader.CreateCtpSettings(_options);
            var catalog = new InstrumentCatalog();
            var flowRoot = Path.Combine(
                Path.GetTempPath(),
                "MarketData.Worker",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(flowRoot);
            var plan = await DiscoverSubscriptionPlanAsync(
                settings,
                catalog,
                Path.Combine(flowRoot, "td"),
                stoppingToken);
            _logger.LogInformation(
                "Discovered {Count} configured instruments.",
                plan.Count);
            var recovery = new WorkerRecoveryService(
                catalog,
                _store,
                _store,
                _store);
            var recoveredBars = await recovery.RecoverAsync(
                plan,
                DateTimeOffset.Now.AddDays(-2),
                DateTimeOffset.Now.AddMinutes(1),
                stoppingToken);
            _logger.LogInformation(
                "Startup recovery rebuilt {Count} minute bars.",
                recoveredBars);

            _writer = new RawMarketDataWriter(
                _store,
                "FtdcNet.CTP 1.5.0",
                _options.RawQueueCapacity,
                _options.BatchSize,
                disposeStore: false);
            _barWriter = new MinuteBarWriter(
                _store,
                _store,
                _options.BarQueueCapacity,
                Math.Max(1, _options.BatchSize / 10));
            using var eventHub = new MarketEventHub(_options.RawQueueCapacity);
            var router = new WorkerEventRouter(
                _writer,
                _barWriter,
                eventHub,
                catalog);
            _router = router;
            await recovery.HydrateAsync(
                router.Aggregator,
                plan,
                DateTimeOffset.Now.AddDays(-2),
                DateTimeOffset.Now,
                stoppingToken);
            long lastTickTicks = DateTimeOffset.MinValue.Ticks;
            long lastBarTicks = DateTimeOffset.MinValue.Ticks;
            var archive = new ParquetArchive(_options.ArchivePath);
            var archiveService = new WorkerArchiveService(
                _store,
                _store,
                _store,
                archive);
            var archiveTime = TimeOnly.Parse(_options.ArchiveSchedule);
            DateOnly? archivedThrough = null;
            _health.SetExpectedShardCount(
                plan.Select(item => item.ShardIndex).Distinct().Count());
            foreach (var shard in plan.GroupBy(item => item.ShardIndex))
            {
                var shardItems = shard.ToArray();
                var generation = 0;
                var controller = new ReconnectController(
                    () => new CtpMarketDataSession(
                        settings,
                        Path.Combine(
                            flowRoot,
                            $"md-{shard.Key}-{Interlocked.Increment(ref generation)}"),
                        catalog,
                        reason =>
                        {
                            _health.IncrementRejectedSnapshot();
                            _logger.LogWarning(
                                "Rejected market-data snapshot on shard {Shard}: {Reason}",
                                shard.Key,
                                reason);
                        }),
                    new ExponentialBackoff(
                        TimeSpan.FromMilliseconds(
                            _options.ReconnectInitialMilliseconds),
                        TimeSpan.FromMilliseconds(
                            _options.ReconnectMaximumMilliseconds)),
                    changed =>
                    {
                        _health.SetConnection(shard.Key, changed);
                        if (changed.Reason is not null)
                        {
                            _logger.LogWarning(
                                "Market-data shard {Shard} is {State}: {Reason}",
                                shard.Key,
                                changed.State,
                                changed.Reason);
                        }

                        if (changed.State == SessionConnectionState.Reconnecting)
                        {
                            foreach (var item in shardItems)
                            {
                                router.ResetCumulativeBaseline(
                                    item.Definition.Id);
                            }
                        }
                    },
                    marketEvent =>
                    {
                        Interlocked.Exchange(
                            ref lastTickTicks,
                            marketEvent.Header.ExchangeTime.UtcTicks);
                        router.Route(marketEvent);
                        if (_barWriter.GetMetrics().Written > 0)
                        {
                            Interlocked.Exchange(
                                ref lastBarTicks,
                                marketEvent.Header.ExchangeTime.UtcTicks);
                        }
                    });
                foreach (var item in shardItems)
                {
                    controller.AddSubscription(item.Contract.InstrumentId);
                }

                _marketControllers.Add(controller);
                await controller.StartAsync(stoppingToken);
            }

            _health.SetPersistence(
                checkpoint ?? 0,
                0,
                0);
            while (!stoppingToken.IsCancellationRequested)
            {
                var metrics = _writer.GetMetrics();
                var barMetrics = _barWriter.GetMetrics();
                if (metrics.Failure is not null)
                {
                    throw metrics.Failure;
                }

                if (barMetrics.Failure is not null)
                {
                    throw barMetrics.Failure;
                }

                if (metrics.Dropped != 0 || barMetrics.Dropped != 0)
                {
                    throw new IOException(
                        "A market-data queue reported a dropped item.");
                }

                _health.SetPersistence(
                    await _store.GetCheckpointAsync(stoppingToken) ?? 0,
                    metrics.Written + barMetrics.Written,
                    metrics.Dropped + barMetrics.Dropped);
                _health.SetPipeline(
                    plan.Count,
                    metrics.QueueDepth,
                    barMetrics.QueueDepth,
                    FromUtcTicks(
                        Interlocked.Read(ref lastTickTicks)),
                    FromUtcTicks(
                        Interlocked.Read(ref lastBarTicks)));
                await _health.WriteAsync(_options.HealthPath, stoppingToken);
                var localNow = DateTimeOffset.Now;
                var candidateDay = DateOnly.FromDateTime(
                    localNow.Date.AddDays(-1));
                if (TimeOnly.FromDateTime(localNow.DateTime) >= archiveTime &&
                    archivedThrough != candidateDay)
                {
                    var partitionCount = await archiveService.ArchiveDayAsync(
                        plan,
                        candidateDay,
                        stoppingToken);
                    if (partitionCount > 0)
                    {
                        archivedThrough = candidateDay;
                        _health.SetArchivedDay(candidateDay);
                        _logger.LogInformation(
                            "Archived trading day {TradingDay} into {Partitions} partitions.",
                            candidateDay,
                            partitionCount);
                    }
                }

                await Task.Delay(
                    TimeSpan.FromSeconds(_options.HealthIntervalSeconds),
                    stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            executionFailure = exception;
            _health.SetFailure(exception);
            await _health.WriteAsync(_options.HealthPath, CancellationToken.None);
            throw;
        }
        finally
        {
            Exception? cleanupFailure = null;
            foreach (var controller in _marketControllers)
            {
                try
                {
                    await controller.StopAsync();
                }
                catch (Exception exception)
                {
                    cleanupFailure ??= exception;
                    _logger.LogError(
                        exception,
                        "Failed to stop a market-data controller cleanly.");
                }
                try
                {
                    await controller.DisposeAsync();
                }
                catch (Exception exception)
                {
                    cleanupFailure ??= exception;
                    _logger.LogError(
                        exception,
                        "Failed to dispose a market-data controller cleanly.");
                }
            }

            try
            {
                _tradingSession?.Dispose();
                if (_barWriter is not null)
                {
                    try
                    {
                        _router?.Flush();
                    }
                    finally
                    {
                        await _barWriter.DisposeAsync();
                    }
                }
            }
            catch (Exception exception)
            {
                cleanupFailure ??= exception;
                _logger.LogError(exception, "Failed to drain minute-bar data.");
            }

            try
            {
                if (_writer is not null)
                {
                    await _writer.DisposeAsync();
                }
            }
            catch (Exception exception)
            {
                cleanupFailure ??= exception;
                _logger.LogError(exception, "Failed to drain raw market data.");
            }

            try
            {
                if (_store is not null)
                {
                    await _store.DisposeAsync();
                }
            }
            catch (Exception exception)
            {
                cleanupFailure ??= exception;
                _logger.LogError(exception, "Failed to close the market-data store.");
            }

            if (cleanupFailure is not null)
            {
                _health.SetFailure(cleanupFailure);
                await _health.WriteAsync(
                    _options.HealthPath,
                    CancellationToken.None);
                if (executionFailure is null)
                {
                    throw new InvalidOperationException(
                        "Worker cleanup failed.",
                        cleanupFailure);
                }
            }
        }
    }

    private void ResolveRelativePaths()
    {
        _options.DatabasePath = ResolvePath(_options.DatabasePath);
        _options.HealthPath = ResolvePath(_options.HealthPath);
        _options.ArchivePath = ResolvePath(_options.ArchivePath);
        if (!string.IsNullOrWhiteSpace(_options.ContractCachePath))
        {
            _options.ContractCachePath =
                ResolvePath(_options.ContractCachePath);
        }
    }

    private string ResolvePath(string path) =>
        WorkerOptionsLoader.ResolvePath(
            _environment.ContentRootPath,
            path);

    private async ValueTask<IReadOnlyList<SubscriptionPlanItem>>
        DiscoverSubscriptionPlanAsync(
            CtpSettings settings,
            InstrumentCatalog catalog,
            string flowPath,
            CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(flowPath);
        _tradingSession = new FtdcTdSession(settings, flowPath);
        using var loginTimeout = new CancellationTokenSource(
            TimeSpan.FromMinutes(1));
        using var login = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            loginTimeout.Token);
        await _tradingSession.ConnectAsync(login.Token);
        var discovered = new List<CtpInstrument>();
        var cachePath = WorkerOptionsLoader.ResolveContractCachePath(_options);
        if (!string.IsNullOrWhiteSpace(cachePath) &&
            !Path.IsPathRooted(cachePath))
        {
            cachePath = WorkerOptionsLoader.ResolvePath(
                _environment.ContentRootPath,
                cachePath);
        }

        IReadOnlyList<CtpInstrument>? cached = null;
        foreach (var requested in WorkerOptionsLoader.NormalizeInstruments(_options))
        {
            CtpInstrument? match = null;
            foreach (var candidate in
                WorkerOptionsLoader.GetInstrumentQueryCandidates(requested))
            {
                match = await QueryContractWithRetryAsync(
                    requested,
                    candidate,
                    cancellationToken);
                if (match is not null)
                {
                    break;
                }
            }

            if (match is null)
            {
                if (_options.AllowContractCacheFallback &&
                    !string.IsNullOrWhiteSpace(cachePath))
                {
                    if (!File.Exists(cachePath))
                    {
                        throw new InvalidOperationException(
                            $"Contract cache was not found: {cachePath}");
                    }

                    cached ??= WorkerOptionsLoader.LoadCachedContracts(cachePath);
                    match = cached.FirstOrDefault(instrument =>
                        WorkerSubscriptionPlanner.Matches(
                            requested,
                            instrument));
                    if (match is not null)
                    {
                        _logger.LogWarning(
                            "TD discovery for {Instrument} returned no contract; " +
                            "using validated local contract cache.",
                            requested);
                    }
                }
            }

            if (match is null)
            {
                throw new InvalidOperationException(
                    $"Instrument '{requested}' was not returned by TD discovery.");
            }

            discovered.Add(match);
        }

        return new WorkerSubscriptionPlanner(catalog).Build(
            _options.Instruments,
            discovered,
            _options.MdShards);
    }

    private async ValueTask<CtpInstrument?> QueryContractWithRetryAsync(
        string requested,
        string candidate,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                using var queryTimeout = new CancellationTokenSource(
                    TimeSpan.FromSeconds(60));
                using var query = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken,
                    queryTimeout.Token);
                var matches = await _tradingSession!.QueryFuturesAsync(
                    query.Token,
                    candidate);
                var match = matches.FirstOrDefault(instrument =>
                    instrument.Expiry.HasValue &&
                    string.Equals(
                        CtpSymbolMapper.CanonicalSymbol(
                            instrument.ExchangeId,
                            instrument.InstrumentId,
                            instrument.Expiry.Value),
                        CtpSymbolMapper.CanonicalSymbol(
                            instrument.ExchangeId,
                            requested,
                            instrument.Expiry.Value),
                        StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                {
                    return match;
                }
            }
            catch (OperationCanceledException) when (
                !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(
                    "TD query for {Instrument} timed out on attempt {Attempt}.",
                    candidate,
                    attempt);
            }

            if (attempt < 3)
            {
                await Task.Delay(
                    TimeSpan.FromSeconds(2 * attempt),
                    cancellationToken);
            }
        }

        return null;
    }

    private static DateTimeOffset? FromUtcTicks(long ticks) =>
        ticks == DateTimeOffset.MinValue.Ticks
            ? null
            : new DateTimeOffset(ticks, TimeSpan.Zero);
}
