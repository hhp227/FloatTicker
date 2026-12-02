using StockFloat.Domain.Services;

namespace StockFloat.Domain.Tests;

public class CostAlertTrackerTests
{
    [Fact]
    public void Alerts_WhenPriceEntersBand()
    {
        var tracker = new CostAlertTracker();

        Assert.Null(tracker.Evaluate("NVDA", 110m, 100m, 1m));
        var alert = tracker.Evaluate("NVDA", 100.8m, 100m, 1m);

        Assert.NotNull(alert);
        Assert.Equal("NVDA", alert.Symbol);
        Assert.Equal(0.8m, alert.DiffPercent);
    }

    [Fact]
    public void AlertsBelowCostToo()
    {
        var alert = new CostAlertTracker().Evaluate("NVDA", 99.5m, 100m, 1m);

        Assert.Equal(-0.5m, alert?.DiffPercent);
    }

    [Fact]
    public void DoesNotRepeat_WhileInsideOrNearBand()
    {
        var tracker = new CostAlertTracker();
        Assert.NotNull(tracker.Evaluate("NVDA", 100.5m, 100m, 1m));

        Assert.Null(tracker.Evaluate("NVDA", 100.2m, 100m, 1m));
        Assert.Null(tracker.Evaluate("NVDA", 101.3m, 100m, 1m)); // outside, but not past the 1.5% re-arm line
        Assert.Null(tracker.Evaluate("NVDA", 100.9m, 100m, 1m));
    }

    [Fact]
    public void AlertsAgain_AfterLeavingBandClearly()
    {
        var tracker = new CostAlertTracker();
        Assert.NotNull(tracker.Evaluate("NVDA", 100.5m, 100m, 1m));
        Assert.Null(tracker.Evaluate("NVDA", 102m, 100m, 1m));

        Assert.NotNull(tracker.Evaluate("NVDA", 100.9m, 100m, 1m));
    }

    [Fact]
    public void NewAverageCost_RearmsAlert()
    {
        var tracker = new CostAlertTracker();
        Assert.NotNull(tracker.Evaluate("NVDA", 100m, 100m, 1m));

        Assert.NotNull(tracker.Evaluate("NVDA", 100m, 99.5m, 1m));
    }

    [Fact]
    public void Reset_RearmsAll()
    {
        var tracker = new CostAlertTracker();
        Assert.NotNull(tracker.Evaluate("NVDA", 100m, 100m, 1m));
        tracker.Reset();

        Assert.NotNull(tracker.Evaluate("NVDA", 100m, 100m, 1m));
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(100, 0)]
    public void IgnoresMissingValues(decimal price, decimal cost) =>
        Assert.Null(new CostAlertTracker().Evaluate("NVDA", price, cost, 1m));

    [Theory]
    [InlineData(0.1, true)]
    [InlineData(50, true)]
    [InlineData(0.05, false)]
    [InlineData(51, false)]
    public void ValidatesThreshold(decimal value, bool valid) =>
        Assert.Equal(valid, CostAlertTracker.IsValidThreshold(value));
}
