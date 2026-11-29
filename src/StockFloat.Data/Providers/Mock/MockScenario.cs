namespace StockFloat.Data.Providers.Mock;

public enum MockScenarioKind
{
    None = 0,
    /// <summary>Drop the connection every 30 s and reconnect with backoff.</summary>
    Disconnect,
    /// <summary>Stop producing prices after a few ticks while staying connected (→ Stale).</summary>
    Stall,
    /// <summary>Report a rate limit 5 s after start, recover 20 s later.</summary>
    RateLimit,
    /// <summary>Report an invalid API key and stop.</summary>
    Auth,
    /// <summary>Report one symbol as unsupported.</summary>
    Unsupported,
}

/// <summary>Failure scenarios for manual validation (quickstart §4) via <c>--mock-scenario=</c>.</summary>
public sealed record MockScenario(MockScenarioKind Kind, string? Symbol = null)
{
    public static MockScenario None { get; } = new(MockScenarioKind.None);

    /// <summary>Parses <c>disconnect|stall|ratelimit|auth|unsupported:SYM</c>. Unknown → <see cref="None"/>.</summary>
    public static MockScenario Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return None;
        }

        var parts = value.Split(':', 2, StringSplitOptions.TrimEntries);
        return parts[0].ToUpperInvariant() switch
        {
            "DISCONNECT" => new(MockScenarioKind.Disconnect),
            "STALL" => new(MockScenarioKind.Stall),
            "RATELIMIT" => new(MockScenarioKind.RateLimit),
            "AUTH" => new(MockScenarioKind.Auth),
            "UNSUPPORTED" when parts.Length == 2 && parts[1].Length > 0 =>
                new(MockScenarioKind.Unsupported, parts[1].ToUpperInvariant()),
            _ => None,
        };
    }
}
