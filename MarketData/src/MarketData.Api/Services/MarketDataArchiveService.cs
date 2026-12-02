using MarketData.Abstractions;
using MarketData.Archive.Parquet;

namespace MarketData.Api;

public sealed class MarketDataArchiveService : IMarketDataArchiveService
{
    private readonly ParquetArchive _archive;

    public MarketDataArchiveService(ParquetArchive archive)
    {
        _archive = archive ?? throw new ArgumentNullException(nameof(archive));
    }

    public async ValueTask<MarketBarListResponse> GetBarsAsync(
        int instrumentId,
        DateOnly tradingDay,
        string resolution,
        CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<BarResolution>(
            resolution,
            ignoreCase: true,
            out var parsedResolution))
        {
            throw new ArgumentException("Unsupported resolution.", nameof(resolution));
        }

        var catalog = await _archive.ReadCatalogAsync(cancellationToken);
        var entry = catalog.Entries.SingleOrDefault(entry =>
            entry.DataSet == "bars" &&
            entry.InstrumentId == instrumentId &&
            entry.TradingDay == tradingDay &&
            string.Equals(
                entry.Resolution,
                parsedResolution.ToString(),
                StringComparison.Ordinal));
        if (entry is null)
        {
            throw new KeyNotFoundException("The requested archive partition was not found.");
        }

        if (!await _archive.VerifyAsync(cancellationToken))
        {
            throw new InvalidOperationException(
                "The archive failed checksum verification.");
        }

        var bars = await _archive.ReadBarsAsync(
            entry.RelativePath,
            cancellationToken);
        var start = bars.Count == 0
            ? DateTimeOffset.MinValue
            : bars[0].Start;
        var end = bars.Count == 0
            ? DateTimeOffset.MinValue
            : bars[^1].End;
        return new MarketBarListResponse(
            instrumentId,
            parsedResolution.ToString(),
            start,
            end,
            bars.Select(MarketDataQueryService.ToResponse).ToArray());
    }
}
