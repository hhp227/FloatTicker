namespace StockFloat.Data.Networking;

/// <summary>
/// Client-side request budget (default 30/min, below Finnhub's free limit) plus a hard pause after HTTP 429
/// (research R2, FR-021).
/// </summary>
public sealed class TokenBucketRateLimiter
{
    private readonly TimeProvider _time;
    private readonly double _capacity;
    private readonly double _tokensPerSecond;
    private readonly Lock _gate = new();
    private double _tokens;
    private DateTimeOffset _lastRefill;

    public TokenBucketRateLimiter(TimeProvider time, int requestsPerMinute = 30)
    {
        _time = time;
        _capacity = requestsPerMinute;
        _tokensPerSecond = requestsPerMinute / 60.0;
        _tokens = requestsPerMinute;
        _lastRefill = time.GetUtcNow();
    }

    public DateTimeOffset? PausedUntil { get; private set; }

    public bool IsPaused => PausedUntil is { } until && _time.GetUtcNow() < until;

    public void PauseUntil(DateTimeOffset until)
    {
        lock (_gate)
        {
            PausedUntil = until;
        }
    }

    /// <summary>Takes a token if one is available and no 429 pause is active.</summary>
    public bool TryAcquire()
    {
        lock (_gate)
        {
            if (IsPaused)
            {
                return false;
            }

            Refill();
            if (_tokens < 1)
            {
                return false;
            }

            _tokens -= 1;
            return true;
        }
    }

    /// <summary>Time until the next token (zero when available now). Infinite while paused is reported as the pause remainder.</summary>
    public TimeSpan TimeUntilAvailable()
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            if (PausedUntil is { } until && now < until)
            {
                return until - now;
            }

            Refill();
            return _tokens >= 1 ? TimeSpan.Zero : TimeSpan.FromSeconds((1 - _tokens) / _tokensPerSecond);
        }
    }

    /// <summary>Waits for a token unless paused (returns false while a 429 pause is active).</summary>
    public async Task<bool> WaitAsync(CancellationToken ct)
    {
        while (true)
        {
            if (IsPaused)
            {
                return false;
            }

            if (TryAcquire())
            {
                return true;
            }

            await Task.Delay(TimeUntilAvailable(), _time, ct).ConfigureAwait(false);
        }
    }

    private void Refill()
    {
        var now = _time.GetUtcNow();
        var elapsed = (now - _lastRefill).TotalSeconds;
        if (elapsed > 0)
        {
            _tokens = Math.Min(_capacity, _tokens + (elapsed * _tokensPerSecond));
            _lastRefill = now;
        }
    }
}
