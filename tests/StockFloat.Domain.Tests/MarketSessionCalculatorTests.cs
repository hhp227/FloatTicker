using Microsoft.Extensions.Time.Testing;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Services;

namespace StockFloat.Domain.Tests;

[Trait("Category", "MarketSession")]
public class MarketSessionCalculatorTests
{
    private static readonly MarketSessionCalculator Calc = new(TimeProvider.System);

    private static DateTimeOffset Utc(string iso) => DateTimeOffset.Parse(iso + "Z", System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    // Monday 2026-11-30 (EST, UTC-5)
    [InlineData("2026-11-30T08:59:59", MarketSession.Closed)]     // 03:59:59 ET
    [InlineData("2026-11-30T09:00:00", MarketSession.PreMarket)]  // 04:00 ET
    [InlineData("2026-11-30T14:29:59", MarketSession.PreMarket)]  // 09:29:59 ET
    [InlineData("2026-11-30T14:30:00", MarketSession.Regular)]    // 09:30 ET
    [InlineData("2026-11-30T20:59:59", MarketSession.Regular)]    // 15:59:59 ET
    [InlineData("2026-11-30T21:00:00", MarketSession.AfterHours)] // 16:00 ET
    [InlineData("2026-12-01T00:59:59", MarketSession.AfterHours)] // 19:59:59 ET
    [InlineData("2026-12-01T01:00:00", MarketSession.Closed)]     // 20:00 ET
    public void WeekdayBoundaries(string utc, MarketSession expected) =>
        Assert.Equal(expected, Calc.GetSession(Utc(utc)));

    [Theory]
    [InlineData("2026-11-28T15:00:00")] // Saturday
    [InlineData("2026-11-29T15:00:00")] // Sunday
    [InlineData("2026-11-26T15:00:00")] // Thanksgiving
    [InlineData("2026-04-03T15:00:00")] // Good Friday
    [InlineData("2026-06-19T15:00:00")] // Juneteenth
    public void WeekendsAndHolidays_AreClosed(string utc) =>
        Assert.Equal(MarketSession.Closed, Calc.GetSession(Utc(utc)));

    [Theory]
    // Day after Thanksgiving 2026-11-27: regular until 13:00 ET (18:00 UTC), after-hours until 17:00 ET
    [InlineData("2026-11-27T17:59:00", MarketSession.Regular)]
    [InlineData("2026-11-27T18:00:00", MarketSession.AfterHours)]
    [InlineData("2026-11-27T21:59:00", MarketSession.AfterHours)]
    [InlineData("2026-11-27T22:00:00", MarketSession.Closed)]
    public void EarlyClose(string utc, MarketSession expected) =>
        Assert.Equal(expected, Calc.GetSession(Utc(utc)));

    [Theory]
    // DST starts 2026-03-08: Monday 03-09 09:30 EDT = 13:30 UTC; Friday 03-06 09:30 EST = 14:30 UTC
    [InlineData("2026-03-06T14:29:00", MarketSession.PreMarket)]
    [InlineData("2026-03-06T14:30:00", MarketSession.Regular)]
    [InlineData("2026-03-09T13:29:00", MarketSession.PreMarket)]
    [InlineData("2026-03-09T13:30:00", MarketSession.Regular)]
    // DST ends 2026-11-01: Friday 10-30 16:00 EDT = 20:00 UTC; Monday 11-02 16:00 EST = 21:00 UTC
    [InlineData("2026-10-30T20:00:00", MarketSession.AfterHours)]
    [InlineData("2026-11-02T20:00:00", MarketSession.Regular)]
    [InlineData("2026-11-02T21:00:00", MarketSession.AfterHours)]
    public void DaylightSavingTransitions(string utc, MarketSession expected) =>
        Assert.Equal(expected, Calc.GetSession(Utc(utc)));

    [Fact]
    public void Current_UsesTimeProvider()
    {
        var fake = new FakeTimeProvider(Utc("2026-11-30T15:00:00"));
        var calc = new MarketSessionCalculator(fake);

        Assert.Equal(MarketSession.Regular, calc.Current);
    }

    [Fact]
    public void UnresolvableTimeZone_IsUnknown()
    {
        var calc = new MarketSessionCalculator(TimeProvider.System, "Not/AZone", fallbackZoneIds: []);

        Assert.Equal(MarketSession.Unknown, calc.GetSession(Utc("2026-11-30T15:00:00")));
    }

    [Fact]
    public void ToMarketTime_ConvertsToEastern()
    {
        var et = Calc.ToMarketTime(Utc("2026-11-30T15:00:00"));

        Assert.Equal(10, et.Hour);
        Assert.Equal(TimeSpan.FromHours(-5), et.Offset);
    }
}
