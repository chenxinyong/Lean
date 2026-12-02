using MarketData.Core;
using NUnit.Framework;

namespace MarketData.Ctp.Tests;

public sealed class SessionCalendarTests
{
    [Test]
    public void ResolvesRegularDayAndBreakPeriods()
    {
        var calendar = ChinaFuturesSessions.Create("SHFE", "RB");

        Assert.Multiple(() =>
        {
            Assert.That(
                calendar.TryResolve(MarketTime(2026, 12, 3, 9, 30), out var morning),
                Is.True);
            Assert.That(morning.Session.Id, Is.EqualTo("Morning-1"));
            Assert.That(morning.TradingDay, Is.EqualTo(new DateOnly(2026, 12, 3)));

            Assert.That(
                calendar.TryResolve(MarketTime(2026, 12, 3, 10, 20), out _),
                Is.False);
            Assert.That(
                calendar.TryResolve(MarketTime(2026, 12, 3, 13, 30), out var afternoon),
                Is.True);
            Assert.That(afternoon.Session.Id, Is.EqualTo("Afternoon"));
        });
    }

    [TestCase("RB", "Night")]
    [TestCase("AU", "Night")]
    public void AssignsEarlyNightSessionToNextTradingDay(
        string product,
        string expectedSession)
    {
        var calendar = ChinaFuturesSessions.Create("SHFE", product);

        Assert.That(
            calendar.TryResolve(MarketTime(2026, 12, 3, 21, 30), out var match),
            Is.True);
        Assert.That(match.Session.Id, Is.EqualTo(expectedSession));
        Assert.That(match.TradingDay, Is.EqualTo(new DateOnly(2026, 12, 4)));
    }

    [Test]
    public void ResolvesPostMidnightSessionAndRollsWeekend()
    {
        var calendar = ChinaFuturesSessions.Create("SHFE", "AU");

        Assert.That(
            calendar.TryResolve(MarketTime(2026, 12, 5, 1, 30), out var match),
            Is.True);
        Assert.That(match.Session.Id, Is.EqualTo("Night"));
        Assert.That(match.TradingDay, Is.EqualTo(new DateOnly(2026, 12, 7)));
    }

    [Test]
    public void ExcludesProductsWithoutNightSessions()
    {
        var calendar = ChinaFuturesSessions.Create("CZCE", "WH");

        Assert.That(
            calendar.TryResolve(MarketTime(2026, 12, 3, 21, 30), out _),
            Is.False);
    }

    private static DateTimeOffset MarketTime(
        int year,
        int month,
        int day,
        int hour,
        int minute) =>
        new(year, month, day, hour, minute, 0, TimeSpan.FromHours(8));
}
