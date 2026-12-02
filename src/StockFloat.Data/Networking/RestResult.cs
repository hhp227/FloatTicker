namespace StockFloat.Data.Networking;

/// <summary>Why a vendor REST call failed. Shared by all providers.</summary>
public enum RestFailure
{
    None = 0,
    RateLimited,
    AuthFailed,
    Error,
}

public sealed record RestResult<T>(T? Value, RestFailure Failure = RestFailure.None, string? Reason = null, DateTimeOffset? RetryAt = null)
    where T : class
{
    public bool Succeeded => Failure == RestFailure.None && Value is not null;
}
