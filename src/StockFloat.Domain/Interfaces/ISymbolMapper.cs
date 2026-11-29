using StockFloat.Domain.Models;

namespace StockFloat.Domain.Interfaces;

/// <summary>Maps internal standard symbols to provider symbols. Null = not supported by the provider.</summary>
public interface ISymbolMapper
{
    string? ToProviderSymbol(Instrument instrument);

    /// <summary>Maps a provider symbol back to the internal symbol, or null if unknown.</summary>
    string? ToInternalSymbol(string providerSymbol);
}
