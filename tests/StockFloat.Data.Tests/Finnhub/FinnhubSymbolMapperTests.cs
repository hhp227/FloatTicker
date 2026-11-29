using StockFloat.Data.Providers.Finnhub;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Tests.Finnhub;

public class FinnhubSymbolMapperTests
{
    private readonly FinnhubSymbolMapper _mapper = new();

    [Theory]
    [InlineData("NVDA", InstrumentKind.Stock, "NVDA")]
    [InlineData("soxl", InstrumentKind.Etf, "SOXL")]
    public void StocksAndEtfs_MapToSameTicker(string symbol, InstrumentKind kind, string expected) =>
        Assert.Equal(expected, _mapper.ToProviderSymbol(new Instrument(symbol, kind)));

    [Theory]
    [InlineData("IXIC")]
    [InlineData("NDX")]
    [InlineData("SOX")]
    [InlineData("SPX")]
    [InlineData("DJI")]
    public void Indices_AreUnmapped_NeverSubstitutedByEtfs(string index) =>
        Assert.Null(_mapper.ToProviderSymbol(new Instrument(index, InstrumentKind.Index)));

    [Fact]
    public void ToInternal_NormalizesTicker() => Assert.Equal("NVDA", _mapper.ToInternalSymbol("nvda"));
}
