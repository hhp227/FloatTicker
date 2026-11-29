using Microsoft.Extensions.Time.Testing;
using StockFloat.Data.Networking;

namespace StockFloat.Data.Tests;

public class TokenBucketRateLimiterTests
{
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UnixEpoch);

    [Fact]
    public void AllowsBurstUpToCapacity_ThenRefusesUntilRefill()
    {
        var limiter = new TokenBucketRateLimiter(_time, requestsPerMinute: 30);

        Assert.Equal(30, Enumerable.Range(0, 40).Count(_ => limiter.TryAcquire()));
        Assert.False(limiter.TryAcquire());

        _time.Advance(TimeSpan.FromSeconds(2)); // 0.5 token/s
        Assert.True(limiter.TryAcquire());
        Assert.False(limiter.TryAcquire());
    }

    [Fact]
    public void PauseUntil_BlocksUntilTimePasses()
    {
        var limiter = new TokenBucketRateLimiter(_time);
        limiter.PauseUntil(_time.GetUtcNow().AddSeconds(60));

        Assert.True(limiter.IsPaused);
        Assert.False(limiter.TryAcquire());
        Assert.Equal(TimeSpan.FromSeconds(60), limiter.TimeUntilAvailable());

        _time.Advance(TimeSpan.FromSeconds(60));
        Assert.False(limiter.IsPaused);
        Assert.True(limiter.TryAcquire());
    }

    [Fact]
    public async Task WaitAsync_ReturnsFalseWhilePaused()
    {
        var limiter = new TokenBucketRateLimiter(_time);
        limiter.PauseUntil(_time.GetUtcNow().AddMinutes(1));

        Assert.False(await limiter.WaitAsync(CancellationToken.None));
    }
}
