using System.Runtime.CompilerServices;
using MarketData.Abstractions;
using MarketData.Api.Security;
using MarketData.Consumer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace MarketData.Api.Hubs;

/// <summary>
/// SignalR 服务端到客户端流。客户端使用 connection.stream 订阅，
/// 支持按 instrumentId 和事件类型过滤。
/// </summary>
[Authorize(Policy = ApiKeyPolicies.Stream)]
public sealed class MarketDataHub : Hub
{
    private readonly IMarketDataConsumer _consumer;
    private readonly ILogger<MarketDataHub> _logger;

    public MarketDataHub(
        IMarketDataConsumer consumer,
        ILogger<MarketDataHub> logger)
    {
        _consumer = consumer ?? throw new ArgumentNullException(nameof(consumer));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async IAsyncEnumerable<MarketDataEnvelope> Stream(
        int? instrumentId,
        MarketEventKind? kind,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "SignalR 行情流订阅：instrumentId={InstrumentId}，kind={Kind}。",
            instrumentId,
            kind);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            Context.ConnectionAborted);
        await foreach (var marketEvent in _consumer.StreamAsync(
            instrumentId.HasValue
                ? new InstrumentId(instrumentId.Value)
                : null,
            kind,
            linked.Token))
        {
            yield return marketEvent;
        }
    }
}
