using StockFloat.Data.Networking;

namespace StockFloat.Data.Tests;

public class ReconnectPolicyTests
{
    private sealed class FixedRandom(double value) : Random
    {
        public override double NextDouble() => value;
    }

    [Fact]
    public void WithoutJitter_FollowsExponentialSteps_CappedAt30()
    {
        var policy = new ReconnectPolicy(new FixedRandom(0.5)); // 0.5 → jitter factor 1.0

        var delays = Enumerable.Range(0, 8).Select(_ => policy.NextDelay().TotalSeconds).ToArray();

        Assert.Equal([1, 2, 4, 8, 16, 30, 30, 30], delays);
    }

    [Theory]
    [InlineData(0.0, 0.8)]
    [InlineData(0.999999, 1.2)]
    public void Jitter_IsWithinTwentyPercent(double random, double factor)
    {
        var policy = new ReconnectPolicy(new FixedRandom(random));

        Assert.Equal(1 * factor, policy.NextDelay().TotalSeconds, precision: 3);
        Assert.Equal(2 * factor, policy.NextDelay().TotalSeconds, precision: 3);
    }

    [Fact]
    public void JitteredDelay_NeverExceedsMaxDelay()
    {
        var policy = new ReconnectPolicy(new FixedRandom(0.999999));
        for (var i = 0; i < 10; i++)
        {
            Assert.True(policy.NextDelay() <= ReconnectPolicy.MaxDelay);
        }
    }

    [Fact]
    public void Reset_StartsOverAtOneSecond()
    {
        var policy = new ReconnectPolicy(new FixedRandom(0.5));
        policy.NextDelay();
        policy.NextDelay();

        policy.Reset();

        Assert.Equal(0, policy.Attempt);
        Assert.Equal(1, policy.NextDelay().TotalSeconds);
    }
}
