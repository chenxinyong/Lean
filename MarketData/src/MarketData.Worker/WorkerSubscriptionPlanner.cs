using MarketData.Adapters.Ctp;
using MarketData.Core;

namespace MarketData.Worker;

public sealed class WorkerSubscriptionPlanner
{
    private readonly CtpSymbolMapper _mapper;

    public WorkerSubscriptionPlanner(InstrumentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _mapper = new CtpSymbolMapper(catalog);
    }

    public IReadOnlyList<SubscriptionPlanItem> Build(
        IReadOnlyCollection<string> requested,
        IReadOnlyCollection<CtpInstrument> discovered,
        int shardCount)
    {
        if (shardCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(shardCount));
        }

        var normalized = requested
            .Select(instrument => instrument.Trim())
            .Where(instrument => instrument.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (normalized.Length == 0)
        {
            throw new InvalidOperationException(
                "At least one instrument is required in the subscription plan.");
        }

        var result = new List<SubscriptionPlanItem>(normalized.Length);
        foreach (var requestedInstrument in normalized)
        {
            var matches = discovered
                .Where(contract => Matches(requestedInstrument, contract))
                .ToArray();
            if (matches.Length == 0)
            {
                throw new InvalidOperationException(
                    $"Configured instrument '{requestedInstrument}' was not found.");
            }

            if (matches.Length > 1)
            {
                throw new InvalidOperationException(
                    $"Configured instrument '{requestedInstrument}' is ambiguous.");
            }

            var contract = matches[0];
            if (!contract.IsTrading)
            {
                throw new InvalidOperationException(
                    $"Configured instrument '{requestedInstrument}' is not trading.");
            }

            var definition = _mapper.Map(contract);
            result.Add(new SubscriptionPlanItem(
                contract,
                definition,
                CtpMdShardSet.GetShardIndex(
                    contract.InstrumentId,
                    shardCount)));
        }

        return result;
    }

    public static bool Matches(
        string requestedInstrument,
        CtpInstrument contract)
    {
        if (!contract.Expiry.HasValue)
        {
            return string.Equals(
                requestedInstrument,
                contract.InstrumentId,
                StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(
            CtpSymbolMapper.CanonicalSymbol(
                contract.ExchangeId,
                contract.InstrumentId,
                contract.Expiry.Value),
            CtpSymbolMapper.CanonicalSymbol(
                contract.ExchangeId,
                requestedInstrument,
                contract.Expiry.Value),
            StringComparison.OrdinalIgnoreCase);
    }
}
