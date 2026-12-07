using MarketData.Abstractions;

namespace MarketData.Consumer;

public interface IMarketDataConsumer
{
    ValueTask<MarketDataSchemaInfo> GetSchemaAsync(
        CancellationToken cancellationToken);

    IAsyncEnumerable<MarketDataEnvelope> StreamAsync(
        InstrumentId? instrument,
        MarketEventKind? kind,
        CancellationToken cancellationToken);

    ValueTask<IReadOnlyList<MarketBar>> GetBarsAsync(
        InstrumentId instrument,
        BarResolution resolution,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken);

    ValueTask<IReadOnlyList<MarketInstrument>> GetInstrumentsAsync(
        string? exchange,
        string? product,
        string? symbol,
        CancellationToken cancellationToken);
}
