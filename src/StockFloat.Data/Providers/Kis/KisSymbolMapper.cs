using StockFloat.Domain.Enums;
using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Providers.Kis;

/// <summary>
/// Internal index symbols → KIS overseas index codes (KIS master file <c>frgn_code.mst</c>, checked 2026-12-01).
/// DJI is intentionally absent: the Dow Jones Industrial Average is not in the KIS overseas index master.
/// Stocks/ETFs map 1:1; the exchange (NAS/NYS/AMS) is resolved separately at runtime.
/// </summary>
public sealed class KisSymbolMapper : ISymbolMapper
{
    public static IReadOnlyDictionary<string, string> IndexSymbols { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["IXIC"] = "COMP",
        ["NDX"] = "NDX",
        ["SOX"] = "SOX",
        ["SPX"] = "SPX",
    };

    public string? ToProviderSymbol(Instrument instrument) =>
        instrument.Kind == InstrumentKind.Index
            ? IndexSymbols.GetValueOrDefault(instrument.Symbol)
            : instrument.Symbol.ToUpperInvariant();

    public string? ToInternalSymbol(string providerSymbol)
    {
        foreach (var (internalSymbol, external) in IndexSymbols)
        {
            if (string.Equals(external, providerSymbol, StringComparison.OrdinalIgnoreCase))
            {
                return internalSymbol;
            }
        }

        return Instrument.TryNormalizeSymbol(providerSymbol, out var s) ? s : null;
    }
}
