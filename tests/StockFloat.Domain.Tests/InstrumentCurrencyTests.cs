using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;

namespace StockFloat.Domain.Tests;

public class InstrumentCurrencyTests
{
    [Theory]
    [InlineData("005930", "KRW")]
    [InlineData("069500", "KRW")]
    [InlineData("NVDA", "USD")]
    [InlineData("BRK.B", "USD")]
    [InlineData("12345", "USD")]
    public void CurrencyOf_KoreanSixDigitCodesAreWon(string symbol, string expected) =>
        Assert.Equal(expected, Instrument.CurrencyOf(symbol));

    [Fact]
    public void EmptyQuote_StartsInTheSymbolsCurrency() =>
        Assert.Equal("KRW", Quote.Empty(new Instrument("005930", InstrumentKind.Stock)).Currency);
}
