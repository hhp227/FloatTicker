using StockFloat.Domain.Enums;

namespace StockFloat.Domain.Models;

/// <summary>
/// Immutable quote for a stock, ETF or index (PRD §8.1/8.2). Prices are nullable: an unknown value is
/// never represented as 0 (FR-017, constitution I).
/// </summary>
public sealed record Quote
{
    public required string Symbol { get; init; }
    public InstrumentKind Kind { get; init; }
    public string? Name { get; init; }
    public decimal? Price { get; init; }
    public decimal? Change { get; init; }
    public decimal? ChangePercent { get; init; }
    public decimal? PreviousClose { get; init; }
    public long? Volume { get; init; }
    public string Currency { get; init; } = "USD";

    /// <summary>When the app received the value.</summary>
    public DateTimeOffset? UpdatedAt { get; init; }

    /// <summary>Exchange/provider timestamp of the value, if known.</summary>
    public DateTimeOffset? MarketTime { get; init; }

    public QuoteDataStatus DataStatus { get; init; } = QuoteDataStatus.Unavailable;
    public string? ErrorReason { get; init; }

    /// <summary>Per-quote real-time flag; null means "as the provider's capabilities say".</summary>
    public bool? IsRealTime { get; init; }

    /// <summary>Supplementary data source (e.g. "Yahoo Finance"); null for the main provider.</summary>
    public string? Source { get; init; }

    /// <summary>True when the provider reported that this symbol is not supported.</summary>
    public bool IsUnsupported { get; init; }

    public bool HasValue => Price is not null;

    public PriceDirection Direction => Change switch
    {
        null => PriceDirection.Flat,
        > 0m => PriceDirection.Up,
        < 0m => PriceDirection.Down,
        _ => PriceDirection.Flat,
    };

    public static Quote Empty(Instrument instrument) => new()
    {
        Symbol = instrument.Symbol,
        Kind = instrument.Kind,
        Name = instrument.Name,
        Currency = Instrument.CurrencyOf(instrument.Symbol),
    };
}
