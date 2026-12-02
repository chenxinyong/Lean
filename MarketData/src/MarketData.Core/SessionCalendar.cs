using MarketData.Abstractions;

namespace MarketData.Core;

public sealed class SessionCalendar
{
    private readonly IReadOnlyCollection<TradingSession> _sessions;
    private readonly TimeZoneInfo _timeZone;

    public SessionCalendar(
        IEnumerable<TradingSession> sessions,
        TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        _timeZone = timeZone ?? throw new ArgumentNullException(nameof(timeZone));
        _sessions = sessions.ToArray();
        if (_sessions.Count == 0)
        {
            throw new ArgumentException("At least one trading session is required.", nameof(sessions));
        }
    }

    public bool TryResolve(DateTimeOffset marketTime, out TradingSessionMatch match)
    {
        var localTime = TimeZoneInfo.ConvertTime(marketTime, _timeZone);
        var localDate = DateOnly.FromDateTime(localTime.DateTime);

        foreach (var session in _sessions)
        {
            for (var offset = -1; offset <= 0; offset++)
            {
                var startDate = localDate.AddDays(offset);
                var start = CreateOffset(startDate, session.StartTime);
                var end = session.CrossesMidnight
                    ? CreateOffset(startDate.AddDays(1), session.EndTime)
                    : CreateOffset(startDate, session.EndTime);

                if (localTime < start || localTime >= end)
                {
                    continue;
                }

                var tradingDay = GetTradingDay(startDate, start, end, session);
                match = new TradingSessionMatch(
                    session,
                    start,
                    end,
                    localTime,
                    tradingDay);
                return true;
            }
        }

        match = default;
        return false;
    }

    private static DateOnly GetTradingDay(
        DateOnly startDate,
        DateTimeOffset start,
        DateTimeOffset end,
        TradingSession session)
    {
        if (!session.CrossesMidnight && start.TimeOfDay < TimeSpan.FromHours(18))
        {
            return startDate;
        }

        var candidate = session.CrossesMidnight
            ? DateOnly.FromDateTime(end.DateTime)
            : startDate.AddDays(1);
        return NextBusinessDay(candidate);
    }

    private DateTimeOffset CreateOffset(DateOnly date, TimeOnly time)
    {
        var dateTime = date.ToDateTime(time, DateTimeKind.Unspecified);
        var offset = _timeZone.GetUtcOffset(dateTime);
        return new DateTimeOffset(dateTime, offset);
    }

    private static DateOnly NextBusinessDay(DateOnly date)
    {
        while (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            date = date.AddDays(1);
        }

        return date;
    }
}
