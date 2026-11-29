using StockFloat.Domain.Enums;

namespace StockFloat.Domain.Services;

/// <summary>
/// US market session from exchange-local time (America/New_York), including DST, weekends, holidays and early
/// closes (FR-024, FR-025). Independent of the PC's own time zone.
/// </summary>
public sealed class MarketSessionCalculator
{
    public static readonly TimeOnly PreMarketOpen = new(4, 0);
    public static readonly TimeOnly RegularOpen = new(9, 30);
    public static readonly TimeOnly RegularClose = new(16, 0);
    public static readonly TimeOnly AfterHoursClose = new(20, 0);
    public static readonly TimeOnly EarlyCloseAfterHoursEnd = new(17, 0);

    private readonly TimeProvider _time;

    public MarketSessionCalculator(
        TimeProvider time,
        string zoneId = "America/New_York",
        IReadOnlyList<string>? fallbackZoneIds = null)
    {
        _time = time;
        Zone = ResolveZone(zoneId, fallbackZoneIds ?? ["Eastern Standard Time"]);
    }

    /// <summary>Null when neither the IANA nor the Windows id can be resolved → <see cref="MarketSession.Unknown"/>.</summary>
    public TimeZoneInfo? Zone { get; }

    public MarketSession Current => GetSession(_time.GetUtcNow());

    public DateTimeOffset ToMarketTime(DateTimeOffset instant) =>
        Zone is null ? instant : TimeZoneInfo.ConvertTime(instant, Zone);

    public MarketSession GetSession(DateTimeOffset instant)
    {
        if (Zone is null)
        {
            return MarketSession.Unknown;
        }

        var local = TimeZoneInfo.ConvertTime(instant, Zone);
        var date = DateOnly.FromDateTime(local.DateTime);
        if (!UsMarketHolidayCalendar.IsTradingDay(date))
        {
            return MarketSession.Closed;
        }

        var t = TimeOnly.FromDateTime(local.DateTime);
        var early = UsMarketHolidayCalendar.GetEarlyClose(date);
        var regularEnd = early ?? RegularClose;
        var afterEnd = early is null ? AfterHoursClose : EarlyCloseAfterHoursEnd;

        if (t < PreMarketOpen)
        {
            return MarketSession.Closed;
        }

        if (t < RegularOpen)
        {
            return MarketSession.PreMarket;
        }

        if (t < regularEnd)
        {
            return MarketSession.Regular;
        }

        return t < afterEnd ? MarketSession.AfterHours : MarketSession.Closed;
    }

    private static TimeZoneInfo? ResolveZone(string id, IReadOnlyList<string> fallbacks)
    {
        foreach (var candidate in fallbacks.Prepend(id))
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(candidate);
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }

        return null;
    }
}
