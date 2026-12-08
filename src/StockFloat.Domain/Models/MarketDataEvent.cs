using StockFloat.Domain.Enums;

namespace StockFloat.Domain.Models;

/// <summary>Provider → MarketDataService events (contracts/market-data-provider.md).</summary>
public abstract record MarketDataEvent;

/// <summary>A new price. <paramref name="Price"/> is always &gt; 0 (contract C2).</summary>
/// <param name="IsRealTime">Overrides the provider's real-time capability for this quote (e.g. supplementary sources).</param>
/// <param name="Source">Data source name shown to the user when it differs from the main provider.</param>
/// <param name="Currency">ISO currency (USD, KRW) when the provider reports it.</param>
public sealed record QuoteUpdated(
    string Symbol,
    decimal Price,
    decimal? PreviousClose,
    long? Volume,
    DateTimeOffset? MarketTime,
    DateTimeOffset ReceivedAt,
    string? Name = null,
    bool? IsRealTime = null,
    string? Source = null,
    string? Currency = null) : MarketDataEvent;

public sealed record SymbolUnsupported(string Symbol, string Reason) : MarketDataEvent;

public sealed record SymbolError(string Symbol, string Reason) : MarketDataEvent;

public sealed record ConnectionChanged(
    ConnectionState State,
    string? Reason = null,
    DateTimeOffset? RetryAt = null) : MarketDataEvent;

public sealed record MarketSessionReported(MarketSession Session, DateTimeOffset AsOf) : MarketDataEvent;
