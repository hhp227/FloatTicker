namespace StockFloat.Domain.Models;

/// <summary>One price (a bar's close or an observed tick). <paramref name="Volume"/> is the bar's traded volume when the
/// source reports it; null otherwise (never zero-filled).</summary>
public sealed record PricePoint(DateTimeOffset Time, decimal Price, long? Volume = null);
