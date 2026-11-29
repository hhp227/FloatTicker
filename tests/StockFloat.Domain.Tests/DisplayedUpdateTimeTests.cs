using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;
using StockFloat.Domain.Services;

namespace StockFloat.Domain.Tests;

public class DisplayedUpdateTimeTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 15, 0, 0, TimeSpan.Zero);

    private static Quote Q(string s, QuoteDataStatus status, int secondsAgo) => new()
    {
        Symbol = s,
        Price = 10m,
        DataStatus = status,
        UpdatedAt = T0.AddSeconds(-secondsAgo),
    };

    [Fact]
    public void SelectsOldestAmongFreshQuotes()
    {
        var result = DisplayedUpdateTime.Select([Q("A", QuoteDataStatus.Live, 3), Q("B", QuoteDataStatus.Delayed, 20), Q("C", QuoteDataStatus.Live, 1)]);

        Assert.Equal(T0.AddSeconds(-20), result);
    }

    [Fact]
    public void IgnoresStaleUnavailableAndErrorQuotes()
    {
        var result = DisplayedUpdateTime.Select(
        [
            Q("A", QuoteDataStatus.Live, 2),
            Q("B", QuoteDataStatus.Stale, 300),
            Q("C", QuoteDataStatus.Error, 500),
            new Quote { Symbol = "D", DataStatus = QuoteDataStatus.Unavailable },
        ]);

        Assert.Equal(T0.AddSeconds(-2), result);
    }

    [Fact]
    public void NoFreshQuotes_ReturnsNull()
    {
        Assert.Null(DisplayedUpdateTime.Select([Q("B", QuoteDataStatus.Stale, 300)]));
    }
}
