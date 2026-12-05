using System.Diagnostics;

namespace MarketData.Observability;

public static class MarketDataDiagnostics
{
    public const string SourceName = "MarketData.Worker";

    public static readonly ActivitySource Source =
        new(SourceName, "1.0.0");
}
