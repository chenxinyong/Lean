using MarketData.Abstractions;

namespace MarketData.Core;

public readonly record struct TradingSessionMatch(
    TradingSession Session,
    DateTimeOffset SessionStart,
    DateTimeOffset SessionEnd,
    DateTimeOffset MarketTime,
    DateOnly TradingDay);
