using CTP;
using MarketData.Abstractions;
using System.Collections.Concurrent;
using System.Threading.Channels;

namespace MarketData.Adapters.Ctp;

public sealed class FtdcMdSession : IDisposable
{
    private static readonly TimeSpan DefaultLoginTimeout =
        TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DefaultSubscriptionTimeout =
        TimeSpan.FromSeconds(15);

    private readonly CtpSettings _settings;
    private readonly FtdcMdAdapter _adapter;
    private readonly Channel<CtpTickSnapshot> _ticks;
    private readonly TimeSpan _loginTimeout;
    private readonly TimeSpan _subscriptionTimeout;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _subscriptions =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly TaskCompletionSource<CtpLoginResult> _login =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _requestId;
    private int _connectStarted;
    private int _disposed;
    private long _received;
    private long _queued;
    private long _dropped;
    private long _lastReceivedTimeTicks = DateTimeOffset.MinValue.Ticks;
    private readonly CtpSessionConnectionEvents? _events;

    public FtdcMdSession(
        CtpSettings settings,
        string flowPath,
        int queueCapacity = 100_000,
        CtpSessionConnectionEvents? events = null,
        TimeSpan? loginTimeout = null,
        TimeSpan? subscriptionTimeout = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _events = events;
        _settings.Validate();
        _loginTimeout = loginTimeout ?? DefaultLoginTimeout;
        _subscriptionTimeout = subscriptionTimeout ?? DefaultSubscriptionTimeout;
        if (_loginTimeout <= TimeSpan.Zero || _subscriptionTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(loginTimeout),
                "连接超时时间必须大于 0。");
        }

        if (queueCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(queueCapacity),
                queueCapacity,
                "队列容量必须大于 0。");
        }

        _adapter = new FtdcMdAdapter(flowPath, false, false);
        _ticks = Channel.CreateBounded<CtpTickSnapshot>(new BoundedChannelOptions(queueCapacity)
        {
            SingleReader = false,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait
        });
        _adapter.OnFrontEvent += OnFrontEvent;
        _adapter.OnRspEvent += OnResponse;
        _adapter.OnRtnEvent += OnReturn;
    }

    public async ValueTask<CtpLoginResult> ConnectAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposed) != 0,
            this);
        if (Interlocked.Exchange(ref _connectStarted, 1) != 0)
        {
            throw new InvalidOperationException("MD 会话已经启动。");
        }

        _adapter.RegisterFront(_settings.MarketDataFrontAddress);
        _events?.StateChanged?.Invoke(new(
            SessionConnectionState.Connecting,
            DateTimeOffset.UtcNow));
        _adapter.Init();
        using var timeout = new CancellationTokenSource(_loginTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            timeout.Token);
        try
        {
            return await _login.Task.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException) when (
            !cancellationToken.IsCancellationRequested)
        {
            var exception = new TimeoutException(
                $"MD 登录超时（{_loginTimeout}）。");
            _login.TrySetException(exception);
            throw exception;
        }
    }

    public async ValueTask<CtpTickSnapshot> SubscribeAsync(
        string instrumentId,
        CancellationToken cancellationToken)
    {
        await SubscribeForAcknowledgmentAsync(instrumentId, cancellationToken);
        return await ReadMatchingTickAsync(instrumentId, cancellationToken);
    }

    public async ValueTask SubscribeForAcknowledgmentAsync(
        string instrumentId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentId);
        if (!_login.Task.IsCompletedSuccessfully)
        {
            throw new InvalidOperationException("MD 会话尚未登录，无法订阅。");
        }

        var subscribed = _subscriptions.GetOrAdd(
            instrumentId,
            _ => new TaskCompletionSource<string>(
                TaskCreationOptions.RunContinuationsAsynchronously));
        if (subscribed.Task.IsCompletedSuccessfully)
        {
            return;
        }

        var result = _adapter.SubscribeMarketData([instrumentId]);
        if (result != 0)
        {
            _subscriptions.TryRemove(instrumentId, out _);
            throw new InvalidOperationException(
                $"行情订阅请求返回错误码 {result}（合约 {instrumentId}）。");
        }

        using var timeout = new CancellationTokenSource(_subscriptionTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            timeout.Token);
        try
        {
            await subscribed.Task.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException) when (
            !cancellationToken.IsCancellationRequested)
        {
            _subscriptions.TryRemove(instrumentId, out _);
            var exception = new TimeoutException(
                $"行情订阅 {instrumentId} 超时（{_subscriptionTimeout}）。");
            subscribed.TrySetException(exception);
            throw exception;
        }
    }

    public IAsyncEnumerable<CtpTickSnapshot> ReadAsync(
        CancellationToken cancellationToken) =>
        _ticks.Reader.ReadAllAsync(cancellationToken);

    public CtpMdMetrics GetMetrics(long normalized = 0, long rejected = 0)
    {
        var lastTicks = Interlocked.Read(ref _lastReceivedTimeTicks);
        return new CtpMdMetrics(
            Interlocked.Read(ref _received),
            Interlocked.Read(ref _queued),
            Interlocked.Read(ref _dropped),
            normalized,
            rejected,
            _ticks.Reader.Count,
            lastTicks == DateTimeOffset.MinValue.Ticks
                ? null
                : new DateTimeOffset(lastTicks, TimeSpan.Zero));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _adapter.OnFrontEvent -= OnFrontEvent;
        _adapter.OnRspEvent -= OnResponse;
        _adapter.OnRtnEvent -= OnReturn;
        _adapter.Dispose();
        _ticks.Writer.TryComplete();
    }

    private async ValueTask<CtpTickSnapshot> ReadMatchingTickAsync(
        string instrumentId,
        CancellationToken cancellationToken)
    {
        await foreach (var tick in _ticks.Reader.ReadAllAsync(cancellationToken))
        {
            if (string.Equals(
                tick.InstrumentId,
                instrumentId,
                StringComparison.OrdinalIgnoreCase))
            {
                return tick;
            }
        }

        throw new InvalidOperationException("行情 tick 流已结束。");
    }

    private void OnFrontEvent(object? sender, OnFrontEventArgs arguments)
    {
        try
        {
            HandleFrontEvent(arguments);
        }
        catch (Exception exception)
        {
            _login.TrySetException(exception);
        }
    }

    private void HandleFrontEvent(OnFrontEventArgs arguments)
    {
        if (arguments.EventType == EnumOnFrontType.OnFrontConnected)
        {
            var result = _adapter.ReqUserLogin(new ThostFtdcReqUserLoginField
            {
                BrokerID = _settings.BrokerId,
                UserID = _settings.UserId,
                Password = _settings.Password
            }, NextRequestId());
            if (result != 0)
            {
                _login.TrySetException(new InvalidOperationException(
                    $"MD 登录请求返回错误码 {result}。"));
            }
        }
        else if (arguments.EventType == EnumOnFrontType.OnFrontDisconnected)
        {
            var exception = new IOException(
                $"CTP 行情前置已断开：原因={arguments.Reason}。");
            _login.TrySetException(exception);
            foreach (var subscription in _subscriptions)
            {
                _events?.VolumeBaselineReset?.Invoke(subscription.Key);
                subscription.Value.TrySetException(exception);
            }

            _subscriptions.Clear();
            _events?.StateChanged?.Invoke(new(
                SessionConnectionState.Disconnected,
                DateTimeOffset.UtcNow,
                $"reason={arguments.Reason}"));
        }
    }

    private void OnResponse(object? sender, OnRspEventArgs arguments)
    {
        try
        {
            HandleResponse(arguments);
        }
        catch (Exception exception)
        {
            _login.TrySetException(exception);
        }
    }

    private void HandleResponse(OnRspEventArgs arguments)
    {
        if (arguments.EventType == EnumOnRspType.OnRspSubMarketData)
        {
            if (arguments.Param == IntPtr.Zero)
            {
                if (!arguments.RspInfo.IsSuccess())
                {
                    var failure = new InvalidOperationException(
                        "行情订阅失败：" +
                        arguments.RspInfo.GetMessage());
                    foreach (var pending in _subscriptions)
                    {
                        pending.Value.TrySetException(failure);
                    }

                    _subscriptions.Clear();
                }

                return;
            }

            var instrumentId =
                Conv.P2S<ThostFtdcSpecificInstrumentField>(arguments.Param).InstrumentID;
            if (!_subscriptions.TryGetValue(instrumentId, out var completion))
            {
                return;
            }

            if (arguments.RspInfo.IsSuccess())
            {
                completion.TrySetResult(instrumentId);
            }
            else
            {
                completion.TrySetException(new InvalidOperationException(
                    $"行情订阅 {instrumentId} 失败：" +
                    arguments.RspInfo.GetMessage()));
            }

            return;
        }

        if (arguments.EventType != EnumOnRspType.OnRspUserLogin)
        {
            return;
        }

        if (!arguments.RspInfo.IsSuccess())
        {
            _login.TrySetException(new InvalidOperationException(
                $"MD 登录失败：{arguments.RspInfo.GetMessage()}"));
            return;
        }

        var login = arguments.Param == IntPtr.Zero
            ? null
            : Conv.P2S<ThostFtdcRspUserLoginField>(arguments.Param);
        _login.TrySetResult(new CtpLoginResult(
            login?.TradingDay ?? _adapter.GetTradingDay(),
            login?.FrontID ?? 0,
            login?.SessionID ?? 0,
            login?.MaxOrderRef,
            false));
        _events?.StateChanged?.Invoke(new(
            SessionConnectionState.Connected,
            DateTimeOffset.UtcNow));
    }

    private void OnReturn(object? sender, OnRtnEventArgs arguments)
    {
        try
        {
            HandleReturn(arguments);
        }
        catch (Exception exception)
        {
            _ticks.Writer.TryComplete(exception);
        }
    }

    private void HandleReturn(OnRtnEventArgs arguments)
    {
        if (arguments.EventType != EnumOnRtnType.OnRtnDepthMarketData ||
            arguments.Param == IntPtr.Zero)
        {
            return;
        }

        var tick = Conv.P2S<ThostFtdcDepthMarketDataField>(arguments.Param);
        var receivedTime = DateTimeOffset.UtcNow;
        var snapshot = new CtpTickSnapshot(
            tick.InstrumentID,
            tick.ExchangeID,
            tick.ActionDay,
            tick.TradingDay,
            receivedTime,
            tick.LastPrice,
            tick.Volume,
            tick.Turnover,
            tick.BidPrice1,
            tick.BidVolume1,
            tick.AskPrice1,
            tick.AskVolume1,
            tick.OpenInterest,
            tick.PreSettlementPrice,
            tick.UpperLimitPrice,
            tick.LowerLimitPrice,
            tick.UpdateTime,
            tick.UpdateMillisec);
        if (_subscriptions.TryGetValue(snapshot.InstrumentId, out var subscription))
        {
            subscription.TrySetResult(snapshot.InstrumentId);
        }

        Interlocked.Increment(ref _received);
        Interlocked.Exchange(ref _lastReceivedTimeTicks, receivedTime.Ticks);
        if (_ticks.Writer.TryWrite(snapshot))
        {
            Interlocked.Increment(ref _queued);
        }
        else
        {
            Interlocked.Increment(ref _dropped);
        }
    }

    private int NextRequestId() => Interlocked.Increment(ref _requestId);
}
