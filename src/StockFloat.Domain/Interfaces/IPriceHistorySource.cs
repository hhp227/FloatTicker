using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;

namespace StockFloat.Domain.Interfaces;

/// <summary>
/// Optional provider capability: price history for multi-day chart ranges (<see cref="ChartRange.Week"/> and longer).
/// Like <see cref="IIntradayHistorySource"/>, only providers with real history implement it (constitution I).
/// </summary>
public interface IPriceHistorySource
{
    /// <returns>
    /// Points oldest first; an empty list when the request failed or returned nothing; <c>null</c> when the provider
    /// does not offer this range for the instrument (e.g. indices).
    /// </returns>
    Task<IReadOnlyList<PricePoint>?> GetHistoryAsync(Instrument instrument, ChartRange range, CancellationToken ct);
}
