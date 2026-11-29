using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Providers.Mock;

/// <summary>Built-in demo instruments with plausible base prices. Values are DEMO data, never real quotes.</summary>
internal static class MockCatalog
{
    public static readonly IReadOnlyList<(SearchHit Hit, decimal BasePrice)> Entries =
    [
        (new("IXIC", "NASDAQ Composite", InstrumentKind.Index), 23000m),
        (new("NDX", "NASDAQ 100", InstrumentKind.Index), 25000m),
        (new("SOX", "PHLX Semiconductor", InstrumentKind.Index), 7000m),
        (new("SPX", "S&P 500", InstrumentKind.Index), 6600m),
        (new("DJI", "Dow Jones Industrial Average", InstrumentKind.Index), 46000m),
        (new("SOXL", "Direxion Daily Semiconductor Bull 3X", InstrumentKind.Etf), 45.80m),
        (new("SOXS", "Direxion Daily Semiconductor Bear 3X", InstrumentKind.Etf), 5.30m),
        (new("NVDA", "NVIDIA Corp", InstrumentKind.Stock), 180.20m),
        (new("AMD", "Advanced Micro Devices", InstrumentKind.Stock), 220.50m),
        (new("AVGO", "Broadcom Inc", InstrumentKind.Stock), 340m),
        (new("MU", "Micron Technology", InstrumentKind.Stock), 200m),
        (new("INTC", "Intel Corp", InstrumentKind.Stock), 38m),
        (new("TSM", "Taiwan Semiconductor ADR", InstrumentKind.Stock), 290m),
        (new("QCOM", "Qualcomm Inc", InstrumentKind.Stock), 165m),
        (new("ARM", "Arm Holdings ADR", InstrumentKind.Stock), 150m),
        (new("ASML", "ASML Holding ADR", InstrumentKind.Stock), 980m),
        (new("AMAT", "Applied Materials", InstrumentKind.Stock), 210m),
        (new("LRCX", "Lam Research", InstrumentKind.Stock), 140m),
        (new("KLAC", "KLA Corp", InstrumentKind.Stock), 1050m),
        (new("TXN", "Texas Instruments", InstrumentKind.Stock), 175m),
        (new("MRVL", "Marvell Technology", InstrumentKind.Stock), 85m),
        (new("SMCI", "Super Micro Computer", InstrumentKind.Stock), 45m),
        (new("AAPL", "Apple Inc", InstrumentKind.Stock), 270m),
        (new("MSFT", "Microsoft Corp", InstrumentKind.Stock), 510m),
        (new("GOOGL", "Alphabet Inc Class A", InstrumentKind.Stock), 280m),
        (new("AMZN", "Amazon.com Inc", InstrumentKind.Stock), 230m),
        (new("META", "Meta Platforms", InstrumentKind.Stock), 640m),
        (new("TSLA", "Tesla Inc", InstrumentKind.Stock), 430m),
        (new("NFLX", "Netflix Inc", InstrumentKind.Stock), 110m),
        (new("PLTR", "Palantir Technologies", InstrumentKind.Stock), 180m),
        (new("ORCL", "Oracle Corp", InstrumentKind.Stock), 220m),
        (new("IBM", "IBM", InstrumentKind.Stock), 300m),
        (new("JPM", "JPMorgan Chase", InstrumentKind.Stock), 310m),
        (new("V", "Visa Inc", InstrumentKind.Stock), 340m),
        (new("KO", "Coca-Cola Co", InstrumentKind.Stock), 70m),
        (new("QQQ", "Invesco QQQ Trust", InstrumentKind.Etf), 610m),
        (new("SPY", "SPDR S&P 500 ETF", InstrumentKind.Etf), 660m),
        (new("SOXX", "iShares Semiconductor ETF", InstrumentKind.Etf), 290m),
        (new("SMH", "VanEck Semiconductor ETF", InstrumentKind.Etf), 330m),
        (new("TQQQ", "ProShares UltraPro QQQ", InstrumentKind.Etf), 105m),
        (new("SQQQ", "ProShares UltraPro Short QQQ", InstrumentKind.Etf), 14m),
        (new("TECL", "Direxion Daily Technology Bull 3X", InstrumentKind.Etf), 110m),
        (new("NVDL", "GraniteShares 2x Long NVDA", InstrumentKind.Etf), 95m),
        (new("DIA", "SPDR Dow Jones Industrial ETF", InstrumentKind.Etf), 460m),
        (new("IWM", "iShares Russell 2000 ETF", InstrumentKind.Etf), 245m),
    ];

    public static (SearchHit Hit, decimal BasePrice)? Find(string symbol)
    {
        foreach (var entry in Entries)
        {
            if (string.Equals(entry.Hit.Symbol, symbol, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        return null;
    }
}
