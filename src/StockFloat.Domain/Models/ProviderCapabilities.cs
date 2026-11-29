namespace StockFloat.Domain.Models;

/// <summary>What a market data provider can do. Drives status labelling (Live vs Delayed, DEMO badge).</summary>
public sealed record ProviderCapabilities(
    string ProviderId,
    string DisplayName,
    bool IsMock,
    bool IsRealTime,
    bool SupportsStreaming,
    bool SupportsVolume,
    bool SupportsMarketStatus,
    IReadOnlySet<string> SupportedIndexSymbols);
