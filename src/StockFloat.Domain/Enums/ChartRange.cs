namespace StockFloat.Domain.Enums;

/// <summary>Time span shown by the detail chart.</summary>
public enum ChartRange
{
    /// <summary>Last 60 minutes of the current trading day.</summary>
    Hour,

    /// <summary>Current trading day (intraday).</summary>
    Day,

    /// <summary>About the last week, from minute bars.</summary>
    Week,

    Month,
    ThreeMonths,
    Year,

    /// <summary>All available daily history.</summary>
    All,

    /// <summary>
    /// About two years of daily bars. Not offered as a range button: it seeds long moving averages (e.g. 200 days) so they
    /// start at the left edge of the 1M/3M/1Y charts.
    /// </summary>
    TwoYears,
}
