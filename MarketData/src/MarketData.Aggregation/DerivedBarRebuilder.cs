using MarketData.Abstractions;

namespace MarketData.Aggregation;

public sealed class DerivedBarRebuilder
{
    private readonly IMinuteBarStore _minuteStore;
    private readonly IDerivedBarStore _derivedStore;
    private readonly DerivedBarAggregator _aggregator = new();

    public DerivedBarRebuilder(
        IMinuteBarStore minuteStore,
        IDerivedBarStore derivedStore)
    {
        _minuteStore = minuteStore ?? throw new ArgumentNullException(nameof(minuteStore));
        _derivedStore = derivedStore ?? throw new ArgumentNullException(nameof(derivedStore));
    }

    public async ValueTask<IReadOnlyList<MarketBar>> RebuildAsync(
        InstrumentId instrument,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken)
    {
        var minutes = new List<MarketBar>();
        await foreach (var bar in _minuteStore.ReadMinuteBarsAsync(
            instrument,
            start,
            end,
            cancellationToken))
        {
            minutes.Add(bar);
        }

        var derived = _aggregator.Aggregate(minutes);
        foreach (var resolutionGroup in derived.GroupBy(bar => bar.Resolution))
        {
            await _derivedStore.ReplaceDerivedBarsAsync(
                instrument,
                resolutionGroup.Key,
                start,
                end,
                resolutionGroup.ToArray(),
                cancellationToken);
        }

        return derived;
    }
}
