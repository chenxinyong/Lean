using MarketData.Abstractions;

namespace MarketData.Core;

public static class ChinaFuturesSessions
{
    public static TimeZoneInfo TimeZone { get; } =
        TimeZoneInfo.CreateCustomTimeZone(
            "China Standard Market Time",
            TimeSpan.FromHours(8),
            "China Standard Market Time",
            "China Standard Market Time");

    public static SessionCalendar Create(string exchange, string product)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exchange);
        ArgumentException.ThrowIfNullOrWhiteSpace(product);
        return new SessionCalendar(
            CreateSessions(exchange, product),
            TimeZone);
    }

    public static TradingSession[] CreateSessions(string exchange, string product)
    {
        exchange = exchange.ToUpperInvariant();
        product = product.ToUpperInvariant();
        var night = GetNightSession(exchange, product);
        var day = CreateDaySessions();
        return night is { } value
            ? [value, .. day]
            : day;
    }

    private static TradingSession? GetNightSession(string exchange, string product)
    {
        if (!HasNightSession(exchange, product))
        {
            return null;
        }

        var end = ProductIsLateNight(product)
            ? new TimeOnly(2, 30)
            : new TimeOnly(23, 0);
        return new TradingSession(
            "Night",
            new TimeOnly(21, 0),
            end,
            ProductIsLateNight(product),
            true);
    }

    private static TradingSession[] CreateDaySessions() =>
    [
        new("Morning-1", new TimeOnly(9, 0), new TimeOnly(10, 15), false, true),
        new("Morning-2", new TimeOnly(10, 30), new TimeOnly(11, 30), false, true),
        new("Afternoon", new TimeOnly(13, 30), new TimeOnly(15, 0), false, true)
    ];

    private static bool HasNightSession(string exchange, string product)
    {
        if (exchange == "CFFEX")
        {
            return false;
        }

        return exchange switch
        {
            "SHFE" => true,
            "INE" => true,
            "DCE" => !product.StartsWith('S') || product is "SA" or "SM",
            "CZCE" => product is not ("JR" or "LR" or "PM" or "RI" or "RS" or "WH"),
            "GFEX" => product is "SI" or "LC",
            _ => false
        };
    }

    private static bool ProductIsLateNight(string product) =>
        product is "AU" or "AG" or "SC" or "LU" or "BC";
}
