using StockFloat.Domain.Models;

namespace StockFloat.Domain.Interfaces;

/// <summary>
/// Optional provider capability: intraday price history for the current trading day. Providers that cannot supply
/// real history must not implement it — charts then show only prices observed since the app started (constitution I).
/// </summary>
public interface IIntradayHistorySource
{
    Task<IReadOnlyList<PricePoint>> GetIntradayAsync(Instrument instrument, CancellationToken ct);
}
