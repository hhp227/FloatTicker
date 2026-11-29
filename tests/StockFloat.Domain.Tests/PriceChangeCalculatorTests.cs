using StockFloat.Domain.Services;

namespace StockFloat.Domain.Tests;

public class PriceChangeCalculatorTests
{
    [Theory]
    [InlineData("110", "100", "10", "10.00")]
    [InlineData("95.5", "100", "-4.5", "-4.50")]
    [InlineData("100", "100", "0", "0.00")]
    [InlineData("45.80", "44.84", "0.96", "2.14")]
    public void Compute_ReturnsChangeAndRoundedPercent(string price, string prev, string change, string pct)
    {
        var (c, p) = PriceChangeCalculator.Compute(decimal.Parse(price), decimal.Parse(prev));

        Assert.Equal(decimal.Parse(change), c);
        Assert.Equal(decimal.Parse(pct), p);
    }

    [Fact]
    public void Compute_NullPreviousClose_ReturnsNulls()
    {
        var (c, p) = PriceChangeCalculator.Compute(10m, null);

        Assert.Null(c);
        Assert.Null(p);
    }

    [Fact]
    public void Compute_ZeroPreviousClose_ReturnsNullPercent()
    {
        var (_, p) = PriceChangeCalculator.Compute(10m, 0m);

        Assert.Null(p);
    }

    [Theory]
    [InlineData("0", false)]
    [InlineData("-1", false)]
    [InlineData("0.0001", true)]
    public void IsValidPrice_RejectsNonPositive(string price, bool expected) =>
        Assert.Equal(expected, PriceChangeCalculator.IsValidPrice(decimal.Parse(price)));

    [Fact]
    public void Compute_InvalidPrice_ReturnsNulls()
    {
        var (c, p) = PriceChangeCalculator.Compute(0m, 100m);

        Assert.Null(c);
        Assert.Null(p);
    }
}
