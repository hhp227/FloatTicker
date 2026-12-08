using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockFloat.Data.Providers;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Models;
using StockFloat.Domain.Services;

namespace StockFloat.Data.Services;

public sealed record MarketDataServiceOptions
{
    /// <summary>UI batch interval: at most 4 UI updates per second (research R3).</summary>
    public TimeSpan FlushInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Status (Stale) re-evaluation interval (research R4).</summary>
    public TimeSpan EvaluateInterval { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan SessionRefreshInterval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Snapshot polling when the provider cannot stream.</summary>
    public TimeSpan OpenPollInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Reduced snapshot polling while the market is closed (FR-021).</summary>
    public TimeSpan ClosedPollInterval { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Tests disable the timer/consumer loops and drive the service explicitly.</summary>
    public bool RunBackgroundLoops { get; init; } = true;
}

/// <summary>
/// Owns the active <see cref="IMarketDataProvider"/> and is the only thing view models talk to (constitution II).
/// Consumes provider events off the UI thread, coalesces them per symbol and publishes changed quotes in batches.
/// </summary>
public sealed class MarketDataService : IAsyncDisposable
{
    private readonly ProviderRegistry _registry;
    private readonly TimeProvider _time;
    private readonly MarketSessionCalculator _sessionCalculator;
    private readonly MarketDataServiceOptions _options;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Quote> _quotes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dirty = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PriceHistory> _history = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _providerLock = new(1, 1);
    private readonly Dictionary<string, (DateTimeOffset At, IReadOnlyList<PricePoint> Points)> _rangeCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RangeFetch> _rangeFetches = new(StringComparer.Ordinal);

    private List<Instrument> _instruments = [];
    private IMarketDataProvider? _provider;
    private CancellationTokenSource? _providerCts;
    private Task? _consumer;
    private CancellationTokenSource? _loopsCts;
    private List<Task> _loops = [];
    private (MarketSession Session, DateTimeOffset AsOf)? _providerSession;
    private DateTimeOffset _lastSnapshotRefresh = DateTimeOffset.MinValue;
    private DateTimeOffset _lastSessionPoll = DateTimeOffset.MinValue;
    private bool _statusDirty;

    public MarketDataService(
        ProviderRegistry registry,
        TimeProvider time,
        MarketSessionCalculator sessionCalculator,
        MarketDataServiceOptions? options = null,
        ILogger<MarketDataService>? logger = null)
    {
        _registry = registry;
        _time = time;
        _sessionCalculator = sessionCalculator;
        _options = options ?? new MarketDataServiceOptions();
        _logger = (ILogger?)logger ?? NullLogger.Instance;
        Session = sessionCalculator.Current;
    }

    /// <summary>Raised (off the UI thread) with only the quotes that changed since the last batch.</summary>
    public event EventHandler<IReadOnlyList<Quote>>? QuotesChanged;

    /// <summary>Raised (off the UI thread) when connection state, session or provider changes.</summary>
    public event EventHandler? StatusChanged;

    public ProviderCapabilities? Capabilities { get; private set; }

    public string? ProviderId { get; private set; }

    public ConnectionState ConnectionState { get; private set; } = ConnectionState.Loading;

    public string? ConnectionReason { get; private set; }

    public DateTimeOffset? RetryAt { get; private set; }

    public MarketSession Session { get; private set; }

    public IReadOnlyList<Quote> GetQuotes()
    {
        lock (_gate)
        {
            return _instruments.Select(i => _quotes.TryGetValue(i.Symbol, out var q) ? q : Quote.Empty(i)).ToList();
        }
    }

    /// <summary>Intraday points for mini charts (US8): provider history if offered, otherwise prices observed since start.</summary>
    public IReadOnlyList<PricePoint> GetHistory(string symbol)
    {
        lock (_gate)
        {
            return _history.TryGetValue(symbol, out var h) ? h.Snapshot() : [];
        }
    }

    /// <summary>
    /// Multi-day chart history from the current provider (detail chart). Null when the provider does not offer the
    /// range; results are cached briefly so switching ranges back and forth does not refetch. Concurrent requests for
    /// the same range share one fetch (e.g. a prefetch and the user's click), and <paramref name="onPartial"/> receives
    /// the series so far while a paged fetch is still running (on any thread).
    /// </summary>
    public async Task<IReadOnlyList<PricePoint>?> GetRangeHistoryAsync(
        Instrument instrument, ChartRange range, CancellationToken ct, Action<IReadOnlyList<PricePoint>>? onPartial = null)
    {
        var provider = _provider;
        if (provider is not IPriceHistorySource source)
        {
            return null;
        }

        var key = (ProviderId ?? string.Empty) + "|" + instrument.Symbol.ToUpperInvariant() + "|" + range;
        var now = _time.GetUtcNow();
        RangeFetch fetch;
        IReadOnlyList<PricePoint>? soFar;
        lock (_gate)
        {
            if (_rangeCache.TryGetValue(key, out var cached) && now - cached.At < RangeCacheTtl(range))
            {
                return cached.Points;
            }

            if (!_rangeFetches.TryGetValue(key, out fetch!))
            {
                // The fetch belongs to the service, not the caller: closing the chart must not throw away a page
                // walk that a later click will want. Only a provider switch cancels it.
                var token = _providerCts?.Token ?? CancellationToken.None;
                fetch = new RangeFetch();
                _rangeFetches[key] = fetch;
                var started = fetch;
                fetch.Task = Task.Run(() => FetchRangeAsync(provider, source, instrument, range, key, started, now, token), CancellationToken.None);
            }

            soFar = fetch.Subscribe(onPartial);
        }

        try
        {
            if (soFar is not null)
            {
                onPartial!(soFar); // joined a fetch that is already part-way through
            }

            return await fetch.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                fetch.Unsubscribe(onPartial);
            }
        }
    }

    private async Task<IReadOnlyList<PricePoint>?> FetchRangeAsync(
        IMarketDataProvider provider, IPriceHistorySource source, Instrument instrument, ChartRange range, string key,
        RangeFetch fetch, DateTimeOffset startedAt, CancellationToken ct)
    {
        try
        {
            var points = await source.GetHistoryAsync(instrument, range, fetch.Report, ct).ConfigureAwait(false);
            if (points is { Count: > 0 } && ReferenceEquals(provider, _provider))
            {
                lock (_gate)
                {
                    _rangeCache[key] = (startedAt, points);
                }
            }

            return points;
        }
        finally
        {
            lock (_gate)
            {
                if (_rangeFetches.TryGetValue(key, out var current) && ReferenceEquals(current, fetch))
                {
                    _rangeFetches.Remove(key);
                }
            }
        }
    }

    /// <summary>One in-flight history fetch shared by everyone who asked for the same range.</summary>
    private sealed class RangeFetch
    {
        private readonly Lock _lock = new();
        private readonly List<Action<IReadOnlyList<PricePoint>>> _listeners = [];
        private IReadOnlyList<PricePoint>? _latest;

        public Task<IReadOnlyList<PricePoint>?> Task { get; set; } = null!;

        /// <returns>The partial series so far (to replay to a late subscriber), or null.</returns>
        public IReadOnlyList<PricePoint>? Subscribe(Action<IReadOnlyList<PricePoint>>? listener)
        {
            if (listener is null)
            {
                return null;
            }

            lock (_lock)
            {
                _listeners.Add(listener);
                return _latest;
            }
        }

        public void Unsubscribe(Action<IReadOnlyList<PricePoint>>? listener)
        {
            if (listener is null)
            {
                return;
            }

            lock (_lock)
            {
                _listeners.Remove(listener);
            }
        }

        public void Report(IReadOnlyList<PricePoint> soFar)
        {
            Action<IReadOnlyList<PricePoint>>[] listeners;
            lock (_lock)
            {
                _latest = soFar;
                listeners = [.. _listeners];
            }

            foreach (var listener in listeners)
            {
                listener(soFar);
            }
        }
    }

    private static TimeSpan RangeCacheTtl(ChartRange range) =>
        range == ChartRange.Week ? TimeSpan.FromMinutes(2) : TimeSpan.FromMinutes(15);

    public async Task StartAsync(string? providerId, CancellationToken ct)
    {
        await SwitchProviderAsync(providerId, ct).ConfigureAwait(false);
        if (_options.RunBackgroundLoops)
        {
            _loopsCts = new CancellationTokenSource();
            var token = _loopsCts.Token;
            _loops =
            [
                RunPeriodicAsync(_options.FlushInterval, Flush, token),
                RunPeriodicAsync(_options.EvaluateInterval, () => _ = EvaluateAsync(token), token),
            ];
        }
    }

    /// <summary>Replaces the provider (e.g. after the user enters an API key). Quotes from the old source are cleared.</summary>
    public async Task SwitchProviderAsync(string? providerId, CancellationToken ct)
    {
        await _providerLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopProviderAsync().ConfigureAwait(false);

            var (provider, resolvedId) = _registry.Create(providerId);
            _provider = provider;
            ProviderId = resolvedId;
            Capabilities = provider.Capabilities;
            _providerSession = null;
            lock (_gate)
            {
                _quotes.Clear();
                _history.Clear();
                foreach (var instrument in _instruments)
                {
                    _quotes[instrument.Symbol] = Quote.Empty(instrument);
                    _dirty.Add(instrument.Symbol);
                }
            }

            SetConnection(ConnectionState.Loading, null, null);
            _providerCts = new CancellationTokenSource();
            if (_options.RunBackgroundLoops)
            {
                var token = _providerCts.Token;
                _consumer = Task.Run(() => ConsumeAsync(provider, token), CancellationToken.None);
            }

            await provider.StartAsync(ct).ConfigureAwait(false);
            List<Instrument> instruments;
            lock (_gate)
            {
                instruments = [.. _instruments];
            }

            await provider.SetSubscriptionsAsync(instruments, ct).ConfigureAwait(false);
            _logger.LogInformation("Market data provider {ProviderId} started", resolvedId);
            if (_options.RunBackgroundLoops)
            {
                _ = RefreshSnapshotsAsync(instruments, _providerCts.Token);
            }
        }
        finally
        {
            _providerLock.Release();
        }

        RaiseStatusChanged();
    }

    public async Task SetInstrumentsAsync(IReadOnlyList<Instrument> instruments, CancellationToken ct)
    {
        List<Instrument> added;
        lock (_gate)
        {
            var known = _quotes.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var wanted = instruments.Select(i => i.Symbol).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var symbol in known.Where(s => !wanted.Contains(s)))
            {
                _quotes.Remove(symbol);
                _history.Remove(symbol);
                _dirty.Remove(symbol);
            }

            added = instruments.Where(i => !known.Contains(i.Symbol)).ToList();
            foreach (var instrument in added)
            {
                _quotes[instrument.Symbol] = Quote.Empty(instrument);
                _dirty.Add(instrument.Symbol);
            }

            _instruments = [.. instruments];
        }

        var provider = _provider;
        if (provider is not null)
        {
            await provider.SetSubscriptionsAsync(instruments, ct).ConfigureAwait(false);
            if (added.Count > 0 && _options.RunBackgroundLoops && _providerCts is { } cts)
            {
                _ = RefreshSnapshotsAsync(added, cts.Token);
            }
        }
    }

    public Task<SearchResult> SearchAsync(string query, CancellationToken ct) =>
        _provider?.SearchAsync(query, ct) ?? Task.FromResult(SearchResult.Empty);

    /// <summary>Ticker validation for the watchlist (FR-030): the provider must know the exact symbol.</summary>
    public async Task<bool> SymbolExistsAsync(string symbol, CancellationToken ct)
    {
        var result = await SearchAsync(symbol, ct).ConfigureAwait(false);
        return result.Hits.Any(h => string.Equals(h.Symbol, symbol, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Network became available or the PC resumed: skip backoff and refresh values.</summary>
    public void RequestReconnectNow()
    {
        (_provider as IReconnectable)?.ReconnectNow();
        if (_providerCts is { } cts)
        {
            _ = RefreshSnapshotsAsync(GetInstrumentsCopy(), cts.Token);
        }
    }

    public async Task StopAsync()
    {
        if (_loopsCts is not null)
        {
            await _loopsCts.CancelAsync().ConfigureAwait(false);
            await SafeWhenAll(_loops).ConfigureAwait(false);
            _loopsCts.Dispose();
            _loopsCts = null;
        }

        await _providerLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopProviderAsync().ConfigureAwait(false);
        }
        finally
        {
            _providerLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _providerLock.Dispose();
    }

    /// <summary>Applies one provider event (also used directly by tests).</summary>
    internal void Apply(MarketDataEvent e)
    {
        switch (e)
        {
            case QuoteUpdated u:
                ApplyQuote(u);
                break;
            case SymbolUnsupported u:
                UpdateQuote(u.Symbol, q => q with
                {
                    IsUnsupported = true,
                    Price = null,
                    Change = null,
                    ChangePercent = null,
                    ErrorReason = u.Reason,
                });
                break;
            case SymbolError err:
                UpdateQuote(err.Symbol, q => q with { ErrorReason = err.Reason });
                break;
            case ConnectionChanged c:
                var wasDown = ConnectionState is ConnectionState.Reconnecting or ConnectionState.Disconnected or ConnectionState.RateLimited;
                SetConnection(c.State, c.Reason, c.RetryAt);
                if (c.State == ConnectionState.Connected && wasDown && _options.RunBackgroundLoops && _providerCts is { } cts)
                {
                    _ = RefreshSnapshotsAsync(GetInstrumentsCopy(), cts.Token);
                }

                break;
            case MarketSessionReported s:
                _providerSession = (s.Session, s.AsOf);
                break;
        }
    }

    /// <summary>Drains events already queued by the provider (tests run without the consumer loop).</summary>
    internal void ProcessPendingEvents()
    {
        while (_provider?.Events.TryRead(out var e) == true)
        {
            Apply(e);
        }
    }

    /// <summary>Publishes the batch of changed quotes and pending status changes.</summary>
    internal void Flush()
    {
        List<Quote> changed;
        bool status;
        lock (_gate)
        {
            changed = _dirty.Where(_quotes.ContainsKey).Select(s => _quotes[s]).ToList();
            _dirty.Clear();
            status = _statusDirty;
            _statusDirty = false;
        }

        if (changed.Count > 0)
        {
            QuotesChanged?.Invoke(this, changed);
        }

        if (status)
        {
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Re-evaluates the session and every quote's status; triggers polling when due.</summary>
    internal async Task EvaluateAsync(CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var provider = _provider;
        if (provider is { Capabilities.SupportsMarketStatus: true } && now - _lastSessionPoll >= _options.SessionRefreshInterval)
        {
            _lastSessionPoll = now;
            var reported = await provider.GetMarketSessionAsync(ct).ConfigureAwait(false);
            if (reported is { } s && s != MarketSession.Unknown)
            {
                _providerSession = (s, now);
            }
        }

        var session = _providerSession is { } ps && now - ps.AsOf < TimeSpan.FromMinutes(2)
            ? ps.Session
            : _sessionCalculator.GetSession(now);
        if (session != Session)
        {
            Session = session;
            MarkStatusDirty();
        }

        var realTime = Capabilities?.IsRealTime ?? false;
        lock (_gate)
        {
            foreach (var (symbol, quote) in _quotes.ToList())
            {
                var status = QuoteStatusEvaluator.Evaluate(quote, realTime, session, now);
                if (status != quote.DataStatus)
                {
                    _quotes[symbol] = quote with { DataStatus = status };
                    _dirty.Add(symbol);
                }
            }
        }

        if (provider is not null && _options.RunBackgroundLoops && _providerCts is { } cts)
        {
            var interval = session == MarketSession.Closed
                ? _options.ClosedPollInterval
                : provider.Capabilities.SupportsStreaming ? (TimeSpan?)null : _options.OpenPollInterval;
            if (interval is { } i && now - _lastSnapshotRefresh >= i)
            {
                _ = RefreshSnapshotsAsync(GetInstrumentsCopy(), cts.Token);
            }
        }
    }

    internal async Task RefreshSnapshotsAsync(IReadOnlyList<Instrument> instruments, CancellationToken ct)
    {
        var provider = _provider;
        if (provider is null)
        {
            return;
        }

        _lastSnapshotRefresh = _time.GetUtcNow();
        foreach (var instrument in instruments)
        {
            if (ct.IsCancellationRequested || !ReferenceEquals(provider, _provider))
            {
                return;
            }

            try
            {
                if (provider is IIntradayHistorySource historySource && GetHistory(instrument.Symbol).Count < 2)
                {
                    var points = await historySource.GetIntradayAsync(instrument, ct).ConfigureAwait(false);
                    SeedHistory(instrument.Symbol, points);
                }

                var result = await provider.GetSnapshotAsync(instrument, ct).ConfigureAwait(false);
                switch (result.Kind)
                {
                    case QuoteResultKind.Success when result.Value is not null:
                        ApplyQuote(result.Value);
                        break;
                    case QuoteResultKind.Unsupported:
                        Apply(new SymbolUnsupported(instrument.Symbol, result.Reason ?? "Not supported"));
                        break;
                    case QuoteResultKind.Error:
                        Apply(new SymbolError(instrument.Symbol, result.Reason ?? "Error"));
                        break;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
#pragma warning disable CA1031 // never let a provider bug crash the app (FR-022)
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _logger.LogWarning(ex, "Snapshot for {Symbol} failed", instrument.Symbol);
            }
        }
    }

    private void ApplyQuote(QuoteUpdated u)
    {
        if (!PriceChangeCalculator.IsValidPrice(u.Price))
        {
            return; // contract C2 / FR-017: never show an invalid price
        }

        lock (_gate)
        {
            if (_quotes.ContainsKey(u.Symbol))
            {
                if (!_history.TryGetValue(u.Symbol, out var history))
                {
                    history = _history[u.Symbol] = new PriceHistory(_sessionCalculator.ToMarketTime);
                }

                history.Add(new PricePoint(u.MarketTime ?? u.ReceivedAt, u.Price));
            }
        }

        UpdateQuote(u.Symbol, q =>
        {
            var previousClose = u.PreviousClose ?? q.PreviousClose;
            var (change, percent) = PriceChangeCalculator.Compute(u.Price, previousClose);
            return q with
            {
                Name = q.Name ?? u.Name,
                Price = u.Price,
                PreviousClose = previousClose,
                Change = change,
                ChangePercent = percent,
                Volume = u.Volume ?? q.Volume,
                UpdatedAt = u.ReceivedAt,
                MarketTime = u.MarketTime ?? q.MarketTime,
                ErrorReason = null,
                IsUnsupported = false,
                IsRealTime = u.IsRealTime ?? q.IsRealTime,
                Source = u.Source ?? q.Source,
                Currency = string.IsNullOrWhiteSpace(u.Currency) ? q.Currency : u.Currency.ToUpperInvariant(),
            };
        });
    }

    internal void SeedHistory(string symbol, IReadOnlyList<PricePoint> points)
    {
        if (points.Count == 0)
        {
            return;
        }

        lock (_gate)
        {
            if (!_quotes.ContainsKey(symbol))
            {
                return;
            }

            if (!_history.TryGetValue(symbol, out var history))
            {
                history = _history[symbol] = new PriceHistory(_sessionCalculator.ToMarketTime);
            }

            history.Seed(points);
            _dirty.Add(symbol);
        }
    }

    private void UpdateQuote(string symbol, Func<Quote, Quote> change)
    {
        var now = _time.GetUtcNow();
        var realTime = Capabilities?.IsRealTime ?? false;
        lock (_gate)
        {
            if (!_quotes.TryGetValue(symbol, out var current))
            {
                return; // not (or no longer) subscribed
            }

            var next = change(current);
            next = next with { DataStatus = QuoteStatusEvaluator.Evaluate(next, realTime, Session, now) };
            if (IsVisiblyDifferent(current, next))
            {
                _dirty.Add(symbol);
            }

            _quotes[symbol] = next;
        }
    }

    /// <summary>Identical values must not cause UI work (constitution III). Times matter at 1-second resolution.</summary>
    private static bool IsVisiblyDifferent(Quote a, Quote b) =>
        a with { UpdatedAt = null, MarketTime = null } != b with { UpdatedAt = null, MarketTime = null }
        || TruncateToSecond(a.UpdatedAt) != TruncateToSecond(b.UpdatedAt);

    private static long? TruncateToSecond(DateTimeOffset? t) => t?.ToUnixTimeSeconds();

    private void SetConnection(ConnectionState state, string? reason, DateTimeOffset? retryAt)
    {
        ConnectionState = state;
        ConnectionReason = reason;
        RetryAt = retryAt;
        MarkStatusDirty();
    }

    private void MarkStatusDirty()
    {
        lock (_gate)
        {
            _statusDirty = true;
        }
    }

    private void RaiseStatusChanged()
    {
        MarkStatusDirty();
        if (!_options.RunBackgroundLoops)
        {
            Flush();
        }
    }

    private List<Instrument> GetInstrumentsCopy()
    {
        lock (_gate)
        {
            return [.. _instruments];
        }
    }

    private async Task ConsumeAsync(IMarketDataProvider provider, CancellationToken ct)
    {
        try
        {
            await foreach (var e in provider.Events.ReadAllAsync(ct).ConfigureAwait(false))
            {
                Apply(e);
            }
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Market data consumer failed");
            SetConnection(ConnectionState.Disconnected, "Internal error", null);
        }
    }

    private async Task RunPeriodicAsync(TimeSpan interval, Action action, CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(interval, _time);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    action();
                }
#pragma warning disable CA1031
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    _logger.LogError(ex, "Periodic market data task failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task StopProviderAsync()
    {
        var provider = _provider;
        _provider = null;
        if (_providerCts is not null)
        {
            await _providerCts.CancelAsync().ConfigureAwait(false);
        }

        if (provider is not null)
        {
            try
            {
                await provider.DisposeAsync().ConfigureAwait(false);
            }
#pragma warning disable CA1031
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _logger.LogWarning(ex, "Provider dispose failed");
            }
        }

        if (_consumer is not null)
        {
            await SafeWhenAll([_consumer]).ConfigureAwait(false);
            _consumer = null;
        }

        _providerCts?.Dispose();
        _providerCts = null;
    }

    private static async Task SafeWhenAll(IEnumerable<Task> tasks)
    {
        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }
}
