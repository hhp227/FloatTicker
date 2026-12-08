using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;
using StockFloat.Domain.Services;

namespace StockFloat.Domain.Tests;

public class QuoteStatusEvaluatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 15, 0, 0, TimeSpan.Zero);

    private static Quote WithValue(TimeSpan age) => new()
    {
        Symbol = "NVDA",
        Price = 180m,
        UpdatedAt = Now - age,
    };

    [Fact]
    public void QuoteRealTimeFlag_OverridesProvider()
    {
        var q = WithValue(TimeSpan.FromSeconds(5)) with { IsRealTime = false };

        Assert.Equal(QuoteDataStatus.Delayed, QuoteStatusEvaluator.Evaluate(q, true, MarketSession.Regular, Now));
    }

    [Fact]
    public void NoValue_WithError_IsError()
    {
        var q = new Quote { Symbol = "NVDA", ErrorReason = "boom" };

        Assert.Equal(QuoteDataStatus.Error, QuoteStatusEvaluator.Evaluate(q, true, MarketSession.Regular, Now));
    }

    [Fact]
    public void NoValue_NoError_IsUnavailable()
    {
        var q = new Quote { Symbol = "NVDA" };

        Assert.Equal(QuoteDataStatus.Unavailable, QuoteStatusEvaluator.Evaluate(q, true, MarketSession.Regular, Now));
    }

    [Fact]
    public void Unsupported_IsUnavailable_EvenWithOldValue()
    {
        var q = WithValue(TimeSpan.Zero) with { IsUnsupported = true };

        Assert.Equal(QuoteDataStatus.Unavailable, QuoteStatusEvaluator.Evaluate(q, true, MarketSession.Regular, Now));
    }

    [Theory]
    [InlineData(MarketSession.Regular)]
    [InlineData(MarketSession.PreMarket)]
    [InlineData(MarketSession.AfterHours)]
    [InlineData(MarketSession.Unknown)]
    public void OpenSession_SixtySecondsWithoutUpdate_IsStale(MarketSession session)
    {
        Assert.Equal(QuoteDataStatus.Stale, QuoteStatusEvaluator.Evaluate(WithValue(TimeSpan.FromSeconds(60)), true, session, Now));
    }

    [Fact]
    public void OpenSession_FiftyNineSeconds_IsNotStale()
    {
        Assert.Equal(QuoteDataStatus.Live, QuoteStatusEvaluator.Evaluate(WithValue(TimeSpan.FromSeconds(59)), true, MarketSession.Regular, Now));
    }

    [Fact]
    public void ClosedSession_NeverStale()
    {
        Assert.Equal(QuoteDataStatus.Delayed, QuoteStatusEvaluator.Evaluate(WithValue(TimeSpan.FromHours(5)), false, MarketSession.Closed, Now));
    }

    [Theory]
    [InlineData(true, QuoteDataStatus.Live)]
    [InlineData(false, QuoteDataStatus.Delayed)]
    public void FreshValue_DependsOnProviderRealTime(bool realTime, QuoteDataStatus expected)
    {
        Assert.Equal(expected, QuoteStatusEvaluator.Evaluate(WithValue(TimeSpan.FromSeconds(1)), realTime, MarketSession.Regular, Now));
    }

    [Fact]
    public void ErrorWithPreviousValue_KeepsFreshnessBasedStatus()
    {
        var fresh = WithValue(TimeSpan.FromSeconds(5)) with { ErrorReason = "transient" };
        var old = WithValue(TimeSpan.FromMinutes(2)) with { ErrorReason = "transient" };

        Assert.Equal(QuoteDataStatus.Live, QuoteStatusEvaluator.Evaluate(fresh, true, MarketSession.Regular, Now));
        Assert.Equal(QuoteDataStatus.Stale, QuoteStatusEvaluator.Evaluate(old, true, MarketSession.Regular, Now));
    }
}
