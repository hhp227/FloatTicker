using StockFloat.Domain.Enums;
using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Providers.Finnhub;

/// <summary>
/// Stocks/ETFs map 1:1. Indices are NOT mapped: Finnhub's free plan is assumed not to provide IXIC/NDX/SOX/SPX/DJI
/// (research R1) — they are shown as "N/A", never substituted by ETFs. Update <see cref="IndexSymbols"/> once
/// verified with a real key (tasks T072).
/// </summary>
public sealed class FinnhubSymbolMapper : ISymbolMapper
{
    public static IReadOnlyDictionary<string, string> IndexSymbols { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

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
