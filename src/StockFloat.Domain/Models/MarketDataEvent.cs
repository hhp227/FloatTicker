using StockFloat.Domain.Enums;

namespace StockFloat.Domain.Models;

/// <summary>Provider → MarketDataService events (contracts/market-data-provider.md).</summary>
public abstract record MarketDataEvent;

/// <summary>A new price. <paramref name="Price"/> is always &gt; 0 (contract C2).</summary>
public sealed record QuoteUpdated(
    string Symbol,
    decimal Price,
    decimal? PreviousClose,
    long? Volume,
    DateTimeOffset? MarketTime,
    DateTimeOffset ReceivedAt,
    string? Name = null) : MarketDataEvent;

public sealed record SymbolUnsupported(string Symbol, string Reason) : MarketDataEvent;

public sealed record SymbolError(string Symbol, string Reason) : MarketDataEvent;

public sealed record ConnectionChanged(
    ConnectionState State,
    string? Reason = null,
    DateTimeOffset? RetryAt = null) : MarketDataEvent;

public sealed record MarketSessionReported(MarketSession Session, DateTimeOffset AsOf) : MarketDataEvent;
