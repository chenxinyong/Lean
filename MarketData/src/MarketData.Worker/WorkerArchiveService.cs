using MarketData.Abstractions;
using MarketData.Archive.Parquet;

namespace MarketData.Worker;

public sealed class WorkerArchiveService
{
    private static readonly BarResolution[] Resolutions =
    [
        BarResolution.Minute,
        BarResolution.ThreeMinutes,
        BarResolution.FiveMinutes,
        BarResolution.FifteenMinutes,
        BarResolution.ThirtyMinutes,
        BarResolution.Hour,
        BarResolution.Day
    ];

    private readonly IRawMarketDataStore _rawStore;
    private readonly IMinuteBarStore _minuteStore;
    private readonly IDerivedBarStore _derivedStore;
    private readonly ParquetArchive _archive;

    public WorkerArchiveService(
        IRawMarketDataStore rawStore,
        IMinuteBarStore minuteStore,
        IDerivedBarStore derivedStore,
        ParquetArchive archive)
    {
        _rawStore = rawStore ?? throw new ArgumentNullException(nameof(rawStore));
        _minuteStore = minuteStore ?? throw new ArgumentNullException(nameof(minuteStore));
        _derivedStore = derivedStore ?? throw new ArgumentNullException(nameof(derivedStore));
        _archive = archive ?? throw new ArgumentNullException(nameof(archive));
    }

    public async ValueTask<int> ArchiveDayAsync(
        IReadOnlyCollection<SubscriptionPlanItem> plan,
        DateOnly tradingDay,
        CancellationToken cancellationToken)
    {
        var start = new DateTimeOffset(
            tradingDay.AddDays(-1).ToDateTime(
                new TimeOnly(20, 0),
                DateTimeKind.Unspecified),
            TimeSpan.FromHours(8));
        var end = new DateTimeOffset(
            tradingDay.ToDateTime(new TimeOnly(16, 0), DateTimeKind.Unspecified),
            TimeSpan.FromHours(8));
        var partitions = 0;
        foreach (var item in plan)
        {
            var raw = new List<RawMarketDataRecord>();
            await foreach (var record in _rawStore.ReplayAsync(
                item.Definition.Id,
                start,
                end,
                cancellationToken))
            {
                raw.Add(record);
            }

            if (raw.Count > 0)
            {
                await _archive.WriteRawAsync(
                    tradingDay,
                    raw,
                    cancellationToken);
                partitions++;
            }

            var bars = new List<MarketBar>();
            await foreach (var bar in _minuteStore.ReadMinuteBarsAsync(
                item.Definition.Id,
                start,
                end,
                cancellationToken))
            {
                bars.Add(bar);
            }

            foreach (var resolution in Resolutions.Where(
                resolution => resolution != BarResolution.Minute))
            {
                await foreach (var bar in _derivedStore.ReadDerivedBarsAsync(
                    item.Definition.Id,
                    resolution,
                    start,
                    end,
                    cancellationToken))
                {
                    bars.Add(bar);
                }
            }

            var entries = await _archive.WriteBarsAsync(
                bars,
                cancellationToken);
            partitions += entries.Count;
        }

        if (partitions > 0 &&
            !await _archive.VerifyAsync(cancellationToken))
        {
            throw new InvalidDataException(
                $"Archive verification failed for trading day {tradingDay:yyyy-MM-dd}.");
        }

        return partitions;
    }
}
