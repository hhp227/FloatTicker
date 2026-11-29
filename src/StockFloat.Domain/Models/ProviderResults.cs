using StockFloat.Domain.Enums;

namespace StockFloat.Domain.Models;

public enum QuoteResultKind
{
    Success = 0,
    Unsupported,
    Error,
}

/// <summary>Result of a snapshot request. Providers return this instead of throwing (contract C1).</summary>
public sealed record QuoteResult(QuoteResultKind Kind, QuoteUpdated? Value = null, string? Reason = null)
{
    public static QuoteResult Ok(QuoteUpdated value) => new(QuoteResultKind.Success, value);
    public static QuoteResult NotSupported(string reason) => new(QuoteResultKind.Unsupported, null, reason);
    public static QuoteResult Failed(string reason) => new(QuoteResultKind.Error, null, reason);
}

public sealed record SearchHit(string Symbol, string Description, InstrumentKind Kind);

public sealed record SearchResult(IReadOnlyList<SearchHit> Hits, string? Error = null)
{
    public static SearchResult Empty { get; } = new([]);
    public static SearchResult Failed(string error) => new([], error);
}
