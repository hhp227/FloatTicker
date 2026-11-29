namespace StockFloat.Domain.Services;

/// <summary>Change / change-percent against the previous close (PRD §3.2, §3.3).</summary>
public static class PriceChangeCalculator
{
    public static bool IsValidPrice(decimal price) => price > 0m;

    /// <returns>Change and percent (2 dp, away from zero). Null when it cannot be computed — never 0 as a placeholder.</returns>
    public static (decimal? Change, decimal? ChangePercent) Compute(decimal price, decimal? previousClose)
    {
        if (!IsValidPrice(price) || previousClose is null)
        {
            return (null, null);
        }

        var change = price - previousClose.Value;
        if (previousClose.Value <= 0m)
        {
            return (null, null);
        }

        var percent = Math.Round(change / previousClose.Value * 100m, 2, MidpointRounding.AwayFromZero);
        return (change, percent);
    }
}
