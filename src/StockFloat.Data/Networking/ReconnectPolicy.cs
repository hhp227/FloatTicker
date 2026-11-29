namespace StockFloat.Data.Networking;

/// <summary>
/// Exponential backoff 1→2→4→8→16→30 s with ±20 % jitter (research R6). The jittered delay is clamped to
/// <see cref="MaxDelay"/> so a recovered network is retried within 30 s (SC-006).
/// </summary>
public sealed class ReconnectPolicy
{
    public static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(30);

    private static readonly double[] StepsSeconds = [1, 2, 4, 8, 16, 30];
    private readonly Random _random;
    private readonly double _timeScale;

    /// <param name="timeScale">Multiplier for all delays; tests use a small value to run fast.</param>
    public ReconnectPolicy(Random? random = null, double timeScale = 1.0)
    {
        _random = random ?? Random.Shared;
        _timeScale = timeScale;
    }

    public int Attempt { get; private set; }

    public TimeSpan NextDelay()
    {
        var baseSeconds = StepsSeconds[Math.Min(Attempt, StepsSeconds.Length - 1)];
        Attempt++;
#pragma warning disable CA5394 // jitter does not need a cryptographic RNG
        var jitter = 1.0 + ((_random.NextDouble() * 0.4) - 0.2);
#pragma warning restore CA5394
        var delay = TimeSpan.FromSeconds(baseSeconds * jitter);
        return (delay > MaxDelay ? MaxDelay : delay) * _timeScale;
    }

    public void Reset() => Attempt = 0;
}
