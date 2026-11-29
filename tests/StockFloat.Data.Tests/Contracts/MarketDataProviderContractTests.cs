using System.Diagnostics;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Tests.Contracts;

/// <summary>
/// Reusable contract suite every <see cref="IMarketDataProvider"/> must pass (contracts/market-data-provider.md).
/// A new vendor = inherit this class, implement the factory hooks, make it green.
/// </summary>
public abstract class MarketDataProviderContractTests
{
    protected static readonly TimeSpan EventTimeout = TimeSpan.FromSeconds(10);

    protected static IReadOnlyList<Instrument> SampleInstruments { get; } =
    [
        new("NVDA", InstrumentKind.Stock),
        new("AMD", InstrumentKind.Stock),
    ];

    /// <summary>Creates a provider in a healthy state.</summary>
    protected abstract IMarketDataProvider CreateProvider();

    /// <summary>Creates a provider configured so that the returned index is unsupported, or null to skip C3.</summary>
    protected virtual (IMarketDataProvider Provider, Instrument Index)? CreateWithUnsupportedIndex() => null;

    // Fault-injection hooks (C4–C6). Return false when the provider under test cannot simulate the fault.

    /// <summary>Drops the connection; it must recover by itself.</summary>
    protected virtual bool TrySimulateDisconnect(IMarketDataProvider provider) => false;

    protected virtual bool TrySimulateRateLimit(IMarketDataProvider provider, TimeSpan duration) => false;

    protected virtual bool TrySimulateAuthFailure(IMarketDataProvider provider) => false;

    [Fact]
    public async Task C1_SnapshotForUnknownSymbol_DoesNotThrow()
    {
        await using var provider = CreateProvider();
        await provider.StartAsync(CancellationToken.None);

        var result = await provider.GetSnapshotAsync(new Instrument("ZZZZZZ", InstrumentKind.Stock), CancellationToken.None);

        Assert.NotNull(result);
        if (result.Kind == QuoteResultKind.Success)
        {
            Assert.True(result.Value!.Price > 0m);
        }
    }

    [Fact]
    public async Task C1_SearchWithOddInput_DoesNotThrow()
    {
        await using var provider = CreateProvider();

        var empty = await provider.SearchAsync("   ", CancellationToken.None);
        var weird = await provider.SearchAsync("%%%/\\\"", CancellationToken.None);

        Assert.NotNull(empty);
        Assert.NotNull(weird);
    }

    [Fact]
    public async Task C2_QuoteUpdates_HavePositivePrices()
    {
        await using var provider = CreateProvider();
        await provider.StartAsync(CancellationToken.None);
        await provider.SetSubscriptionsAsync(SampleInstruments, CancellationToken.None);

        var quotes = await CollectAsync<QuoteUpdated>(provider, count: 6);

        Assert.NotEmpty(quotes);
        Assert.All(quotes, q => Assert.True(q.Price > 0m, $"{q.Symbol} price {q.Price}"));
    }

    [Fact]
    public async Task C3_UnsupportedIndex_EmitsSymbolUnsupported()
    {
        var setup = CreateWithUnsupportedIndex();
        if (setup is null)
        {
            return;
        }

        var (provider, index) = setup.Value;
        await using (provider)
        {
            await provider.StartAsync(CancellationToken.None);
            await provider.SetSubscriptionsAsync([index], CancellationToken.None);

            var unsupported = await FirstAsync<SymbolUnsupported>(provider, e => e.Symbol == index.Symbol);

            Assert.Equal(index.Symbol, unsupported.Symbol);
        }
    }

    [Fact]
    public async Task C8_SetSubscriptions_DoesNotBlockCaller()
    {
        await using var provider = CreateProvider();
        await provider.StartAsync(CancellationToken.None);

        var sw = Stopwatch.StartNew();
        await provider.SetSubscriptionsAsync(SampleInstruments, CancellationToken.None);
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"SetSubscriptionsAsync took {sw.Elapsed}");
    }

    [Fact]
    public async Task C9_Dispose_CompletesEventChannel()
    {
        var provider = CreateProvider();
        await provider.StartAsync(CancellationToken.None);
        await provider.SetSubscriptionsAsync(SampleInstruments, CancellationToken.None);

        await provider.DisposeAsync();

        // The reader completes once the writer is completed and remaining items are drained.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await foreach (var _ in provider.Events.ReadAllAsync(cts.Token))
        {
        }

        await provider.Events.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(provider.Events.Completion.IsCompleted);
    }

    [Fact]
    public async Task C4_AfterDisconnect_ReconnectsAndRestoresAllSubscriptions()
    {
        await using var provider = CreateProvider();
        await provider.StartAsync(CancellationToken.None);
        await provider.SetSubscriptionsAsync(SampleInstruments, CancellationToken.None);
        await FirstAsync<ConnectionChanged>(provider, c => c.State == ConnectionState.Connected);

        if (!TrySimulateDisconnect(provider))
        {
            return;
        }

        await FirstAsync<ConnectionChanged>(provider, c => c.State == ConnectionState.Reconnecting);
        await FirstAsync<ConnectionChanged>(provider, c => c.State == ConnectionState.Connected);
        var symbols = new HashSet<string>();
        foreach (var q in await CollectAsync<QuoteUpdated>(provider, count: 10))
        {
            symbols.Add(q.Symbol);
            if (symbols.Count == SampleInstruments.Count)
            {
                break;
            }
        }

        Assert.Equal(SampleInstruments.Select(i => i.Symbol).ToHashSet(), symbols);
    }

    [Fact]
    public async Task C5_RateLimited_ReportsRetryAt_AndRefusesRequests()
    {
        await using var provider = CreateProvider();
        await provider.StartAsync(CancellationToken.None);
        await FirstAsync<ConnectionChanged>(provider, c => c.State == ConnectionState.Connected);

        if (!TrySimulateRateLimit(provider, TimeSpan.FromSeconds(30)))
        {
            return;
        }

        var limited = await FirstAsync<ConnectionChanged>(provider, c => c.State == ConnectionState.RateLimited);
        var snapshot = await provider.GetSnapshotAsync(SampleInstruments[0], CancellationToken.None);

        Assert.NotNull(limited.RetryAt);
        Assert.Equal(QuoteResultKind.Error, snapshot.Kind);
    }

    [Fact]
    public async Task C6_AuthFailure_IsNotRetriedAutomatically()
    {
        await using var provider = CreateProvider();
        await provider.StartAsync(CancellationToken.None);
        await provider.SetSubscriptionsAsync(SampleInstruments, CancellationToken.None);
        await FirstAsync<ConnectionChanged>(provider, c => c.State == ConnectionState.Connected);

        if (!TrySimulateAuthFailure(provider))
        {
            return;
        }

        await FirstAsync<ConnectionChanged>(provider, c => c.State == ConnectionState.AuthFailed);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
        var after = new List<MarketDataEvent>();
        try
        {
            await foreach (var e in provider.Events.ReadAllAsync(cts.Token))
            {
                after.Add(e);
            }
        }
        catch (OperationCanceledException)
        {
        }

        Assert.DoesNotContain(after, e => e is ConnectionChanged { State: ConnectionState.Connected });
        Assert.DoesNotContain(after, e => e is QuoteUpdated);
    }

    protected static async Task<List<T>> CollectAsync<T>(IMarketDataProvider provider, int count, Func<T, bool>? predicate = null)
        where T : MarketDataEvent
    {
        var result = new List<T>();
        using var cts = new CancellationTokenSource(EventTimeout);
        try
        {
            await foreach (var e in provider.Events.ReadAllAsync(cts.Token))
            {
                if (e is T t && (predicate?.Invoke(t) ?? true))
                {
                    result.Add(t);
                    if (result.Count >= count)
                    {
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }

        return result;
    }

    protected static async Task<T> FirstAsync<T>(IMarketDataProvider provider, Func<T, bool>? predicate = null)
        where T : MarketDataEvent
    {
        var list = await CollectAsync(provider, 1, predicate);
        Assert.True(list.Count == 1, $"Expected a {typeof(T).Name} event within {EventTimeout}");
        return list[0];
    }
}
