namespace StockFloat.Domain.Services;

/// <summary>An average-cost proximity alert: the price came within the configured band of the user's cost.</summary>
public sealed record CostAlert(string Symbol, decimal Price, decimal AverageCost, decimal DiffPercent);

/// <summary>
/// Decides when to raise an average-cost proximity alert. Alerts once when a price enters the ±threshold band around the
/// cost and stays quiet until the price has clearly left the band again (1.5× the threshold), so a price hovering at the
/// edge does not alert on every tick. Not thread-safe; callers serialize access.
/// </summary>
public sealed class CostAlertTracker
{
    public const decimal DefaultThresholdPercent = 1m;
    public const decimal MinThresholdPercent = 0.1m;
    public const decimal MaxThresholdPercent = 50m;
    private const decimal RearmFactor = 1.5m;

    // Symbols currently inside the band, keyed with the cost they were measured against (a new cost re-arms the alert).
    private readonly Dictionary<string, decimal> _inside = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsValidThreshold(decimal percent) => percent is >= MinThresholdPercent and <= MaxThresholdPercent;

    /// <summary>Returns an alert when <paramref name="price"/> has just entered the band; otherwise null.</summary>
    public CostAlert? Evaluate(string symbol, decimal price, decimal averageCost, decimal thresholdPercent)
    {
        if (price <= 0m || averageCost <= 0m)
        {
            return null;
        }

        var threshold = Math.Clamp(thresholdPercent, MinThresholdPercent, MaxThresholdPercent);
        var diffPercent = (price - averageCost) / averageCost * 100m;
        var distance = Math.Abs(diffPercent);

        if (_inside.TryGetValue(symbol, out var armedCost) && armedCost == averageCost)
        {
            if (distance > threshold * RearmFactor)
            {
                _inside.Remove(symbol);
            }

            return null;
        }

        _inside.Remove(symbol);
        if (distance > threshold)
        {
            return null;
        }

        _inside[symbol] = averageCost;
        return new CostAlert(symbol, price, averageCost, Math.Round(diffPercent, 2));
    }

    /// <summary>Forgets every symbol, so the next price inside the band alerts again (e.g. after re-enabling alerts).</summary>
    public void Reset() => _inside.Clear();
}
