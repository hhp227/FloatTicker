namespace StockFloat.Domain.Services;

/// <summary>
/// Rule-based NYSE/Nasdaq full-day holidays and 13:00 ET early closes (research R5). Unscheduled closures
/// (e.g. national days of mourning) are not predictable and are not modelled; provider status takes precedence.
/// </summary>
public static class UsMarketHolidayCalendar
{
    public static readonly TimeOnly EarlyCloseTime = new(13, 0);

    public static IReadOnlyList<(DateOnly Date, string Name)> GetHolidays(int year)
    {
        var list = new List<(DateOnly, string)>(10);
        var newYear = new DateOnly(year, 1, 1);
        if (newYear.DayOfWeek != DayOfWeek.Saturday)
        {
            list.Add((Observed(newYear), "New Year's Day")); // Saturday New Year is not observed on Dec 31
        }

        list.Add((NthWeekday(year, 1, DayOfWeek.Monday, 3), "Martin Luther King Jr. Day"));
        list.Add((NthWeekday(year, 2, DayOfWeek.Monday, 3), "Washington's Birthday"));
        list.Add((EasterSunday(year).AddDays(-2), "Good Friday"));
        list.Add((LastWeekday(year, 5, DayOfWeek.Monday), "Memorial Day"));
        if (year >= 2022)
        {
            list.Add((Observed(new DateOnly(year, 6, 19)), "Juneteenth"));
        }

        list.Add((Observed(new DateOnly(year, 7, 4)), "Independence Day"));
        list.Add((NthWeekday(year, 9, DayOfWeek.Monday, 1), "Labor Day"));
        list.Add((NthWeekday(year, 11, DayOfWeek.Thursday, 4), "Thanksgiving Day"));
        list.Add((Observed(new DateOnly(year, 12, 25)), "Christmas Day"));
        return list;
    }

    public static bool IsHoliday(DateOnly date) => GetHolidays(date.Year).Any(h => h.Date == date);

    public static bool IsTradingDay(DateOnly date) =>
        date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !IsHoliday(date);

    /// <summary>13:00 ET on July 3, the day after Thanksgiving and Christmas Eve when they are trading days.</summary>
    public static TimeOnly? GetEarlyClose(DateOnly date)
    {
        if (!IsTradingDay(date))
        {
            return null;
        }

        var dayAfterThanksgiving = NthWeekday(date.Year, 11, DayOfWeek.Thursday, 4).AddDays(1);
        var isEarly = date == new DateOnly(date.Year, 7, 3)
                      || date == dayAfterThanksgiving
                      || date == new DateOnly(date.Year, 12, 24);
        return isEarly ? EarlyCloseTime : null;
    }

    /// <summary>Anonymous Gregorian algorithm.</summary>
    public static DateOnly EasterSunday(int year)
    {
        var a = year % 19;
        var b = year / 100;
        var c = year % 100;
        var d = b / 4;
        var e = b % 4;
        var f = (b + 8) / 25;
        var g = (b - f + 1) / 3;
        var h = ((19 * a) + b - d - g + 15) % 30;
        var i = c / 4;
        var k = c % 4;
        var l = (32 + (2 * e) + (2 * i) - h - k) % 7;
        var m = (a + (11 * h) + (22 * l)) / 451;
        var month = (h + l - (7 * m) + 114) / 31;
        var day = ((h + l - (7 * m) + 114) % 31) + 1;
        return new DateOnly(year, month, day);
    }

    private static DateOnly Observed(DateOnly date) => date.DayOfWeek switch
    {
        DayOfWeek.Saturday => date.AddDays(-1),
        DayOfWeek.Sunday => date.AddDays(1),
        _ => date,
    };

    private static DateOnly NthWeekday(int year, int month, DayOfWeek day, int n)
    {
        var first = new DateOnly(year, month, 1);
        var offset = ((int)day - (int)first.DayOfWeek + 7) % 7;
        return first.AddDays(offset + ((n - 1) * 7));
    }

    private static DateOnly LastWeekday(int year, int month, DayOfWeek day)
    {
        var last = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        var offset = ((int)last.DayOfWeek - (int)day + 7) % 7;
        return last.AddDays(-offset);
    }
}
