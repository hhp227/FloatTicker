using StockFloat.Domain.Services;

namespace StockFloat.Domain.Tests;

[Trait("Category", "MarketSession")]
public class UsMarketHolidayCalendarTests
{
    public static TheoryData<int, string[]> ExpectedHolidays => new()
    {
        { 2025, ["2025-01-01", "2025-01-20", "2025-02-17", "2025-04-18", "2025-05-26", "2025-06-19", "2025-07-04", "2025-09-01", "2025-11-27", "2025-12-25"] },
        { 2026, ["2026-01-01", "2026-01-19", "2026-02-16", "2026-04-03", "2026-05-25", "2026-06-19", "2026-07-03", "2026-09-07", "2026-11-26", "2026-12-25"] },
        { 2027, ["2027-01-01", "2027-01-18", "2027-02-15", "2027-03-26", "2027-05-31", "2027-06-18", "2027-07-05", "2027-09-06", "2027-11-25", "2027-12-24"] },
        // 2028-01-01 is a Saturday: not observed (no Friday Dec 31 closure)
        { 2028, ["2028-01-17", "2028-02-21", "2028-04-14", "2028-05-29", "2028-06-19", "2028-07-04", "2028-09-04", "2028-11-23", "2028-12-25"] },
    };

    [Theory]
    [MemberData(nameof(ExpectedHolidays))]
    public void Holidays_MatchExchangeSchedule(int year, string[] expected)
    {
        var actual = UsMarketHolidayCalendar.GetHolidays(year).Select(h => h.Date.ToString("yyyy-MM-dd")).ToArray();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void NewYearOnSaturday_PreviousFridayIsTradingDay()
    {
        Assert.False(UsMarketHolidayCalendar.IsHoliday(new DateOnly(2027, 12, 31)));
    }

    [Theory]
    [InlineData("2025-07-03")]
    [InlineData("2025-11-28")]
    [InlineData("2025-12-24")]
    [InlineData("2026-11-27")]
    [InlineData("2026-12-24")]
    [InlineData("2027-11-26")]
    [InlineData("2028-07-03")]
    [InlineData("2028-11-24")]
    public void EarlyClose_At1300(string date)
    {
        Assert.Equal(new TimeOnly(13, 0), UsMarketHolidayCalendar.GetEarlyClose(DateOnly.Parse(date)));
    }

    [Theory]
    [InlineData("2026-07-02")] // July 3 2026 is the observed holiday
    [InlineData("2027-12-23")] // Dec 24 2027 is the observed holiday
    [InlineData("2028-12-22")] // Dec 24 2028 is a Sunday
    [InlineData("2026-12-23")]
    public void NoEarlyClose(string date)
    {
        Assert.Null(UsMarketHolidayCalendar.GetEarlyClose(DateOnly.Parse(date)));
    }

    [Theory]
    [InlineData(2025, "2025-04-20")]
    [InlineData(2026, "2026-04-05")]
    [InlineData(2027, "2027-03-28")]
    [InlineData(2028, "2028-04-16")]
    public void EasterSunday(int year, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), UsMarketHolidayCalendar.EasterSunday(year));
}
