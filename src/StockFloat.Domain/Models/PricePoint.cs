namespace StockFloat.Domain.Models;

/// <summary>One observed price, used for mini charts (US8).</summary>
public sealed record PricePoint(DateTimeOffset Time, decimal Price);
