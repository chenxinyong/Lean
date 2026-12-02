namespace MarketData.Abstractions;

public interface IMarketDataSession : IAsyncDisposable
{
    ValueTask ConnectAsync(CancellationToken cancellationToken);

    ValueTask SubscribeAsync(string instrumentId, CancellationToken cancellationToken);

    IAsyncEnumerable<MarketDataEnvelope> ReadAsync(CancellationToken cancellationToken);
}
