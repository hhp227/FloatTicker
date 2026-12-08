using StockFloat.Domain.Models;
using StockFloat.Domain.Services;

namespace StockFloat.Domain.Tests;

public class MovingAverageTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);

    private static List<PricePoint> Points(params decimal[] prices) =>
        prices.Select((p, i) => new PricePoint(T0.AddMinutes(i), p)).ToList();

    [Fact]
    public void Compute_IsNullUntilEnoughBars_ThenTheAverage()
    {
        var values = MovingAverage.Compute(Points(1m, 2m, 3m, 4m, 5m), 3);

        Assert.Equal([null, null, 2m, 3m, 4m], values);
    }

    [Fact]
    public void Compute_PeriodLongerThanSeries_IsAllNull() =>
        Assert.All(MovingAverage.Compute(Points(1m, 2m), 5), v => Assert.Null(v));

    [Fact]
    public void ComputeWithHistory_LongPeriodHasValuesFromTheFirstShownBar()
    {
        // 250 earlier daily bars + 60 shown bars: a 200-bar average must cover every shown bar.
        var history = Enumerable.Range(0, 310).Select(i => new PricePoint(T0.AddDays(i), 100m + i)).ToList();
        var shown = history.Skip(250).ToList();

        var values = MovingAverage.ComputeWithHistory(shown, history, 200);

        Assert.Equal(shown.Count, values.Length);
        Assert.All(values, v => Assert.NotNull(v));
        Assert.Equal(Enumerable.Range(51, 200).Average(i => 100m + i), values[0]); // bars 51..250
    }

    [Fact]
    public void ComputeWithHistory_IgnoresHistoryOverlappingTheShownBars()
    {
        var shown = Points(10m, 20m, 30m);
        var overlapping = Points(999m, 999m, 999m); // same times as the shown bars: must not be used

        Assert.Equal(MovingAverage.Compute(shown, 2), MovingAverage.ComputeWithHistory(shown, overlapping, 2));
    }

    [Fact]
    public void ComputeWithHistory_WithoutEnoughHistory_StartsWhenEnoughBarsExist()
    {
        var history = Points(1m, 2m); // 2 earlier bars
        var shown = history.Concat(Points(3m, 4m, 5m).Select((p, i) => p with { Time = T0.AddMinutes(10 + i) })).Skip(2).ToList();

        var values = MovingAverage.ComputeWithHistory(shown, history, 4);

        Assert.Equal([null, 2.5m, 3.5m], values);
    }

    [Theory]
    [InlineData("5, 20, 60", new[] { 5, 20, 60 })]
    [InlineData("60,20", new[] { 20, 60 })]
    [InlineData(" 10 ", new[] { 10 })]
    [InlineData("20 20 5", new[] { 5, 20 })]
    public void TryParsePeriods_AcceptsValidLists(string text, int[] expected)
    {
        Assert.True(MovingAverage.TryParsePeriods(text, out var periods));
        Assert.Equal(expected, periods);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("201")]
    [InlineData("5, 10, 20, 60")]
    [InlineData("5, abc")]
    [InlineData("-5")]
    [InlineData("5.5")]
    public void TryParsePeriods_RejectsInvalidInput(string text) =>
        Assert.False(MovingAverage.TryParsePeriods(text, out _));

    [Fact]
    public void Sanitize_DropsInvalidAndFallsBackToDefaults()
    {
        Assert.Equal([5, 20], MovingAverage.Sanitize([20, 5, 0, 500, 5]));
        Assert.Equal(MovingAverage.DefaultPeriods, MovingAverage.Sanitize([]));
        Assert.Equal(MovingAverage.DefaultPeriods, MovingAverage.Sanitize(null));
    }
}
