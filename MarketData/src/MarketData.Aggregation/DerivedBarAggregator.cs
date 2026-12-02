using MarketData.Abstractions;

namespace MarketData.Aggregation;

public sealed class DerivedBarAggregator
{
    private static readonly BarResolution[] IntradayResolutions =
    [
        BarResolution.ThreeMinutes,
        BarResolution.FiveMinutes,
        BarResolution.FifteenMinutes,
        BarResolution.ThirtyMinutes,
        BarResolution.Hour
    ];

    public IReadOnlyList<MarketBar> Aggregate(
        IReadOnlyCollection<MarketBar> minuteBars)
    {
        ArgumentNullException.ThrowIfNull(minuteBars);
        var ordered = minuteBars
            .Where(bar => bar.Resolution == BarResolution.Minute)
            .OrderBy(bar => bar.Start)
            .ToArray();
        if (ordered.Any(bar => !bar.IsComplete))
        {
            throw new InvalidOperationException(
                "Derived bars can only be produced from completed one-minute bars.");
        }

        var result = new List<MarketBar>();
        foreach (var sessionGroup in ordered.GroupBy(bar => (
            bar.Instrument,
            bar.TradingDay,
            bar.SessionId)))
        {
            var group = sessionGroup.ToArray();
            foreach (var resolution in IntradayResolutions)
            {
                result.AddRange(AggregateIntraday(group, resolution));
            }
        }

        foreach (var dayGroup in ordered.GroupBy(bar => (
            bar.Instrument,
            bar.TradingDay)))
        {
            result.Add(Combine(dayGroup, BarResolution.Day));
        }

        return result;
    }

    private static IEnumerable<MarketBar> AggregateIntraday(
        IReadOnlyList<MarketBar> bars,
        BarResolution resolution)
    {
        var spanMinutes = ResolutionMinutes(resolution);
        var chunks = new List<List<MarketBar>>();
        List<MarketBar>? current = null;
        DateTimeOffset? nextAllowedStart = null;
        foreach (var bar in bars)
        {
            var startsNew = current is null ||
                bar.Start != nextAllowedStart ||
                bar.SessionId != current[0].SessionId;
            if (startsNew && current is { Count: > 0 })
            {
                chunks.Add(current);
                current = null;
            }

            if (current is null)
            {
                current = [];
                nextAllowedStart = bar.Start;
            }

            current.Add(bar);
            nextAllowedStart = bar.End;
            if (current.Count == spanMinutes)
            {
                chunks.Add(current);
                current = null;
                nextAllowedStart = null;
            }
        }

        if (current is { Count: > 0 })
        {
            chunks.Add(current);
        }

        return chunks.Select(group => Combine(
            group,
            resolution,
            group.Count == spanMinutes));
    }

    private static MarketBar Combine(
        IEnumerable<MarketBar> bars,
        BarResolution resolution,
        bool expectedLength = true)
    {
        var values = bars.ToArray();
        if (values.Length == 0)
        {
            throw new InvalidOperationException("Cannot aggregate an empty bar group.");
        }

        var first = values[0];
        var last = values[^1];
        return new MarketBar(
            first.Instrument,
            resolution,
            first.TradingDay,
            resolution == BarResolution.Day ? null : first.SessionId,
            resolution == BarResolution.Day ? first.Start : first.Start,
            last.End,
            first.Open,
            values.Max(bar => bar.High),
            values.Min(bar => bar.Low),
            last.Close,
            values.Sum(bar => bar.Volume),
            values.Sum(bar => bar.QuoteVolume),
            values.Sum(bar => bar.TradeCount),
            last.OpenInterest,
            last.SettlementPrice,
            expectedLength && values.All(bar => bar.IsComplete),
            values.All(bar => bar.IsRegularSession),
            values.Any(bar => bar.HasGap),
            values.Max(bar => bar.Revision),
            values.Any(bar => bar.Quality.HasFlag(DataQuality.Corrected))
                ? DataQuality.Corrected
                : !expectedLength ||
                  values.Any(bar => bar.Quality.HasFlag(DataQuality.Partial))
                    ? DataQuality.Partial
                    : DataQuality.Complete,
            Math.Max(MarketData.Core.SchemaVersion.Current, values.Max(bar => bar.SchemaVersion)));
    }

    private static int ResolutionMinutes(BarResolution resolution) =>
        resolution switch
        {
            BarResolution.ThreeMinutes => 3,
            BarResolution.FiveMinutes => 5,
            BarResolution.FifteenMinutes => 15,
            BarResolution.ThirtyMinutes => 30,
            BarResolution.Hour => 60,
            _ => throw new ArgumentOutOfRangeException(nameof(resolution))
        };
}
