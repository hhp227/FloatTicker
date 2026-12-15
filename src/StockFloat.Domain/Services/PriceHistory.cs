using StockFloat.Domain.Models;

namespace StockFloat.Domain.Services;

/// <summary>
/// Per-symbol intraday price series with one point per minute (the latest price in that minute). The series belongs to
/// a trading day (04:00 ET → 04:00 ET next day); the first point of a newer day starts a new series. Bounded size.
/// </summary>
public sealed class PriceHistory
{
    /// <summary>16 h of extended session at one point per minute.</summary>
    public const int MaxPoints = 960;

    private static readonly TimeSpan DayStartOffset = TimeSpan.FromHours(4);
    private readonly List<PricePoint> _points = [];
    private readonly Func<DateTimeOffset, DateTimeOffset> _toMarketTime;
    private DateOnly? _day;

    /// <param name="toMarketTime">Converts an instant to exchange-local (America/New_York) time.</param>
    public PriceHistory(Func<DateTimeOffset, DateTimeOffset> toMarketTime)
    {
        _toMarketTime = toMarketTime;
    }

    public int Count => _points.Count;

    public DateOnly? TradingDay => _day;

    public DateOnly TradingDayOf(DateTimeOffset instant) =>
        DateOnly.FromDateTime((_toMarketTime(instant) - DayStartOffset).DateTime);

    public void Add(PricePoint point)
    {
        if (!PriceChangeCalculator.IsValidPrice(point.Price))
        {
            return;
        }

        var day = TradingDayOf(point.Time);
        if (_day is { } current && day < current)
        {
            return; // stale point from a previous day
        }

        if (_day != day)
        {
            _points.Clear();
            _day = day;
        }

        if (_points.Count > 0)
        {
            var last = _points[^1];
            if (point.Time < last.Time && MinuteOf(point.Time) < MinuteOf(last.Time))
            {
                return; // out of order: older minute already closed
            }

            if (MinuteOf(point.Time) == MinuteOf(last.Time))
            {
                // A live tick refreshes the minute's price but must not drop the bar volume a provider supplied, nor
                // the minute's open/high/low: a 53.40 tick followed by 53.39 keeps 53.40 as the minute's high.
                var latest = point.Time >= last.Time ? point : last;
                _points[^1] = latest with
                {
                    Volume = latest.Volume ?? (point.Time >= last.Time ? last.Volume : point.Volume),
                    Open = last.Open ?? point.Open,
                    High = Math.Max(HighOf(last), HighOf(point)),
                    Low = Math.Min(LowOf(last), LowOf(point)),
                };
                return;
            }
        }

        _points.Add(point);
        if (_points.Count > MaxPoints)
        {
            _points.RemoveAt(0);
        }
    }

    /// <summary>Replaces the series with provider history (merged with nothing older than it).</summary>
    public void Seed(IEnumerable<PricePoint> points)
    {
        var observed = _points.ToList();
        _points.Clear();
        _day = null;
        foreach (var p in points.OrderBy(p => p.Time).Concat(observed))
        {
            Add(p);
        }
    }

    public IReadOnlyList<PricePoint> Snapshot() => [.. _points];

    private static decimal HighOf(PricePoint p) => p.High is { } h && h > p.Price ? h : p.Price;

    private static decimal LowOf(PricePoint p) => p.Low is { } l && l > 0m && l < p.Price ? l : p.Price;

    private static long MinuteOf(DateTimeOffset t) => t.ToUnixTimeSeconds() / 60;
}
