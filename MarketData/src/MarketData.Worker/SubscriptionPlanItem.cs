using MarketData.Abstractions;
using MarketData.Adapters.Ctp;

namespace MarketData.Worker;

public sealed record SubscriptionPlanItem(
    CtpInstrument Contract,
    InstrumentDefinition Definition,
    int ShardIndex);
