using System.Text.RegularExpressions;
using StockFloat.Domain.Enums;

namespace StockFloat.Domain.Models;

/// <summary>An internally-identified market instrument (internal standard symbol, not provider-specific).</summary>
public sealed partial record Instrument(string Symbol, InstrumentKind Kind, string? Name = null)
{
    public const int MaxSymbolLength = 10;

    [GeneratedRegex("^[A-Z0-9.\\-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SymbolPattern();

    /// <summary>Normalizes (trim + upper-case) and validates a ticker symbol.</summary>
    public static bool TryNormalizeSymbol(string? raw, out string symbol)
    {
        symbol = (raw ?? string.Empty).Trim().ToUpperInvariant();
        return symbol.Length is > 0 and <= MaxSymbolLength && SymbolPattern().IsMatch(symbol);
    }

    /// <summary>Korean listings use 6-digit codes (e.g. 005930); everything else is quoted in US dollars.</summary>
    public static bool IsKoreanSymbol(string symbol) => symbol.Length == 6 && symbol.All(char.IsAsciiDigit);

    /// <summary>Quote currency implied by the symbol, used until (or when) the provider does not say.</summary>
    public static string CurrencyOf(string symbol) => IsKoreanSymbol(symbol) ? "KRW" : "USD";

    public static Instrument? TryCreate(string? rawSymbol, InstrumentKind kind, string? name = null) =>
        TryNormalizeSymbol(rawSymbol, out var symbol) ? new Instrument(symbol, kind, name) : null;

    public bool Equals(Instrument? other) =>
        other is not null && string.Equals(Symbol, other.Symbol, StringComparison.OrdinalIgnoreCase);

    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Symbol);
}
