using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Providers.Mock;

/// <summary>Identity mapping: the mock provider understands internal symbols directly.</summary>
public sealed class MockSymbolMapper : ISymbolMapper
{
    public string? ToProviderSymbol(Instrument instrument) => instrument.Symbol;

    public string? ToInternalSymbol(string providerSymbol) => providerSymbol.ToUpperInvariant();
}
