namespace StockFloat.Domain.Enums;

/// <summary>Freshness / reliability of a single quote (data-model.md, FR-014).</summary>
public enum QuoteDataStatus
{
    /// <summary>No value yet or symbol not supported by the provider.</summary>
    Unavailable = 0,
    Live,
    Delayed,
    Stale,
    Error,
}
