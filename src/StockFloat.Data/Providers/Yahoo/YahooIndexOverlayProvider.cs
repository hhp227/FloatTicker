using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Providers.Yahoo;

/// <summary>
/// Wraps the main provider and serves the US indices it does not support (IXIC/NDX/SOX/SPX/DJI) from Yahoo Finance.
/// Stocks, search, session and connection state stay with the main provider. Index quotes are tagged with their
/// source and marked delayed, since Yahoo does not say whether a value is real-time (constitution I). A failed Yahoo
/// request never produces a value: the row keeps its last value (then goes stale) or shows the error.
/// </summary>
public sealed class YahooIndexOverlayProvider : IMarketDataProvider, IReconnectable, IIntradayHistorySource, IPriceHistorySource
{
    private readonly IMarketDataProvider _inner;
    private readonly YahooIndexSource _yahoo;
    private readonly TimeProvider _time;
    private readonly TimeSpan _pollInterval;
    private readonly ILogger _logger;
    private readonly Channel<MarketDataEvent> _channel = Channel.CreateBounded<MarketDataEvent>(
        new BoundedChannelOptions(1024) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _gate = new();
    private readonly HashSet<string> _routed = new(StringComparer.OrdinalIgnoreCase);
    private Task? _pump;
    private Task? _poll;
    private volatile bool _pollNow;
    private bool _stopped;

    public YahooIndexOverlayProvider(IMarketDataProvider inner, YahooIndexSource yahoo, TimeProvider time,
        TimeSpan? pollInterval = null, ILogger? logger = null)
    {
        _inner = inner;
        _yahoo = yahoo;
        _time = time;
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(15);
        _logger = logger ?? NullLogger.Instance;
        var supported = new HashSet<string>(inner.Capabilities.SupportedIndexSymbols, StringComparer.OrdinalIgnoreCase);
        supported.UnionWith(YahooIndexSource.IndexSymbols.Keys);
        Capabilities = inner.Capabilities with { SupportedIndexSymbols = supported };
    }

    /// <summary>The main provider's capabilities, plus the indices served from Yahoo.</summary>
    public ProviderCapabilities Capabilities { get; }

    public ChannelReader<MarketDataEvent> Events => _channel.Reader;

    /// <summary>Yahoo is used only for indices the main provider cannot quote, and never alongside demo data.</summary>
    public static bool ShouldWrap(IMarketDataProvider provider) =>
        !provider.Capabilities.IsMock
        && YahooIndexSource.IndexSymbols.Keys.Any(s => !provider.Capabilities.SupportedIndexSymbols.Contains(s));

    public async Task StartAsync(CancellationToken ct)
    {
        await _inner.StartAsync(ct).ConfigureAwait(false);
        lock (_gate)
        {
            if (_stopped || _pump is not null)
            {
                return;
            }

            _pump = Task.Run(() => PumpAsync(_cts.Token), CancellationToken.None);
            _poll = Task.Run(() => PollLoopAsync(_cts.Token), CancellationToken.None);
        }
    }

    public async Task StopAsync(CancellationToken ct)
    {
        Task?[] loops;
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
            loops = [_pump, _poll];
        }

        await _cts.CancelAsync().ConfigureAwait(false);
        await _inner.StopAsync(ct).ConfigureAwait(false);
        foreach (var loop in loops.OfType<Task>())
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        _channel.Writer.TryComplete();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        await _inner.DisposeAsync().ConfigureAwait(false);
    }

    public Task SetSubscriptionsAsync(IReadOnlyCollection<Instrument> instruments, CancellationToken ct)
    {
        var forInner = new List<Instrument>();
        lock (_gate)
        {
            _routed.Clear();
            foreach (var instrument in instruments)
            {
                if (IsRouted(instrument))
                {
                    _routed.Add(instrument.Symbol);
                }
                else
                {
                    forInner.Add(instrument);
                }
            }

            _pollNow = true;
        }

        return _inner.SetSubscriptionsAsync(forInner, ct);
    }

    public async Task<QuoteResult> GetSnapshotAsync(Instrument instrument, CancellationToken ct)
    {
        if (!IsRouted(instrument))
        {
            return await _inner.GetSnapshotAsync(instrument, ct).ConfigureAwait(false);
        }

        var day = await _yahoo.GetDayAsync(instrument.Symbol, ct).ConfigureAwait(false);
        return day.Value is { } d ? QuoteResult.Ok(ToQuote(d)) : QuoteResult.Failed(day.Error ?? "Yahoo Finance error");
    }

    public Task<SearchResult> SearchAsync(string query, CancellationToken ct) => _inner.SearchAsync(query, ct);

    public Task<MarketSession?> GetMarketSessionAsync(CancellationToken ct) => _inner.GetMarketSessionAsync(ct);

    public void ReconnectNow()
    {
        (_inner as IReconnectable)?.ReconnectNow();
        _pollNow = true;
    }

    public async Task<IReadOnlyList<PricePoint>> GetIntradayAsync(Instrument instrument, CancellationToken ct)
    {
        if (IsRouted(instrument))
        {
            var day = await _yahoo.GetDayAsync(instrument.Symbol, ct).ConfigureAwait(false);
            return day.Value?.Intraday ?? [];
        }

        return _inner is IIntradayHistorySource source ? await source.GetIntradayAsync(instrument, ct).ConfigureAwait(false) : [];
    }

    public Task<IReadOnlyList<PricePoint>?> GetHistoryAsync(Instrument instrument, ChartRange range, CancellationToken ct) =>
        GetHistoryAsync(instrument, range, null, ct);

    public async Task<IReadOnlyList<PricePoint>?> GetHistoryAsync(
        Instrument instrument, ChartRange range, Action<IReadOnlyList<PricePoint>>? onPartial, CancellationToken ct)
    {
        if (IsRouted(instrument))
        {
            return await _yahoo.GetHistoryAsync(instrument.Symbol, range, ct).ConfigureAwait(false); // one request: no partials
        }

        return _inner is IPriceHistorySource source
            ? await source.GetHistoryAsync(instrument, range, onPartial, ct).ConfigureAwait(false)
            : null;
    }

    private bool IsRouted(Instrument instrument) =>
        instrument.Kind == InstrumentKind.Index
        && YahooIndexSource.Supports(instrument.Symbol)
        && !_inner.Capabilities.SupportedIndexSymbols.Contains(instrument.Symbol);

    private QuoteUpdated ToQuote(YahooIndexDay d) =>
        new(d.Symbol, d.Price, d.PreviousClose, d.Volume, d.MarketTime, _time.GetUtcNow(),
            Name: null, IsRealTime: false, Source: YahooIndexSource.SourceName);

    private async Task PumpAsync(CancellationToken ct)
    {
        await foreach (var e in _inner.Events.ReadAllAsync(ct).ConfigureAwait(false))
        {
            // The main provider must not overwrite Yahoo-served indices with "unsupported".
            if (e is SymbolUnsupported u && IsRoutedSymbol(u.Symbol))
            {
                continue;
            }

            _channel.Writer.TryWrite(e);
        }
    }

    private bool IsRoutedSymbol(string symbol)
    {
        lock (_gate)
        {
            return _routed.Contains(symbol);
        }
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        var next = DateTimeOffset.MinValue;
        while (!ct.IsCancellationRequested)
        {
            if (_pollNow || _time.GetUtcNow() >= next)
            {
                _pollNow = false;
                await PollOnceAsync(ct).ConfigureAwait(false);
                next = _time.GetUtcNow() + _pollInterval;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), _time, ct).ConfigureAwait(false);
        }
    }

    internal async Task PollOnceAsync(CancellationToken ct)
    {
        List<string> symbols;
        lock (_gate)
        {
            symbols = [.. _routed];
        }

        foreach (var symbol in symbols)
        {
            try
            {
                var day = await _yahoo.GetDayAsync(symbol, ct).ConfigureAwait(false);
                if (day.Value is not { } d)
                {
                    _channel.Writer.TryWrite(new SymbolError(symbol, day.Error ?? "Yahoo Finance error"));
                    if (day.RateLimited)
                    {
                        return;
                    }

                    continue;
                }

                // Sent every poll even when unchanged: a confirmed value must not turn stale. The service skips
                // UI work for quotes that did not visibly change (constitution III).
                _channel.Writer.TryWrite(ToQuote(d));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // a Yahoo problem must never break the main provider (FR-022)
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _logger.LogWarning(ex, "Yahoo index poll for {Symbol} failed", symbol);
            }
        }
    }
}
