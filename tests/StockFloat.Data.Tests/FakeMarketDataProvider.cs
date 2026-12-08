using System.Threading.Channels;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Tests;

/// <summary>Scriptable provider for MarketDataService tests.</summary>
internal sealed class FakeMarketDataProvider : IMarketDataProvider, IPriceHistorySource
{
    private readonly Channel<MarketDataEvent> _channel = Channel.CreateUnbounded<MarketDataEvent>();

    public FakeMarketDataProvider(string id = "fake", bool realTime = true, bool streaming = true, bool marketStatus = false)
    {
        Capabilities = new ProviderCapabilities(id, "Fake", IsMock: false, IsRealTime: realTime, SupportsStreaming: streaming,
            SupportsVolume: true, SupportsMarketStatus: marketStatus, SupportedIndexSymbols: new HashSet<string>(["IXIC"]));
    }

    public ProviderCapabilities Capabilities { get; }
    public ChannelReader<MarketDataEvent> Events => _channel.Reader;
    public List<IReadOnlyCollection<Instrument>> SubscriptionCalls { get; } = [];
    public Dictionary<string, QuoteResult> Snapshots { get; } = new(StringComparer.OrdinalIgnoreCase);
    public MarketSession? ReportedSession { get; set; }
    public bool Started { get; private set; }

    /// <summary>History requests made so far.</summary>
    public int HistoryCalls { get; private set; }

    /// <summary>Reported as a partial page before the history request waits on <see cref="HistoryGate"/>.</summary>
    public IReadOnlyList<PricePoint>? HistoryPartial { get; set; }

    /// <summary>Completes the pending history request with its result.</summary>
    public TaskCompletionSource<IReadOnlyList<PricePoint>?> HistoryGate { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Signalled once the history request has reported its partial page.</summary>
    public TaskCompletionSource HistoryPartialSent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<IReadOnlyList<PricePoint>?> GetHistoryAsync(Instrument instrument, ChartRange range, CancellationToken ct) =>
        GetHistoryAsync(instrument, range, null, ct);

    public async Task<IReadOnlyList<PricePoint>?> GetHistoryAsync(
        Instrument instrument, ChartRange range, Action<IReadOnlyList<PricePoint>>? onPartial, CancellationToken ct)
    {
        HistoryCalls++;
        if (HistoryPartial is { } partial)
        {
            onPartial?.Invoke(partial);
        }

        HistoryPartialSent.TrySetResult();
        return await HistoryGate.Task.WaitAsync(ct).ConfigureAwait(false);
    }
    public bool Disposed { get; private set; }

    public void Push(MarketDataEvent e) => _channel.Writer.TryWrite(e);

    public Task StartAsync(CancellationToken ct)
    {
        Started = true;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        _channel.Writer.TryComplete();
        return Task.CompletedTask;
    }

    public Task SetSubscriptionsAsync(IReadOnlyCollection<Instrument> instruments, CancellationToken ct)
    {
        SubscriptionCalls.Add([.. instruments]);
        return Task.CompletedTask;
    }

    public Task<QuoteResult> GetSnapshotAsync(Instrument instrument, CancellationToken ct) =>
        Task.FromResult(Snapshots.TryGetValue(instrument.Symbol, out var r) ? r : QuoteResult.Failed("no snapshot"));

    public Task<SearchResult> SearchAsync(string query, CancellationToken ct) =>
        Task.FromResult(new SearchResult([new SearchHit("NVDA", "NVIDIA", InstrumentKind.Stock)]));

    public Task<MarketSession?> GetMarketSessionAsync(CancellationToken ct) => Task.FromResult(ReportedSession);

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        _channel.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }
}

internal sealed class NullSecretStore : ISecretStore
{
    public string? GetApiKey(string providerId) => null;
    public void SetApiKey(string providerId, string apiKey) { }
    public void DeleteApiKey(string providerId) { }
}
