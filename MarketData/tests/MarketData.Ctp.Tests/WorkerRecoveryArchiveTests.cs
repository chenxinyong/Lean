using MarketData.Abstractions;
using MarketData.Adapters.Ctp;
using MarketData.Archive.Parquet;
using MarketData.Core;
using MarketData.Persistence.DuckDB;
using MarketData.Worker;
using MarketData.Storage;
using NUnit.Framework;

namespace MarketData.Ctp.Tests;

public sealed class WorkerRecoveryArchiveTests
{
    private string _directory = null!;

    [SetUp]
    public void SetUp()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "MarketData.Worker.Recovery",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [Test]
    public async Task RecoversMinuteBarsFromRawEvents()
    {
        var databasePath = Path.Combine(_directory, "market.duckdb");
        var (catalog, plan) = CreatePlan();
        var start = new DateTimeOffset(
            2026,
            12,
            3,
            9,
            0,
            0,
            TimeSpan.FromHours(8));
        var events = new[]
        {
            Trade(plan[0].Definition.Id, 1, start, 100m, 1_000, 100_000m),
            Trade(plan[0].Definition.Id, 2, start.AddSeconds(30), 101m, 1_005, 100_505m),
            Trade(plan[0].Definition.Id, 3, start.AddMinutes(1), 102m, 1_010, 101_010m)
        };
        await using var store = new DuckDbRawMarketDataStore(databasePath);
        await store.WriteRawBatchAsync(events, CancellationToken.None);

        var rebuilt = await new WorkerRecoveryService(
            catalog,
            store,
            store,
            store).RecoverAsync(
                plan,
                start,
                start.AddMinutes(2),
                CancellationToken.None);
        var bars = new List<MarketBar>();
        await foreach (var bar in store.ReadMinuteBarsAsync(
            plan[0].Definition.Id,
            start,
            start.AddMinutes(2),
            CancellationToken.None))
        {
            bars.Add(bar);
        }

        Assert.That(rebuilt, Is.EqualTo(2));
        Assert.That(bars, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task ArchivesCompletedTradingDayAndVerifiesCatalog()
    {
        var databasePath = Path.Combine(_directory, "market.duckdb");
        var archivePath = Path.Combine(_directory, "archive");
        var (_, plan) = CreatePlan();
        var tradingDay = new DateOnly(2026, 12, 3);
        var start = new DateTimeOffset(
            2026,
            12,
            2,
            21,
            0,
            0,
            TimeSpan.FromHours(8));
        await using var store = new DuckDbRawMarketDataStore(databasePath);
        await store.WriteRawBatchAsync(
            new[] { Trade(
                plan[0].Definition.Id,
                1,
                start,
                100m,
                1_000,
                100_000m) },
            CancellationToken.None);
        await store.UpsertMinuteBarsAsync(
            new[]
            {
                Bar(plan[0].Definition.Id, start, tradingDay)
            },
            CancellationToken.None);
        var archive = new ParquetArchive(archivePath);
        var partitions = await new WorkerArchiveService(
            store,
            store,
            store,
            archive).ArchiveDayAsync(
                plan,
                tradingDay,
                CancellationToken.None);

        Assert.That(partitions, Is.GreaterThanOrEqualTo(2));
        Assert.That(
            await archive.VerifyAsync(CancellationToken.None),
            Is.True);
    }

    [Test]
    public async Task RouterFansOutRawBarsAndConsumerEvents()
    {
        var (catalog, plan) = CreatePlan();
        var databasePath = Path.Combine(_directory, "router.duckdb");
        await using var store = new DuckDbRawMarketDataStore(databasePath);
        await using var rawWriter = new RawMarketDataWriter(
            store,
            "ctp-test",
            queueCapacity: 20,
            batchSize: 2,
            disposeStore: false);
        await using var barWriter = new MinuteBarWriter(
            store,
            store,
            queueCapacity: 20,
            batchSize: 2);
        using var hub = new MarketEventHub(20);
        using var subscription = hub.Subscribe(
            plan[0].Definition.Id,
            MarketEventKind.Trade);
        var router = new WorkerEventRouter(
            rawWriter,
            barWriter,
            hub,
            catalog);
        var start = new DateTimeOffset(
            2026,
            12,
            3,
            9,
            0,
            0,
            TimeSpan.FromHours(8));
        router.Route(Trade(
            plan[0].Definition.Id,
            1,
            start,
            100m,
            1_000,
            100_000m).Event);
        router.Route(Trade(
            plan[0].Definition.Id,
            2,
            start.AddSeconds(30),
            101m,
            1_005,
            100_505m).Event);
        router.Route(Trade(
            plan[0].Definition.Id,
            3,
            start.AddMinutes(1),
            102m,
            1_010,
            101_010m).Event);
        router.Flush();
        await using var reader = subscription.ReadAllAsync(
            CancellationToken.None).GetAsyncEnumerator();
        Assert.That(await reader.MoveNextAsync(), Is.True);

        await barWriter.DisposeAsync();
        await rawWriter.DisposeAsync();
        var bars = new List<MarketBar>();
        await foreach (var bar in store.ReadMinuteBarsAsync(
            plan[0].Definition.Id,
            start,
            start.AddMinutes(2),
            CancellationToken.None))
        {
            bars.Add(bar);
        }

        var raw = new List<RawMarketDataRecord>();
        await foreach (var record in store.ReplayAsync(
            plan[0].Definition.Id,
            start,
            start.AddMinutes(2),
            CancellationToken.None))
        {
            raw.Add(record);
        }

        Assert.That(raw, Has.Count.EqualTo(3));
        Assert.That(bars, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task HydratesActiveMinuteAcrossRestart()
    {
        var (catalog, plan) = CreatePlan();
        var databasePath = Path.Combine(_directory, "hydrate.duckdb");
        var start = new DateTimeOffset(
            2026,
            12,
            3,
            9,
            0,
            0,
            TimeSpan.FromHours(8));
        var records = new[]
        {
            Trade(
                plan[0].Definition.Id,
                1,
                start.AddSeconds(-1),
                99m,
                995,
                99_505m),
            Trade(
                plan[0].Definition.Id,
                2,
                start.AddSeconds(30),
                101m,
                1_000,
                101_000m)
        };
        await using var store = new DuckDbRawMarketDataStore(databasePath);
        await store.WriteRawBatchAsync(records, CancellationToken.None);
        await store.UpsertMinuteBarsAsync(
            new[]
            {
                Bar(
                    plan[0].Definition.Id,
                    start,
                    new DateOnly(2026, 12, 3)) with
                {
                    Revision = 2
                }
            },
            CancellationToken.None);
        var aggregator = new MarketData.Aggregation.MinuteBarAggregator(catalog);
        await new WorkerRecoveryService(
            catalog,
            store,
            store,
            store).HydrateAsync(
                aggregator,
                plan,
                start,
                start.AddSeconds(50),
                CancellationToken.None);
        aggregator.TryProcess(
            Trade(
                plan[0].Definition.Id,
                3,
                start.AddSeconds(45),
                102m,
                1_005,
                101_505m).Event,
            out _);

        var bar = aggregator.Flush().Single();

        Assert.That(bar.Volume, Is.EqualTo(5m));
        Assert.That(bar.Open, Is.EqualTo(101m));
        Assert.That(bar.Close, Is.EqualTo(102m));
        Assert.That(bar.TradeCount, Is.EqualTo(2));
        Assert.That(bar.Revision, Is.EqualTo(2));
    }

    private static (InstrumentCatalog Catalog, IReadOnlyList<SubscriptionPlanItem> Plan)
        CreatePlan()
    {
        var catalog = new InstrumentCatalog();
        var planner = new WorkerSubscriptionPlanner(catalog);
        var contract = new CtpInstrument(
            "rb2612",
            "SHFE",
            true,
            "Futures",
            1m,
            10,
            new DateOnly(2026, 12, 15));
        return (catalog, planner.Build(["rb2612"], [contract], 1));
    }

    private static RawMarketDataRecord Trade(
        InstrumentId instrument,
        long sequence,
        DateTimeOffset time,
        decimal price,
        long cumulativeVolume,
        decimal cumulativeTurnover) =>
        new(
            new MarketDataEnvelope(
                new MarketEventHeader(
                    instrument,
                    time,
                    time.ToUniversalTime(),
                    sequence,
                    MarketEventKind.Trade,
                    "test",
                    DataQuality.Complete),
                new TradeEvent(
                    price,
                    0,
                    cumulativeVolume,
                    cumulativeTurnover,
                    TradeDirection.Unknown)),
            1,
            "test",
            "ctp-test");

    private static MarketBar Bar(
        InstrumentId instrument,
        DateTimeOffset start,
        DateOnly tradingDay) =>
        new(
            instrument,
            BarResolution.Minute,
            tradingDay,
            "Night",
            start,
            start.AddMinutes(1),
            100m,
            101m,
            99m,
            100m,
            5m,
            500m,
            1,
            50_000m,
            98m,
            true,
            true,
            false,
            0,
            DataQuality.Complete,
            1);
}
