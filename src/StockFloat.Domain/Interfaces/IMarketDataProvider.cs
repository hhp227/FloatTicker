using System.Threading.Channels;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;

namespace StockFloat.Domain.Interfaces;

/// <summary>
/// Market data vendor abstraction (constitution II). See specs/001-stockfloat-mvp/contracts/market-data-provider.md.
/// Implementations never throw from public members except <see cref="OperationCanceledException"/> (C1).
/// </summary>
public interface IMarketDataProvider : IAsyncDisposable
{
    ProviderCapabilities Capabilities { get; }

    /// <summary>Single-consumer event stream. Completed after <see cref="StopAsync"/> / dispose (C9).</summary>
    ChannelReader<MarketDataEvent> Events { get; }

    Task StartAsync(CancellationToken ct);

    Task StopAsync(CancellationToken ct);

    /// <summary>Replaces the subscription set (idempotent). Restored automatically after reconnects (C4).</summary>
    Task SetSubscriptionsAsync(IReadOnlyCollection<Instrument> instruments, CancellationToken ct);

    Task<QuoteResult> GetSnapshotAsync(Instrument instrument, CancellationToken ct);

    Task<SearchResult> SearchAsync(string query, CancellationToken ct);

    /// <summary>Provider-reported session, or null when unsupported/unknown.</summary>
    Task<MarketSession?> GetMarketSessionAsync(CancellationToken ct);
}
