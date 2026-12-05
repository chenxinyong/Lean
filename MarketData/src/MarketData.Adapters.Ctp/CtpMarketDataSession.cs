using System.Runtime.CompilerServices;
using MarketData.Abstractions;
using MarketData.Core;

namespace MarketData.Adapters.Ctp;

public sealed class CtpMarketDataSession : IMarketDataSession
{
    private const int MaxConsecutiveRejections = 100;

    private readonly FtdcMdSession _session;
    private readonly CtpMarketEventNormalizer _normalizer;
    private readonly CancellationTokenSource _disconnect = new();
    private string? _disconnectReason;
    private readonly Action<string>? _rejectedSnapshot;
    private int _consecutiveRejections;
    private int _disposed;

    public CtpMarketDataSession(
        CtpSettings settings,
        string flowPath,
        InstrumentCatalog catalog,
        Action<string>? rejectedSnapshot = null,
        MarketEventSequence? sequence = null)
    {
        var connectionEvents = new CtpSessionConnectionEvents();
        connectionEvents.StateChanged = changed =>
        {
            if (changed.State == SessionConnectionState.Disconnected)
            {
                Interlocked.Exchange(
                    ref _disconnectReason,
                    changed.Reason ?? "unknown");
                _disconnect.Cancel();
            }
        };
        _session = new FtdcMdSession(
            settings,
            flowPath,
            events: connectionEvents);
        _normalizer = new CtpMarketEventNormalizer(
            catalog ?? throw new ArgumentNullException(nameof(catalog)),
            sequence);
        _rejectedSnapshot = rejectedSnapshot;
    }

    public async ValueTask ConnectAsync(CancellationToken cancellationToken) =>
        await _session.ConnectAsync(cancellationToken);

    public async ValueTask SubscribeAsync(
        string instrumentId,
        CancellationToken cancellationToken) =>
        await _session.SubscribeForAcknowledgmentAsync(
            instrumentId,
            cancellationToken);

    public async IAsyncEnumerable<MarketDataEnvelope> ReadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _disconnect.Token);
        await using var reader = ReadSnapshots(linked.Token)
            .GetAsyncEnumerator(linked.Token);
        while (true)
        {
            bool hasNext;
            try
            {
                hasNext = await reader.MoveNextAsync();
            }
            catch (OperationCanceledException) when (
                _disconnect.IsCancellationRequested &&
                !cancellationToken.IsCancellationRequested)
            {
                throw new IOException(
                    $"The CTP market-data session disconnected: " +
                    $"{Volatile.Read(ref _disconnectReason) ?? "unknown"}");
            }

            if (!hasNext)
            {
                yield break;
            }

            var events = new List<MarketDataEnvelope>(3);
            if (!_normalizer.TryNormalize(reader.Current, events, out var error))
            {
                var rejected = Interlocked.Increment(ref _consecutiveRejections);
                _rejectedSnapshot?.Invoke(
                    error ?? "The snapshot was rejected.");
                if (rejected >= MaxConsecutiveRejections)
                {
                    throw new InvalidDataException(
                        $"CTP 行情会话连续拒绝 {rejected} 条快照" +
                        $"（最后错误：{error}），将触发重连。");
                }

                continue;
            }

            Interlocked.Exchange(ref _consecutiveRejections, 0);
            foreach (var marketEvent in events)
            {
                yield return marketEvent;
            }
        }
    }

    private IAsyncEnumerable<CtpTickSnapshot> ReadSnapshots(
        CancellationToken cancellationToken) =>
        _session.ReadAsync(cancellationToken);

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _session.Dispose();
            _disconnect.Dispose();
        }

        return ValueTask.CompletedTask;
    }
}
