namespace MarketData.Abstractions;

public readonly record struct InstrumentStateEvent(
    decimal? OpenInterest,
    decimal? PreviousSettlement,
    decimal? UpperLimit,
    decimal? LowerLimit,
    TradingStatus? TradingStatus);
