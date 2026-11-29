using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;

namespace StockFloat.Domain.Services;

/// <summary>Default indices and watchlist (spec FR-007, FR-009; PRD §2.1).</summary>
public static class DefaultInstruments
{
    /// <summary>Internal standard index symbols in display order. DJI is shown in Expanded mode only.</summary>
    public static IReadOnlyList<Instrument> Indices { get; } =
    [
        new("IXIC", InstrumentKind.Index, "NASDAQ"),
        new("NDX", InstrumentKind.Index, "NASDAQ 100"),
        new("SOX", InstrumentKind.Index, "SOX"),
        new("SPX", InstrumentKind.Index, "S&P 500"),
        new("DJI", InstrumentKind.Index, "DOW"),
    ];

    public static IReadOnlySet<string> ExpandedOnlyIndices { get; } =
        new HashSet<string>(["DJI"], StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> DefaultWatchlistSymbols { get; } = ["SOXL", "SOXS", "NVDA", "AMD"];

    public static IReadOnlyList<IndexPreference> DefaultIndexPreferences { get; } =
    [
        new("IXIC", ShowInMini: true),
        new("NDX", ShowInMini: false),
        new("SOX", ShowInMini: true),
        new("SPX", ShowInMini: false),
        new("DJI", ShowInMini: false),
    ];

    /// <summary>Symbols shown as chart cards by default (expanded mode).</summary>
    public static IReadOnlySet<string> DefaultChartSymbols { get; } = new HashSet<string>(["SOXL", "NVDA"], StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<WatchlistItem> CreateDefaultWatchlist() =>
        DefaultWatchlistSymbols
            .Select((symbol, i) => new WatchlistItem(Guid.NewGuid(), symbol, i, IsVisible: true, ShowInMini: true,
                ShowChart: DefaultChartSymbols.Contains(symbol)))
            .ToList();

    public static Instrument? FindIndex(string symbol) =>
        Indices.FirstOrDefault(i => string.Equals(i.Symbol, symbol, StringComparison.OrdinalIgnoreCase));

    public static bool IsIndex(string symbol) => FindIndex(symbol) is not null;
}
