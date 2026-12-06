using Grpc.Core;
using MarketData.Abstractions;
using MarketData.Api.Grpc;
using MarketData.Api.Security;
using MarketData.Consumer;
using Microsoft.AspNetCore.Authorization;

namespace MarketData.Api;

[Authorize(Policy = ApiKeyPolicies.Stream)]
public sealed class GrpcMarketDataFeedService : MarketDataFeed.MarketDataFeedBase
{
    private readonly IMarketDataConsumer _consumer;

    public GrpcMarketDataFeedService(IMarketDataConsumer consumer)
    {
        _consumer = consumer ?? throw new ArgumentNullException(nameof(consumer));
    }

    public override async Task<Grpc.SchemaResponse> Schema(
        SchemaRequest request,
        ServerCallContext context)
    {
        var schema = await _consumer.GetSchemaAsync(context.CancellationToken);
        var response = new Grpc.SchemaResponse
        {
            CoreVersion = schema.CoreVersion,
            ArchiveVersion = schema.ArchiveVersion
        };
        response.EventKinds.AddRange(schema.EventKinds);
        response.Resolutions.AddRange(schema.Resolutions);
        response.Transports.AddRange(schema.TransportProtocols);
        return response;
    }

    public override async Task StreamEvents(
        StreamRequest request,
        IServerStreamWriter<Grpc.MarketEvent> responseStream,
        ServerCallContext context)
    {
        InstrumentId? instrument = request.HasInstrumentId
            ? new InstrumentId(request.InstrumentId)
            : null;
        MarketEventKind? kind = request.HasEventKind
            ? (MarketEventKind)request.EventKind
            : null;
        await foreach (var marketEvent in _consumer
            .StreamAsync(instrument, kind, context.CancellationToken)
            .WithCancellation(context.CancellationToken))
        {
            await responseStream.WriteAsync(
                ToProto(marketEvent),
                context.CancellationToken);
        }
    }

    private static Grpc.MarketEvent ToProto(
        MarketDataEnvelope marketEvent)
    {
        var message = new Grpc.MarketEvent
        {
            InstrumentId = marketEvent.Header.Instrument.Value,
            ExchangeTimeUnixMs = marketEvent.Header.ExchangeTime.ToUnixTimeMilliseconds(),
            ReceiveTimeUnixMs = marketEvent.Header.ReceiveTime.ToUnixTimeMilliseconds(),
            Sequence = marketEvent.Header.Sequence,
            EventKind = marketEvent.Header.Kind.ToString(),
            Source = marketEvent.Header.Source,
            Quality = (int)marketEvent.Header.Quality
        };
        if (marketEvent.Trade is { } trade)
        {
            message.Trade = new Trade
            {
                Price = trade.Price.ToString(
                    System.Globalization.CultureInfo.InvariantCulture),
                Quantity = trade.Quantity,
                Direction = trade.Direction.ToString()
            };
            if (trade.CumulativeVolume.HasValue)
            {
                message.Trade.CumulativeVolume = trade.CumulativeVolume.Value;
            }

            if (trade.CumulativeTurnover.HasValue)
            {
                message.Trade.CumulativeTurnover = trade.CumulativeTurnover.Value.ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        if (marketEvent.Quote is { } quote)
        {
            message.Quote = new Quote();
            if (quote.BidPrice.HasValue)
            {
                message.Quote.BidPrice = ToString(quote.BidPrice.Value);
            }

            if (quote.BidSize.HasValue)
            {
                message.Quote.BidSize = quote.BidSize.Value;
            }

            if (quote.AskPrice.HasValue)
            {
                message.Quote.AskPrice = ToString(quote.AskPrice.Value);
            }

            if (quote.AskSize.HasValue)
            {
                message.Quote.AskSize = quote.AskSize.Value;
            }
        }

        if (marketEvent.State is { } state)
        {
            message.State = new InstrumentState();
            if (state.OpenInterest.HasValue)
            {
                message.State.OpenInterest = ToString(state.OpenInterest.Value);
            }

            if (state.PreviousSettlement.HasValue)
            {
                message.State.PreviousSettlement =
                    ToString(state.PreviousSettlement.Value);
            }

            if (state.UpperLimit.HasValue)
            {
                message.State.UpperLimit = ToString(state.UpperLimit.Value);
            }

            if (state.LowerLimit.HasValue)
            {
                message.State.LowerLimit = ToString(state.LowerLimit.Value);
            }

            if (state.TradingStatus.HasValue)
            {
                message.State.TradingStatus = state.TradingStatus.Value.ToString();
            }
        }

        if (marketEvent.Depth is { } depth)
        {
            message.Depth = new Depth
            {
                Side = depth.Side.ToString(),
                Level = depth.Level,
                Price = ToString(depth.Price),
                Size = depth.Size,
                Operation = depth.Operation.ToString()
            };
        }

        return message;
    }

    private static string ToString(decimal value) =>
        value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
