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
}
