using Microsoft.Extensions.Time.Testing;
using StockFloat.Data.Providers;
using StockFloat.Data.Services;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;
using StockFloat.Domain.Services;

namespace StockFloat.Data.Tests;

public sealed class MarketDataServiceTests : IAsyncDisposable
{
    // Monday 2026-11-30 10:00 ET → regular session
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 30, 15, 0, 0, TimeSpan.Zero));
    private readonly List<FakeMarketDataProvider> _created = [];
    private readonly List<IReadOnlyList<Quote>> _batches = [];
    private readonly MarketDataService _service;
    private bool _realTime = true;
    private bool _marketStatus;

    private static readonly Instrument Nvda = new("NVDA", InstrumentKind.Stock);
    private static readonly Instrument Amd = new("AMD", InstrumentKind.Stock);
    private static readonly Instrument Sox = new("SOX", InstrumentKind.Index, "SOX");

    public MarketDataServiceTests()
    {
        var registry = new ProviderRegistry(new NullSecretStore())
            .Register(new ProviderRegistration(ProviderRegistry.MockId, "Fake", false, _ => Create()))
            .Register(new ProviderRegistration("other", "Other", false, _ => Create("other")));
        _service = new MarketDataService(registry, _time, new MarketSessionCalculator(_time),
            new MarketDataServiceOptions { RunBackgroundLoops = false });
        _service.QuotesChanged += (_, batch) => _batches.Add(batch);
    }

    private FakeMarketDataProvider Provider => _created[^1];

    private FakeMarketDataProvider Create(string id = "fake")
    {
        var p = new FakeMarketDataProvider(id, _realTime, marketStatus: _marketStatus);
        _created.Add(p);
        return p;
    }

    public async ValueTask DisposeAsync() => await _service.DisposeAsync();

    private async Task StartWith(params Instrument[] instruments)
    {
        await _service.StartAsync(null, CancellationToken.None);
        await _service.SetInstrumentsAsync(instruments, CancellationToken.None);
        _service.Flush();
        _batches.Clear();
    }

    private QuoteUpdated Price(string symbol, decimal price, decimal? prev = 100m) =>
        new(symbol, price, prev, null, _time.GetUtcNow(), _time.GetUtcNow());

    private Quote Get(string symbol) => _service.GetQuotes().Single(q => q.Symbol == symbol);

    private IReadOnlyList<PricePoint> Bars(int count) =>
        Enumerable.Range(0, count).Select(i => new PricePoint(_time.GetUtcNow().AddMinutes(i - count), 100m + i)).ToList();

    [Fact]
    public async Task RangeHistory_ConcurrentRequestsShareOneFetch_AndLateJoinerGetsThePartial()
    {
        await StartWith(Nvda);
        Provider.HistoryPartial = Bars(2);
        var full = Bars(5);

        // Prefetch (no partial listener) starts the fetch; the user's click joins it part-way through.
        var prefetch = _service.GetRangeHistoryAsync(Nvda, ChartRange.Week, CancellationToken.None);
        await Provider.HistoryPartialSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var partials = new List<IReadOnlyList<PricePoint>>();
        var click = _service.GetRangeHistoryAsync(Nvda, ChartRange.Week, CancellationToken.None, partials.Add);

        Assert.Single(partials);
        Assert.Equal(2, partials[0].Count);

        Provider.HistoryGate.SetResult(full);
        Assert.Same(full, await click);
        Assert.Same(full, await prefetch);
        Assert.Equal(1, Provider.HistoryCalls);

        // Then served from the cache.
        Assert.Same(full, await _service.GetRangeHistoryAsync(Nvda, ChartRange.Week, CancellationToken.None));
        Assert.Equal(1, Provider.HistoryCalls);
    }

    [Fact]
    public async Task RangeHistory_CallerCancelDoesNotCancelTheSharedFetch()
    {
        await StartWith(Nvda);
        using var cts = new CancellationTokenSource();
        var first = _service.GetRangeHistoryAsync(Nvda, ChartRange.Week, cts.Token);
        await Provider.HistoryPartialSent.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await cts.CancelAsync(); // e.g. the chart was closed
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        var full = Bars(3);
        var again = _service.GetRangeHistoryAsync(Nvda, ChartRange.Week, CancellationToken.None);
        Provider.HistoryGate.SetResult(full);
        Assert.Same(full, await again);
        Assert.Equal(1, Provider.HistoryCalls);
    }

    [Fact]
    public async Task SetInstruments_ForwardsSubscriptions()
    {
        await StartWith(Nvda, Amd);

        Assert.Equal(["NVDA", "AMD"], Provider.SubscriptionCalls[^1].Select(i => i.Symbol));
        Assert.True(Provider.Started);
    }

    [Fact]
    public async Task ManyUpdatesWithinOneBatch_PublishSingleLatestValue()
    {
        await StartWith(Nvda);

        for (var i = 1; i <= 20; i++)
        {
            Provider.Push(Price("NVDA", 100m + i));
        }

        _service.ProcessPendingEvents();
        _service.Flush();

        var batch = Assert.Single(_batches);
        var quote = Assert.Single(batch);
        Assert.Equal(120m, quote.Price);
    }

    [Fact]
    public async Task IdenticalValue_DoesNotPublish()
    {
        await StartWith(Nvda);
        Provider.Push(Price("NVDA", 110m));
        _service.ProcessPendingEvents();
        _service.Flush();
        _batches.Clear();

        Provider.Push(Price("NVDA", 110m));
        _service.ProcessPendingEvents();
        _service.Flush();

        Assert.Empty(_batches);
    }

    [Fact]
    public async Task Quote_ComputesChangeAndPercent()
    {
        await StartWith(Nvda);

        _service.Apply(Price("NVDA", 105m, prev: 100m));

        var q = Get("NVDA");
        Assert.Equal(5m, q.Change);
        Assert.Equal(5.00m, q.ChangePercent);
        Assert.Equal(PriceDirection.Up, q.Direction);
        Assert.Equal(QuoteDataStatus.Live, q.DataStatus);
    }

    [Fact]
    public async Task PreviousCloseIsRemembered_WhenStreamOmitsIt()
    {
        await StartWith(Nvda);
        _service.Apply(Price("NVDA", 105m, prev: 100m));

        _service.Apply(Price("NVDA", 98m, prev: null));

        Assert.Equal(-2m, Get("NVDA").Change);
    }

    [Fact]
    public async Task InvalidPrice_IsIgnored()
    {
        await StartWith(Nvda);

        _service.Apply(Price("NVDA", 0m));

        Assert.Null(Get("NVDA").Price);
    }

    [Fact]
    public async Task SymbolUnsupported_IsUnavailableWithReason()
    {
        await StartWith(Sox);

        _service.Apply(new SymbolUnsupported("SOX", "Not supported by Fake"));

        var q = Get("SOX");
        Assert.Equal(QuoteDataStatus.Unavailable, q.DataStatus);
        Assert.True(q.IsUnsupported);
        Assert.Equal("Not supported by Fake", q.ErrorReason);
        Assert.Null(q.Price);
    }

    [Fact]
    public async Task SymbolError_WithoutValue_IsError_AndNeverZero()
    {
        await StartWith(Nvda);

        _service.Apply(new SymbolError("NVDA", "HTTP 500"));

        var q = Get("NVDA");
        Assert.Equal(QuoteDataStatus.Error, q.DataStatus);
        Assert.Null(q.Price);
    }

    [Fact]
    public async Task NonRealTimeProvider_IsDelayed()
    {
        _realTime = false;
        await StartWith(Nvda);

        _service.Apply(Price("NVDA", 101m));

        Assert.Equal(QuoteDataStatus.Delayed, Get("NVDA").DataStatus);
    }

    [Fact]
    public async Task Evaluate_MarksStaleAfter60SecondsDuringSession()
    {
        await StartWith(Nvda);
        _service.Apply(Price("NVDA", 101m));
        _service.Flush();
        _batches.Clear();

        _time.Advance(TimeSpan.FromSeconds(61));
        await _service.EvaluateAsync(CancellationToken.None);
        _service.Flush();

        Assert.Equal(QuoteDataStatus.Stale, Get("NVDA").DataStatus);
        Assert.Equal(101m, Get("NVDA").Price);
        Assert.Single(_batches);
    }

    [Fact]
    public async Task ConnectionChanged_UpdatesStateAndRaisesStatus()
    {
        await StartWith(Nvda);
        var raised = 0;
        _service.StatusChanged += (_, _) => raised++;
        var retry = _time.GetUtcNow().AddSeconds(4);

        _service.Apply(new ConnectionChanged(ConnectionState.Reconnecting, "lost", retry));
        _service.Flush();

        Assert.Equal(ConnectionState.Reconnecting, _service.ConnectionState);
        Assert.Equal(retry, _service.RetryAt);
        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task RemovedInstrument_IsDroppedAndUnsubscribed()
    {
        await StartWith(Nvda, Amd);

        await _service.SetInstrumentsAsync([Amd], CancellationToken.None);
        _service.Apply(Price("NVDA", 150m));

        Assert.Equal(["AMD"], _service.GetQuotes().Select(q => q.Symbol));
        Assert.Equal(["AMD"], Provider.SubscriptionCalls[^1].Select(i => i.Symbol));
    }

    [Fact]
    public async Task RefreshSnapshots_AppliesResults()
    {
        await StartWith(Nvda, Sox);
        Provider.Snapshots["NVDA"] = QuoteResult.Ok(Price("NVDA", 99m));
        Provider.Snapshots["SOX"] = QuoteResult.NotSupported("index plan required");

        await _service.RefreshSnapshotsAsync([Nvda, Sox], CancellationToken.None);

        Assert.Equal(99m, Get("NVDA").Price);
        Assert.True(Get("SOX").IsUnsupported);
    }

    [Fact]
    public async Task SwitchProvider_DisposesOldAndClearsValues()
    {
        await StartWith(Nvda);
        var old = Provider;
        _service.Apply(Price("NVDA", 120m));

        await _service.SwitchProviderAsync("other", CancellationToken.None);

        Assert.True(old.Disposed);
        Assert.Equal("other", _service.ProviderId);
        Assert.Null(Get("NVDA").Price);
        Assert.Equal(["NVDA"], Provider.SubscriptionCalls[^1].Select(i => i.Symbol));
        Assert.Equal(ConnectionState.Loading, _service.ConnectionState);
    }

    [Fact]
    public async Task SymbolExists_UsesExactSearchMatch()
    {
        await StartWith(Nvda);

        Assert.True(await _service.SymbolExistsAsync("nvda", CancellationToken.None));
        Assert.False(await _service.SymbolExistsAsync("NV", CancellationToken.None));
    }

    [Fact]
    public async Task Session_UsesCalculatorWhenProviderSilent()
    {
        await StartWith(Nvda);
        _time.Advance(TimeSpan.FromHours(7)); // 17:00 ET

        await _service.EvaluateAsync(CancellationToken.None);

        Assert.Equal(MarketSession.AfterHours, _service.Session);
    }

    [Fact]
    public async Task Session_PrefersProviderReport()
    {
        _marketStatus = true;
        await StartWith(Nvda);
        Provider.ReportedSession = MarketSession.Closed; // e.g. unscheduled closure

        await _service.EvaluateAsync(CancellationToken.None);

        Assert.Equal(MarketSession.Closed, _service.Session);
    }

    [Fact]
    public async Task ClosedSession_DoesNotMarkStale()
    {
        await StartWith(Nvda);
        _time.Advance(TimeSpan.FromHours(12)); // 03:00 ET next day → closed
        _service.Apply(new QuoteUpdated("NVDA", 101m, 100m, null, null, _time.GetUtcNow().AddHours(-6)));

        await _service.EvaluateAsync(CancellationToken.None);

        Assert.Equal(MarketSession.Closed, _service.Session);
        Assert.Equal(QuoteDataStatus.Live, Get("NVDA").DataStatus);
    }

    [Fact]
    public async Task History_RecordsObservedPricesPerMinute_UsingExchangeTime()
    {
        await StartWith(Nvda);
        var t = _time.GetUtcNow();

        _service.Apply(new QuoteUpdated("NVDA", 101m, 100m, null, t, t));
        _service.Apply(new QuoteUpdated("NVDA", 102m, 100m, null, t.AddSeconds(30), t.AddSeconds(30)));
        _service.Apply(new QuoteUpdated("NVDA", 103m, 100m, null, t.AddMinutes(1), t.AddMinutes(1)));

        Assert.Equal([102m, 103m], _service.GetHistory("NVDA").Select(p => p.Price));
    }

    [Fact]
    public async Task History_IgnoresInvalidPrices_AndUnknownSymbols()
    {
        await StartWith(Nvda);

        _service.Apply(Price("NVDA", 0m));
        _service.Apply(Price("AMD", 50m));

        Assert.Empty(_service.GetHistory("NVDA"));
        Assert.Empty(_service.GetHistory("AMD"));
    }

    [Fact]
    public async Task History_IsClearedOnProviderSwitch()
    {
        await StartWith(Nvda);
        _service.Apply(Price("NVDA", 101m));

        await _service.SwitchProviderAsync("other", CancellationToken.None);

        Assert.Empty(_service.GetHistory("NVDA"));
    }

    [Fact]
    public async Task SeedHistory_MergesAndMarksDirty()
    {
        await StartWith(Nvda);
        var t = _time.GetUtcNow();

        _service.SeedHistory("NVDA", [new PricePoint(t.AddMinutes(-2), 99m), new PricePoint(t.AddMinutes(-1), 100m)]);
        _service.Flush();

        Assert.Equal(2, _service.GetHistory("NVDA").Count);
        Assert.Single(_batches);
    }
}
