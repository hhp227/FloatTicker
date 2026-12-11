namespace StockFloat.Domain.Models;

/// <summary>One price (a bar's close or an observed tick). <paramref name="Volume"/> is the bar's traded volume when the
/// source reports it; null otherwise (never zero-filled). <paramref name="Open"/>, <paramref name="High"/> and
/// <paramref name="Low"/> are the bar's other prices when the source reports them (for candlesticks); null for ticks.</summary>
public sealed record PricePoint(
    DateTimeOffset Time, decimal Price, long? Volume = null, decimal? Open = null, decimal? High = null, decimal? Low = null);
