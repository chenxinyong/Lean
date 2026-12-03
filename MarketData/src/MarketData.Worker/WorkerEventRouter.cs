using MarketData.Abstractions;
using MarketData.Aggregation;
using MarketData.Core;
using MarketData.Storage;

namespace MarketData.Worker;

public sealed class WorkerEventRouter
{
    private readonly RawMarketDataWriter _rawWriter;
    private readonly MinuteBarWriter _barWriter;
    private readonly MarketEventHub _eventHub;
    private readonly MinuteBarAggregator _aggregator;
    private readonly object _aggregationGate = new();

    public WorkerEventRouter(
        RawMarketDataWriter rawWriter,
        MinuteBarWriter barWriter,
        MarketEventHub eventHub,
        InstrumentCatalog catalog)
    {
        _rawWriter = rawWriter ?? throw new ArgumentNullException(nameof(rawWriter));
        _barWriter = barWriter ?? throw new ArgumentNullException(nameof(barWriter));
        _eventHub = eventHub ?? throw new ArgumentNullException(nameof(eventHub));
        _aggregator = new MinuteBarAggregator(
            catalog ?? throw new ArgumentNullException(nameof(catalog)));
    }

    public void Route(in MarketDataEnvelope marketEvent)
    {
        if (!_rawWriter.TryWrite(marketEvent))
        {
            throw new IOException(
                "The raw market-data writer rejected an event.");
        }

        if (!_eventHub.Publish(marketEvent))
        {
            throw new IOException(
                "A market-data consumer queue dropped an event.");
        }
        lock (_aggregationGate)
        {
            if (_aggregator.TryProcess(marketEvent, out var transition))
            {
                WriteBar(transition.CompletedBar);
                WriteBar(transition.RevisedBar);
            }
        }

    }

    internal MinuteBarAggregator Aggregator => _aggregator;

    public void ResetCumulativeBaseline(InstrumentId instrument)
    {
        lock (_aggregationGate)
        {
            _aggregator.ResetCumulativeBaseline(instrument);
        }
    }

    public void Flush()
    {
        lock (_aggregationGate)
        {
            foreach (var bar in _aggregator.Flush())
            {
                WriteBar(bar);
            }
        }
    }

    private void WriteBar(MarketBar? bar)
    {
        if (bar.HasValue && !_barWriter.TryWrite(bar.Value))
        {
            throw new IOException(
                "The minute-bar writer rejected a bar.");
        }
    }
}
