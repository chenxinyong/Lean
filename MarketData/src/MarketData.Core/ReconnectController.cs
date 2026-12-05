using MarketData.Abstractions;

namespace MarketData.Core;

public sealed class ReconnectController : IAsyncDisposable
{
    private readonly Func<IMarketDataSession> _sessionFactory;
    private readonly ExponentialBackoff _backoff;
    private readonly HashSet<string> _subscriptions =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<ConnectionStateChanged>? _stateChanged;
    private readonly Action<MarketDataEnvelope>? _marketEvent;
    private IMarketDataSession? _session;
    private CancellationTokenSource? _stop;
    private Task? _run;

    public ReconnectController(
        Func<IMarketDataSession> sessionFactory,
        ExponentialBackoff backoff,
        Action<ConnectionStateChanged>? stateChanged = null,
        Action<MarketDataEnvelope>? marketEvent = null)
    {
        _sessionFactory = sessionFactory ??
            throw new ArgumentNullException(nameof(sessionFactory));
        _backoff = backoff ?? throw new ArgumentNullException(nameof(backoff));
        _stateChanged = stateChanged;
        _marketEvent = marketEvent;
    }

    public void AddSubscription(string instrumentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentId);
        _subscriptions.Add(instrumentId);
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_run is not null)
        {
            throw new InvalidOperationException("重连控制器已经启动。");
        }

        _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _run = RunAsync(_stop.Token);
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        if (_stop is null || _run is null)
        {
            return;
        }

        await _stop.CancelAsync();
        try
        {
            await _run;
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        finally
        {
            _stateChanged?.Invoke(new(
                SessionConnectionState.Stopped,
                DateTimeOffset.UtcNow));
        }
    }

    public IAsyncDisposable? ActiveSession => _session;

    public async ValueTask DisposeAsync() => await StopAsync();

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var attempt = 0;
        var hasConnected = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            attempt++;
            _stateChanged?.Invoke(new(
                hasConnected || attempt > 1
                    ? SessionConnectionState.Reconnecting
                    : SessionConnectionState.Connecting,
                DateTimeOffset.UtcNow,
                Attempt: attempt));
            try
            {
                _session = _sessionFactory();
                await _session.ConnectAsync(cancellationToken);
                foreach (var instrument in _subscriptions)
                {
                    await _session.SubscribeAsync(instrument, cancellationToken);
                }

                attempt = 0;
                hasConnected = true;
                _stateChanged?.Invoke(new(
                    SessionConnectionState.Connected,
                    DateTimeOffset.UtcNow,
                    Attempt: 1));
                await foreach (var marketEvent in _session.ReadAsync(cancellationToken))
                {
                    _marketEvent?.Invoke(marketEvent);
                }

                throw new InvalidOperationException(
                    "行情会话意外结束。");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                var failedAttempt = Math.Max(1, attempt);
                _stateChanged?.Invoke(new(
                    SessionConnectionState.Disconnected,
                    DateTimeOffset.UtcNow,
                    exception.Message,
                    failedAttempt));
            }
            finally
            {
                if (_session is not null)
                {
                    await _session.DisposeAsync();
                    _session = null;
                }
            }

            try
            {
                await Task.Delay(
                    _backoff.GetDelay(Math.Max(1, attempt)),
                    cancellationToken);
            }
            catch (OperationCanceledException) when (
                cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }
}
