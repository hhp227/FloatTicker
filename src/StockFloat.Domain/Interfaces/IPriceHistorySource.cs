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

    /// <summary>
    /// Like <see cref="GetHistoryAsync(Instrument, ChartRange, CancellationToken)"/>, but sources that page through
    /// history report what they have so far (oldest first, newest data first to arrive) through
    /// <paramref name="onPartial"/>, so a slow range can be drawn before it is complete. Called on any thread.
    /// </summary>
    Task<IReadOnlyList<PricePoint>?> GetHistoryAsync(
        Instrument instrument, ChartRange range, Action<IReadOnlyList<PricePoint>>? onPartial, CancellationToken ct) =>
        GetHistoryAsync(instrument, range, ct);
}
