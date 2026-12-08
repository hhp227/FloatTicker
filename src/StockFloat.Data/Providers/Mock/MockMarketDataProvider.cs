using System.Threading.Channels;
using StockFloat.Data.Networking;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Models;
using StockFloat.Domain.Services;

namespace StockFloat.Data.Providers.Mock;

public sealed record MockProviderOptions
{
    public TimeSpan TickInterval { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan ConnectDelay { get; init; } = TimeSpan.FromMilliseconds(300);
    public TimeSpan DisconnectEvery { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan OutageDuration { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan RateLimitAfter { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan RateLimitDuration { get; init; } = TimeSpan.FromSeconds(20);
    public int StallAfterTicks { get; init; } = 3;
    public MockScenario Scenario { get; init; } = MockScenario.None;
    public int Seed { get; init; } = 20261129;

    /// <summary>Length of the demo intraday history (minutes).</summary>
    public int HistoryMinutes { get; init; } = 180;

    /// <summary>Mock data is labelled delayed by default (tasks T020); always shown with the DEMO badge.</summary>
    public bool IsRealTime { get; init; }
}

/// <summary>
/// Demo data provider: seeded random walk around plausible base prices (research R12). Never presented as real
/// quotes — <see cref="ProviderCapabilities.IsMock"/> makes the UI show a DEMO badge (FR-023a).
/// </summary>
public sealed class MockMarketDataProvider : IMarketDataProvider, IIntradayHistorySource, IPriceHistorySource
{
    public const string ProviderId = ProviderRegistry.MockId;

    private readonly MockProviderOptions _options;
    private readonly TimeProvider _time;
    private readonly Channel<MarketDataEvent> _channel = Channel.CreateBounded<MarketDataEvent>(
        new BoundedChannelOptions(1024) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    private readonly Lock _gate = new();
    private readonly Dictionary<string, SymbolState> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _subscribed = new(StringComparer.OrdinalIgnoreCase);
    private readonly ReconnectPolicy _reconnect = new();
    private readonly Random _random;

    private ConnectionState _state = ConnectionState.Loading;
    private DateTimeOffset _rateLimitedUntil;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private int _ticks;
    private bool _stopped;

    public MockMarketDataProvider(MockProviderOptions? options = null, TimeProvider? timeProvider = null)
    {
        _options = options ?? new MockProviderOptions();
        _time = timeProvider ?? TimeProvider.System;
        _random = new Random(_options.Seed);
        Capabilities = new ProviderCapabilities(
            ProviderId,
            "Demo data",
            IsMock: true,
            IsRealTime: _options.IsRealTime,
            SupportsStreaming: true,
            SupportsVolume: true,
            SupportsMarketStatus: false,
            SupportedIndexSymbols: DefaultInstruments.Indices
                .Select(i => i.Symbol)
                .Where(s => !IsScenarioUnsupported(s))
                .ToHashSet(StringComparer.OrdinalIgnoreCase));
    }

    public ProviderCapabilities Capabilities { get; }

    public ChannelReader<MarketDataEvent> Events => _channel.Reader;

    public ConnectionState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public IReadOnlyCollection<string> Subscriptions
    {
        get
        {
            lock (_gate)
            {
                return [.. _subscribed];
            }
        }
    }

    public Task StartAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_loop is not null || _stopped)
            {
                return Task.CompletedTask;
            }

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _loop = Task.Run(() => RunAsync(token), CancellationToken.None);
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken ct)
    {
        Task? loop;
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
            loop = _loop;
            _cts?.Cancel();
        }

        if (loop is not null)
        {
            try
            {
                await loop.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
            }
        }

        _cts?.Dispose();
        _channel.Writer.TryComplete();
    }

    public ValueTask DisposeAsync() => new(StopAsync(CancellationToken.None));

    public Task SetSubscriptionsAsync(IReadOnlyCollection<Instrument> instruments, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            var wanted = instruments.Select(i => i.Symbol).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _subscribed.RemoveWhere(s => !wanted.Contains(s));

            foreach (var instrument in instruments)
            {
                if (!_subscribed.Add(instrument.Symbol))
                {
                    continue;
                }

                if (!IsSupported(instrument.Symbol))
                {
                    Emit(new SymbolUnsupported(instrument.Symbol, "Not supported by demo data"));
                    continue;
                }

                var state = GetOrCreateState(instrument.Symbol, instrument.Name);
                if (_state == ConnectionState.Connected)
                {
                    Emit(ToEvent(instrument.Symbol, state, now));
                }
            }
        }

        return Task.CompletedTask;
    }

    public Task<QuoteResult> GetSnapshotAsync(Instrument instrument, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_state == ConnectionState.AuthFailed)
            {
                return Task.FromResult(QuoteResult.Failed("API key invalid"));
            }

            if (_state == ConnectionState.RateLimited)
            {
                return Task.FromResult(QuoteResult.Failed("Rate limited"));
            }

            if (!IsSupported(instrument.Symbol))
            {
                return Task.FromResult(QuoteResult.NotSupported("Not supported by demo data"));
            }

            var state = GetOrCreateState(instrument.Symbol, instrument.Name);
            return Task.FromResult(QuoteResult.Ok(ToEvent(instrument.Symbol, state, _time.GetUtcNow())));
        }
    }

    public Task<SearchResult> SearchAsync(string query, CancellationToken ct)
    {
        var q = (query ?? string.Empty).Trim();
        if (q.Length == 0)
        {
            return Task.FromResult(SearchResult.Empty);
        }

        var hits = MockCatalog.Entries
            .Select(e => e.Hit)
            .Where(h => h.Kind != InstrumentKind.Index)
            .Where(h => h.Symbol.StartsWith(q, StringComparison.OrdinalIgnoreCase)
                        || h.Description.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(h => string.Equals(h.Symbol, q, StringComparison.OrdinalIgnoreCase))
            .ThenBy(h => h.Symbol, StringComparer.Ordinal)
            .Take(10)
            .ToList();
        return Task.FromResult(new SearchResult(hits));
    }

    public Task<MarketSession?> GetMarketSessionAsync(CancellationToken ct) => Task.FromResult<MarketSession?>(null);

    /// <summary>
    /// DEMO history: a random path (Brownian bridge) from the previous close to the current demo price over the last
    /// <see cref="MockProviderOptions.HistoryMinutes"/> minutes. Only ever shown together with the DEMO badge.
    /// </summary>
    public Task<IReadOnlyList<PricePoint>> GetIntradayAsync(Instrument instrument, CancellationToken ct)
    {
        lock (_gate)
        {
            if (!IsSupported(instrument.Symbol))
            {
                return Task.FromResult<IReadOnlyList<PricePoint>>([]);
            }

            var state = GetOrCreateState(instrument.Symbol, instrument.Name);
            var n = _options.HistoryMinutes;
            var now = _time.GetUtcNow();
            var start = (double)state.PreviousClose;
            var end = (double)state.Price;
            var walk = new double[n + 1];
#pragma warning disable CA5394 // demo data
            for (var i = 1; i <= n; i++)
            {
                walk[i] = walk[i - 1] + ((_random.NextDouble() - 0.5) * start * 0.004);
            }
#pragma warning restore CA5394
            var points = new List<PricePoint>(n + 1);
            for (var i = 0; i <= n; i++)
            {
                var t = (double)i / n;
                var bridge = walk[i] - (t * walk[n]);
                var price = Math.Max(0.01, start + ((end - start) * t) + bridge);
                points.Add(new PricePoint(now.AddMinutes(i - n), Math.Round((decimal)price, 2), DemoVolume(1_000_000)));
            }

            return Task.FromResult<IReadOnlyList<PricePoint>>(points);
        }
    }

    /// <summary>DEMO bar volume around <paramref name="scale"/> (call under the provider lock: Random is not thread-safe).</summary>
#pragma warning disable CA5394 // demo data
    private long DemoVolume(int scale) => (long)(scale * (0.3 + _random.NextDouble()));
#pragma warning restore CA5394

    /// <summary>DEMO multi-day history: a random walk that ends at the current demo price.</summary>
    public Task<IReadOnlyList<PricePoint>?> GetHistoryAsync(Instrument instrument, ChartRange range, CancellationToken ct)
    {
        var (count, step, volatility) = range switch
        {
            ChartRange.Week => (7 * 24 * 4, TimeSpan.FromMinutes(15), 0.003),
            ChartRange.Month => (31, TimeSpan.FromDays(1), 0.025),
            ChartRange.ThreeMonths => (92, TimeSpan.FromDays(1), 0.025),
            ChartRange.Year => (365, TimeSpan.FromDays(1), 0.025),
            ChartRange.TwoYears => (365 * 2, TimeSpan.FromDays(1), 0.025),
            ChartRange.All => (365 * 8, TimeSpan.FromDays(1), 0.025),
            _ => (0, TimeSpan.Zero, 0.0),
        };
        if (count == 0)
        {
            return Task.FromResult<IReadOnlyList<PricePoint>?>(null);
        }

        lock (_gate)
        {
            if (!IsSupported(instrument.Symbol))
            {
                return Task.FromResult<IReadOnlyList<PricePoint>?>([]);
            }

            var state = GetOrCreateState(instrument.Symbol, instrument.Name);
            var now = _time.GetUtcNow();
            var price = (double)state.Price;
            var points = new PricePoint[count];
#pragma warning disable CA5394 // demo data
            for (var i = count - 1; i >= 0; i--)
            {
                points[i] = new PricePoint(now - (step * (count - 1 - i)), Math.Round((decimal)Math.Max(0.01, price), 2),
                    DemoVolume(step >= TimeSpan.FromDays(1) ? 50_000_000 : 3_000_000));
                price /= 1 + ((_random.NextDouble() - 0.49) * 2 * volatility);
            }
#pragma warning restore CA5394
            return Task.FromResult<IReadOnlyList<PricePoint>?>(points);
        }
    }

    /// <summary>Simulates a dropped connection that recovers after <paramref name="downtime"/> using backoff.</summary>
    public async Task SimulateOutageAsync(TimeSpan downtime, CancellationToken ct)
    {
        var started = _time.GetUtcNow();
        while (true)
        {
            var delay = _reconnect.NextDelay();
            var remaining = downtime - (_time.GetUtcNow() - started);
            if (remaining < delay)
            {
                delay = remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
            }

            SetState(ConnectionState.Reconnecting, "Connection lost (demo)", _time.GetUtcNow() + delay);
            await Task.Delay(delay, _time, ct).ConfigureAwait(false);
            if (_time.GetUtcNow() - started >= downtime)
            {
                break;
            }
        }

        _reconnect.Reset();
        lock (_gate)
        {
            if (_state is ConnectionState.AuthFailed)
            {
                return;
            }
        }

        SetState(ConnectionState.Connected);
        EmitAllSubscribed(_time.GetUtcNow());
    }

    public void SimulateRateLimit(TimeSpan duration)
    {
        var until = _time.GetUtcNow() + duration;
        lock (_gate)
        {
            _rateLimitedUntil = until;
        }

        SetState(ConnectionState.RateLimited, "Rate limited (demo)", until);
    }

    public void SimulateAuthFailure() => SetState(ConnectionState.AuthFailed, "API key invalid (demo)");

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(_options.ConnectDelay, _time, ct).ConfigureAwait(false);
            if (_options.Scenario.Kind == MockScenarioKind.Auth)
            {
                SimulateAuthFailure();
                return;
            }

            SetState(ConnectionState.Connected);
            var start = _time.GetUtcNow();
            var lastOutage = start;
            var rateLimitFired = false;
            EmitAllSubscribed(start);

            using var timer = new PeriodicTimer(_options.TickInterval, _time);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                var now = _time.GetUtcNow();
                if (_options.Scenario.Kind == MockScenarioKind.Disconnect && now - lastOutage >= _options.DisconnectEvery)
                {
                    await SimulateOutageAsync(_options.OutageDuration, ct).ConfigureAwait(false);
                    lastOutage = _time.GetUtcNow();
                    continue;
                }

                if (_options.Scenario.Kind == MockScenarioKind.RateLimit && !rateLimitFired && now - start >= _options.RateLimitAfter)
                {
                    rateLimitFired = true;
                    SimulateRateLimit(_options.RateLimitDuration);
                }

                Tick(now);
            }
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031 // provider must never crash the app (contract C1)
        catch (Exception ex)
#pragma warning restore CA1031
        {
            SetState(ConnectionState.Disconnected, ex.GetType().Name);
        }
    }

    private void Tick(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_state == ConnectionState.RateLimited && now >= _rateLimitedUntil)
            {
                SetStateLocked(ConnectionState.Connected, null, null);
            }

            if (_state != ConnectionState.Connected)
            {
                return;
            }

            if (_options.Scenario.Kind == MockScenarioKind.Stall && _ticks >= _options.StallAfterTicks)
            {
                return;
            }

            _ticks++;
            foreach (var symbol in _subscribed)
            {
                if (!IsSupported(symbol))
                {
                    continue;
                }

                var state = GetOrCreateState(symbol, null);
                state.Step(_random);
                Emit(ToEvent(symbol, state, now));
            }
        }
    }

    private void EmitAllSubscribed(DateTimeOffset now)
    {
        lock (_gate)
        {
            foreach (var symbol in _subscribed)
            {
                if (IsSupported(symbol))
                {
                    Emit(ToEvent(symbol, GetOrCreateState(symbol, null), now));
                }
                else
                {
                    Emit(new SymbolUnsupported(symbol, "Not supported by demo data"));
                }
            }
        }
    }

    private void SetState(ConnectionState state, string? reason = null, DateTimeOffset? retryAt = null)
    {
        lock (_gate)
        {
            SetStateLocked(state, reason, retryAt);
        }
    }

    private void SetStateLocked(ConnectionState state, string? reason, DateTimeOffset? retryAt)
    {
        if (_state == ConnectionState.AuthFailed && state != ConnectionState.AuthFailed)
        {
            return; // no automatic recovery from auth failure (contract C6)
        }

        _state = state;
        Emit(new ConnectionChanged(state, reason, retryAt));
    }

    private bool IsSupported(string symbol) =>
        !IsScenarioUnsupported(symbol)
        && (!DefaultInstruments.IsIndex(symbol) || Capabilities.SupportedIndexSymbols.Contains(symbol));

    private bool IsScenarioUnsupported(string symbol) =>
        _options.Scenario.Kind == MockScenarioKind.Unsupported
        && string.Equals(_options.Scenario.Symbol, symbol, StringComparison.OrdinalIgnoreCase);

    private SymbolState GetOrCreateState(string symbol, string? name)
    {
        if (!_states.TryGetValue(symbol, out var state))
        {
            var entry = MockCatalog.Find(symbol);
            var basePrice = entry?.BasePrice ?? (20m + (StableHash(symbol) % 280));
            var isIndex = entry?.Hit.Kind == InstrumentKind.Index || DefaultInstruments.IsIndex(symbol);
            state = new SymbolState(basePrice, isIndex ? 0.0006 : 0.0015, name ?? entry?.Hit.Description, _random, hasVolume: !isIndex);
            _states[symbol] = state;
        }

        return state;
    }

    private void Emit(MarketDataEvent e) => _channel.Writer.TryWrite(e);

    private static QuoteUpdated ToEvent(string symbol, SymbolState state, DateTimeOffset now) =>
        new(symbol.ToUpperInvariant(), state.Price, state.PreviousClose, state.Volume, now, now, state.Name);

    private static uint StableHash(string s)
    {
        uint hash = 2166136261;
        foreach (var c in s.ToUpperInvariant())
        {
            hash = (hash ^ c) * 16777619;
        }

        return hash;
    }

    private sealed class SymbolState
    {
        private readonly double _volatility;

        private readonly bool _hasVolume;

        public SymbolState(decimal basePrice, double volatility, string? name, Random random, bool hasVolume)
        {
            _volatility = volatility;
            _hasVolume = hasVolume;
            Name = name;
            PreviousClose = basePrice;
#pragma warning disable CA5394 // demo data
            Price = Math.Round(basePrice * (decimal)(1 + ((random.NextDouble() - 0.5) * 0.04)), 2);
            Volume = hasVolume ? random.Next(100_000, 2_000_000) : null;
#pragma warning restore CA5394
        }

        public string? Name { get; }
        public decimal PreviousClose { get; }
        public decimal Price { get; private set; }
        public long? Volume { get; private set; }

        public void Step(Random random)
        {
#pragma warning disable CA5394 // demo data
            var u1 = 1.0 - random.NextDouble();
            var u2 = random.NextDouble();
            var gauss = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
            var next = Math.Round(Price * (decimal)(1 + (gauss * _volatility)), 2);
            Price = next > 0.01m ? next : 0.01m;
            if (_hasVolume)
            {
                Volume += random.Next(0, 5_000);
            }
#pragma warning restore CA5394
        }
    }
}
