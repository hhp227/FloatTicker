using StockFloat.Domain.Models;

namespace StockFloat.Domain.Services;

/// <summary>Simple moving averages over chart bars.</summary>
public static class MovingAverage
{
    public const int MinPeriod = 2;
    public const int MaxPeriod = 200;
    public const int MaxLines = 3;

    public static IReadOnlyList<int> DefaultPeriods { get; } = [5, 20, 60];

    /// <summary>
    /// Average of the last <paramref name="period"/> closes at each point; null until enough bars exist. Values are
    /// aligned with <paramref name="points"/>.
    /// </summary>
    public static decimal?[] Compute(IReadOnlyList<PricePoint> points, int period)
    {
        var result = new decimal?[points.Count];
        if (period < 1)
        {
            return result;
        }

        var sum = 0m;
        for (var i = 0; i < points.Count; i++)
        {
            sum += points[i].Price;
            if (i >= period)
            {
                sum -= points[i - period].Price;
            }

            if (i >= period - 1)
            {
                result[i] = sum / period;
            }
        }

        return result;
    }

    /// <summary>
    /// Moving average for the shown <paramref name="points"/>, seeded with <paramref name="history"/> bars that lie
    /// before the first shown point so long periods (e.g. 200 days) have values from the left edge. The result is
    /// aligned with <paramref name="points"/>.
    /// </summary>
    public static decimal?[] ComputeWithHistory(IReadOnlyList<PricePoint> points, IReadOnlyList<PricePoint>? history, int period)
    {
        if (points.Count == 0)
        {
            return [];
        }

        var first = points[0].Time;
        var earlier = history?.Where(p => p.Time < first).OrderBy(p => p.Time).ToList() ?? [];
        if (earlier.Count == 0)
        {
            return Compute(points, period);
        }

        var all = Compute([.. earlier, .. points], period);
        return all[earlier.Count..];
    }

    /// <summary>Parses "5, 20, 60": valid, distinct periods in ascending order, at most <see cref="MaxLines"/>.</summary>
    public static bool TryParsePeriods(string? text, out IReadOnlyList<int> periods)
    {
        periods = [];
        var parts = (text ?? string.Empty).Split([',', ' ', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var list = new List<int>();
        foreach (var part in parts)
        {
            if (!int.TryParse(part, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)
                || n is < MinPeriod or > MaxPeriod)
            {
                return false;
            }

            list.Add(n);
        }

        list = list.Distinct().Order().ToList();
        if (list.Count is 0 or > MaxLines)
        {
            return false;
        }

        periods = list;
        return true;
    }

    /// <summary>Keeps only valid periods (for settings read from disk); falls back to the defaults when none are left.</summary>
    public static IReadOnlyList<int> Sanitize(IReadOnlyList<int>? periods)
    {
        var list = (periods ?? []).Where(p => p is >= MinPeriod and <= MaxPeriod).Distinct().Order().Take(MaxLines).ToList();
        return list.Count > 0 ? list : DefaultPeriods;
    }
}
