using System.Threading.Channels;
using MarketData.Abstractions;
using MarketData.Aggregation;

namespace MarketData.Storage;

public sealed class MinuteBarWriter : IAsyncDisposable
{
    private readonly IMinuteBarStore _store;
    private readonly DerivedBarRebuilder? _derivedRebuilder;
    private readonly Channel<MarketBar> _queue;
    private readonly Task _consumer;
    private readonly TaskCompletionSource _stop =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly int _queueCapacity;
    private readonly int _batchSize;
    private readonly TimeSpan _flushInterval;
    private long _enqueued;
    private long _written;
    private long _dropped;
    private int _pending;
    private int _disposed;
    private Exception? _failure;

    public MinuteBarWriter(
        IMinuteBarStore store,
        IDerivedBarStore? derivedStore = null,
        int queueCapacity = 10_000,
        int batchSize = 500,
        TimeSpan? flushInterval = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        if (queueCapacity <= 0 || batchSize <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(queueCapacity),
                "Queue capacity and batch size must be positive.");
        }

        _queueCapacity = queueCapacity;
        _batchSize = batchSize;
        _flushInterval = flushInterval ?? TimeSpan.FromSeconds(1);
        _derivedRebuilder = derivedStore is null
            ? null
            : new DerivedBarRebuilder(store, derivedStore);
        _queue = Channel.CreateBounded<MarketBar>(
            new BoundedChannelOptions(queueCapacity)
            {
                FullMode = BoundedChannelFullMode.DropWrite,
                SingleReader = true,
                SingleWriter = false
            });
        _consumer = Task.Run(ConsumeAsync);
    }

    public bool TryWrite(in MarketBar bar)
    {
        if (_failure is not null || Volatile.Read(ref _disposed) != 0)
        {
            return false;
        }

        var pending = Interlocked.Increment(ref _pending);
        if (pending <= _queueCapacity && _queue.Writer.TryWrite(bar))
        {
            Interlocked.Increment(ref _enqueued);
            return true;
        }

        Interlocked.Decrement(ref _pending);
        Interlocked.Increment(ref _dropped);
        return false;
    }

    public RawMarketDataWriterMetrics GetMetrics() =>
        new(
            Interlocked.Read(ref _enqueued),
            Interlocked.Read(ref _written),
            Interlocked.Read(ref _dropped),
            0,
            _queue.Reader.Count,
            Volatile.Read(ref _failure));

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _queue.Writer.TryComplete();
        _stop.TrySetResult();
        await _consumer;
    }

    private async Task ConsumeAsync()
    {
        var batch = new List<MarketBar>(_batchSize);
        using var timer = new PeriodicTimer(_flushInterval);
        try
        {
            Task<bool>? timerTask = null;
            Task<bool>? readTask = null;
            while (true)
            {
                timerTask ??= timer.WaitForNextTickAsync().AsTask();
                readTask ??= _queue.Reader.WaitToReadAsync().AsTask();
                var completed = await Task.WhenAny(readTask, timerTask, _stop.Task);
                if (completed == _stop.Task)
                {
                    while (_queue.Reader.TryRead(out var remaining))
                    {
                        Interlocked.Decrement(ref _pending);
                        batch.Add(remaining);
                    }

                    await FlushAsync(batch);
                    return;
                }

                if (completed == readTask)
                {
                    if (!await readTask)
                    {
                        await FlushAsync(batch);
                        return;
                    }

                    readTask = null;
                    while (batch.Count < _batchSize &&
                           _queue.Reader.TryRead(out var bar))
                    {
                        Interlocked.Decrement(ref _pending);
                        batch.Add(bar);
                    }

                    if (batch.Count >= _batchSize)
                    {
                        await FlushAsync(batch);
                    }

                    continue;
                }

                await timerTask;
                timerTask = null;
                await FlushAsync(batch);
            }
        }
        catch (Exception exception)
        {
            Interlocked.CompareExchange(ref _failure, exception, null);
            throw;
        }
    }

    private async Task FlushAsync(List<MarketBar> batch)
    {
        if (batch.Count == 0)
        {
            return;
        }

        var latest = batch
            .GroupBy(bar => (bar.Instrument, bar.Start))
            .Select(group => group.OrderByDescending(bar => bar.Revision).First())
            .ToArray();
        await _store.UpsertMinuteBarsAsync(latest, CancellationToken.None);
        if (_derivedRebuilder is not null)
        {
            foreach (var instrumentGroup in latest.GroupBy(bar => bar.Instrument))
            {
                var start = instrumentGroup.Min(bar => bar.Start).AddDays(-1);
                var end = instrumentGroup.Max(bar => bar.End).AddDays(1);
                await _derivedRebuilder.RebuildAsync(
                    instrumentGroup.Key,
                    start,
                    end,
                    CancellationToken.None);
            }
        }

        Interlocked.Add(ref _written, latest.Length);
        batch.Clear();
    }
}
