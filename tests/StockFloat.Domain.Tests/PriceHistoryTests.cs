using StockFloat.Domain.Models;
using StockFloat.Domain.Services;

namespace StockFloat.Domain.Tests;

public class PriceHistoryTests
{
    private static readonly MarketSessionCalculator Clock = new(TimeProvider.System);

    // Monday 2026-11-30 10:00 ET
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 15, 0, 0, TimeSpan.Zero);

    private static PriceHistory Create() => new(Clock.ToMarketTime);

    [Fact]
    public void SameMinute_LiveTickKeepsTheBarVolume()
    {
        var h = Create();
        h.Add(new(T0, 10m, Volume: 500));
        h.Add(new(T0.AddSeconds(20), 11m));

        var point = Assert.Single(h.Snapshot());
        Assert.Equal((11m, 500L), (point.Price, point.Volume));
    }

    [Fact]
    public void SameMinute_KeepsLatestPriceOnly()
    {
        var h = Create();
        h.Add(new(T0, 10m));
        h.Add(new(T0.AddSeconds(20), 11m));
        h.Add(new(T0.AddSeconds(59), 12m));

        Assert.Equal([12m], h.Snapshot().Select(p => p.Price));
    }

    [Fact]
    public void SameMinute_KeepsTheMinutesHighAndLow()
    {
        var h = Create();
        h.Add(new(T0, 53.30m));
        h.Add(new(T0.AddSeconds(10), 53.40m));
        h.Add(new(T0.AddSeconds(20), 53.25m));
        h.Add(new(T0.AddSeconds(30), 53.39m));

        var point = Assert.Single(h.Snapshot());
        Assert.Equal((53.39m, 53.40m, 53.25m), (point.Price, point.High, point.Low));
    }

    [Fact]
    public void SameMinute_LiveTickExtendsTheProviderBar()
    {
        var h = Create();
        h.Add(new(T0, 10m, Volume: 500, Open: 9.5m, High: 10.5m, Low: 9m));
        h.Add(new(T0.AddSeconds(20), 11m));

        var point = Assert.Single(h.Snapshot());
        Assert.Equal((11m, 9.5m, 11m, 9m, 500L), (point.Price, point.Open, point.High, point.Low, point.Volume));
    }

    [Fact]
    public void NewMinute_AppendsPoint()
    {
        var h = Create();
        h.Add(new(T0, 10m));
        h.Add(new(T0.AddMinutes(1), 11m));
        h.Add(new(T0.AddMinutes(5), 9m));

        Assert.Equal([10m, 11m, 9m], h.Snapshot().Select(p => p.Price));
    }

    [Fact]
    public void InvalidPrices_AreIgnored()
    {
        var h = Create();
        h.Add(new(T0, 0m));
        h.Add(new(T0.AddMinutes(1), -1m));

        Assert.Equal(0, h.Count);
    }

    [Fact]
    public void OutOfOrderOlderMinute_IsIgnored()
    {
        var h = Create();
        h.Add(new(T0.AddMinutes(2), 10m));
        h.Add(new(T0, 99m));

        Assert.Equal([10m], h.Snapshot().Select(p => p.Price));
    }

    [Fact]
    public void NewTradingDay_StartsNewSeries_At4amEt()
    {
        var h = Create();
        h.Add(new(T0, 10m));                                  // Mon 10:00 ET
        h.Add(new(T0.AddHours(17).AddMinutes(59), 11m));      // Tue 03:59 ET → still Monday's day
        Assert.Equal(2, h.Count);

        h.Add(new(T0.AddHours(18), 12m));                     // Tue 04:00 ET → new day

        Assert.Equal([12m], h.Snapshot().Select(p => p.Price));
        Assert.Equal(new DateOnly(2026, 12, 1), h.TradingDay);
    }

    [Fact]
    public void PointFromPreviousDay_IsIgnored()
    {
        var h = Create();
        h.Add(new(T0.AddDays(1), 10m));
        h.Add(new(T0, 5m));

        Assert.Equal([10m], h.Snapshot().Select(p => p.Price));
    }

    [Fact]
    public void Size_IsBounded()
    {
        var h = Create();
        var start = new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero); // 04:00 ET
        for (var i = 0; i < PriceHistory.MaxPoints + 50; i++)
        {
            h.Add(new(start.AddMinutes(i), 10m + i));
        }

        Assert.Equal(PriceHistory.MaxPoints, h.Count);
        Assert.Equal(10m + PriceHistory.MaxPoints + 49, h.Snapshot()[^1].Price);
    }

    [Fact]
    public void Seed_MergesProviderHistoryWithObservedPoints()
    {
        var h = Create();
        h.Add(new(T0.AddMinutes(10), 20m));

        h.Seed([new(T0, 18m), new(T0.AddMinutes(5), 19m)]);

        Assert.Equal([18m, 19m, 20m], h.Snapshot().Select(p => p.Price));
    }
}
