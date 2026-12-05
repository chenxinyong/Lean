using System.Diagnostics.Metrics;

namespace MarketData.Observability;

/// <summary>
/// 行情平台的 OpenTelemetry 指标。计数器和 Histogram 由业务代码主动写入，
/// 队列/健康类指标由 <see cref="UpdatePipeline"/> 更新后由 ObservableGauge 读取。
/// </summary>
public sealed class MarketDataMetrics : IDisposable
{
    public const string MeterName = "MarketData";

    private readonly Meter _meter = new(MeterName, "1.0.0");
    private int _rawQueueDepth;
    private int _barQueueDepth;
    private long _lastTickUnixMilliseconds;
    private int _healthy;
    private long _checkpoint;
    private int _inSession;
    private int _rawQueueCapacity;
    private int _barQueueCapacity;
    private int _shardsExpected;
    private int _shardsConnected;

    public MarketDataMetrics()
    {
        TicksReceived = _meter.CreateCounter<long>(
            "marketdata.ticks.received",
            "条",
            "接收的 Tick（Trade）数。");
        TicksRejected = _meter.CreateCounter<long>(
            "marketdata.ticks.rejected",
            "条",
            "拒绝的行情快照数。");
        Reconnects = _meter.CreateCounter<long>(
            "marketdata.reconnects",
            "次",
            "行情分片重连次数。");
        RawWritten = _meter.CreateCounter<long>(
            "marketdata.raw.written",
            "条",
            "Raw 行情事件写入数。");
        RawDropped = _meter.CreateCounter<long>(
            "marketdata.raw.dropped",
            "条",
            "Raw 行情队列丢弃数。");
        BarsWritten = _meter.CreateCounter<long>(
            "marketdata.bars.written",
            "条",
            "分钟线写入数。");
        BarsDropped = _meter.CreateCounter<long>(
            "marketdata.bars.dropped",
            "条",
            "分钟线队列丢弃数。");
        ArchiveDurationSeconds = _meter.CreateHistogram<double>(
            "marketdata.archive.duration",
            "秒",
            "归档单个交易日的耗时。");

        _meter.CreateObservableGauge(
            "marketdata.raw.queue.depth",
            () => Volatile.Read(ref _rawQueueDepth),
            "条",
            "Raw 行情写入队列深度。");
        _meter.CreateObservableGauge(
            "marketdata.bars.queue.depth",
            () => Volatile.Read(ref _barQueueDepth),
            "条",
            "分钟线写入队列深度。");
        _meter.CreateObservableGauge(
            "marketdata.last_tick.age",
            () =>
            {
                var last = Interlocked.Read(
                    ref _lastTickUnixMilliseconds);
                return last == 0
                    ? -1d
                    : (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - last)
                        / 1000d;
            },
            "秒",
            "最后一条行情距今秒数，-1 表示尚未收到行情。");
        _meter.CreateObservableGauge(
            "marketdata.worker.healthy",
            () => Volatile.Read(ref _healthy),
            null,
            "Worker 健康状态，1=健康，0=异常。");
        _meter.CreateObservableGauge(
            "marketdata.checkpoint",
            () => Interlocked.Read(ref _checkpoint),
            "条",
            "Raw 事件持久化 checkpoint。");
        _meter.CreateObservableGauge(
            "marketdata.in_session",
            () => Volatile.Read(ref _inSession),
            null,
            "是否处于交易时段，1=是，0=否。");
        _meter.CreateObservableGauge(
            "marketdata.raw.queue.capacity",
            () => Volatile.Read(ref _rawQueueCapacity),
            "条",
            "Raw 行情队列容量。");
        _meter.CreateObservableGauge(
            "marketdata.bars.queue.capacity",
            () => Volatile.Read(ref _barQueueCapacity),
            "条",
            "分钟线队列容量。");
        _meter.CreateObservableGauge(
            "marketdata.shards.expected",
            () => Volatile.Read(ref _shardsExpected),
            "个",
            "期望分片数。");
        _meter.CreateObservableGauge(
            "marketdata.shards.connected",
            () => Volatile.Read(ref _shardsConnected),
            "个",
            "已连接分片数。");
    }

    public Counter<long> TicksReceived { get; }

    public Counter<long> TicksRejected { get; }

    public Counter<long> Reconnects { get; }

    public Counter<long> RawWritten { get; }

    public Counter<long> RawDropped { get; }

    public Counter<long> BarsWritten { get; }

    public Counter<long> BarsDropped { get; }

    public Histogram<double> ArchiveDurationSeconds { get; }

    public void UpdateConfiguration(
        int rawQueueCapacity,
        int barQueueCapacity)
    {
        Volatile.Write(ref _rawQueueCapacity, rawQueueCapacity);
        Volatile.Write(ref _barQueueCapacity, barQueueCapacity);
    }

    public void UpdatePipeline(
        int rawQueueDepth,
        int barQueueDepth,
        DateTimeOffset? lastTick,
        bool healthy,
        long checkpoint,
        bool inSession,
        int shardsExpected,
        int shardsConnected)
    {
        Volatile.Write(ref _rawQueueDepth, rawQueueDepth);
        Volatile.Write(ref _barQueueDepth, barQueueDepth);
        Interlocked.Exchange(
            ref _lastTickUnixMilliseconds,
            lastTick?.ToUnixTimeMilliseconds() ?? 0);
        Volatile.Write(ref _healthy, healthy ? 1 : 0);
        Interlocked.Exchange(ref _checkpoint, checkpoint);
        Volatile.Write(ref _inSession, inSession ? 1 : 0);
        Volatile.Write(ref _shardsExpected, shardsExpected);
        Volatile.Write(ref _shardsConnected, shardsConnected);
    }

    public void Dispose() => _meter.Dispose();
}
