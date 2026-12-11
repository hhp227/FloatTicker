using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockFloat.Data.Networking;
using StockFloat.Data.Providers.Toss.Dtos;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Models;
using StockFloat.Domain.Services;

namespace StockFloat.Data.Providers.Toss;

public sealed record TossOptions
{
    public Uri RestBase { get; init; } = new("https://openapi.tossinvest.com/");

    /// <summary>
    /// How often all watched prices are fetched (one request for up to 200 symbols; the prices group allows 15/s).
    /// </summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Daily bars (for the previous close) are refetched this often per symbol.</summary>
    public TimeSpan DailyRefreshInterval { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>Gap between REST calls (~14/s overall, under the per-group limits).</summary>
    public TimeSpan MinRequestSpacing { get; init; } = TimeSpan.FromMilliseconds(70);

    /// <summary>Most minute-bar pages (200 bars each) fetched for one intraday chart.</summary>
    public int MaxIntradayPages { get; init; } = 5;

    /// <summary>Most minute-bar pages fetched for the 1-week detail chart (downsampled to 5-minute points).</summary>
    public int MaxWeekPages { get; init; } = 25;

    /// <summary>Most daily-bar pages (200 days each) fetched for the "all" detail chart.</summary>
    public int MaxAllPages { get; init; } = 40;

    /// <summary>Extra gap between history pages so long fetches do not starve the 1-second price poll.</summary>
    public TimeSpan HistoryPageSpacing { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>How many rate-limit waits one history fetch may sit out before giving up with what it has.</summary>
    public int HistoryRateLimitRetries { get; init; } = 8;

    public TimeSpan LoopTick { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Multiplier for reconnect backoff delays; tests use a small value.</summary>
    public double ReconnectTimeScale { get; init; } = 1.0;
}

/// <summary>
/// 토스증권 Open API provider. US and Korean stocks/ETFs are fetched together from <c>GET /api/v1/prices</c> every
/// second; the previous close comes from daily candles; intraday charts from 1-minute candles. Toss offers no US
/// index quotes (only KOSPI/KOSDAQ and KR bond yields), so IXIC/NDX/SOX/SPX/DJI are reported unsupported rather than
/// replaced by ETF prices. Nothing outside this folder knows about Toss.
/// </summary>
public sealed class TossMarketDataProvider : IMarketDataProvider, IReconnectable, IIntradayHistorySource, IPriceHistorySource
{
    public const string ProviderId = "toss";

    /// <summary>Most symbols per <c>/prices</c> request.</summary>
    public const int MaxSymbolsPerRequest = 200;

    private const string BadKeyFormat = "Key format: CLIENTID:CLIENTSECRET";
    private const string NotOnToss = "Not available on Toss Securities";

    /// <summary>
    /// A US business day on Toss runs from 20:00 New York (day market) to the next after-market close, so a daily bar
    /// (stamped at New York midnight) becomes "the previous close" 20 h after its stamp. KRX bars: at the next midnight.
    /// </summary>
    private static readonly TimeSpan UsDayRollover = TimeSpan.FromHours(20);
    private static readonly TimeSpan KrDayRollover = TimeSpan.FromHours(24);

    private readonly TossRestClient? _rest;
    private readonly TossOptions _options;
    private readonly TimeProvider _time;
    private readonly MarketSessionCalculator _session;
    private readonly ReconnectPolicy _backoff;
    private readonly ILogger _logger;
    private readonly Channel<MarketDataEvent> _channel = Channel.CreateBounded<MarketDataEvent>(
        new BoundedChannelOptions(1024) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    private readonly Lock _gate = new();
    private readonly List<Instrument> _wanted = [];
    private readonly HashSet<string> _reportedUnsupported = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DailyBars> _daily = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Display names from <c>/stocks</c>, fetched once per symbol; null when Toss has none (not retried).</summary>
    private readonly ConcurrentDictionary<string, string?> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (decimal Price, DateTimeOffset? Time, decimal? PreviousClose, string? Name)> _lastEmitted =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _cts = new();
    private Task? _pollLoop;
    private DateTimeOffset _nextPollAt = DateTimeOffset.MinValue;
    private bool _pollRequested;
    private ConnectionState _state = ConnectionState.Loading;
    private volatile bool _authFailed;
    private bool _stopped;

    /// <param name="apiKey">Stored secret in the form <c>CLIENTID:CLIENTSECRET</c>.</param>
    public TossMarketDataProvider(
        string apiKey,
        HttpClient http,
        TimeProvider? time = null,
        TossOptions? options = null,
        ILoggerFactory? loggerFactory = null)
    {
        _options = options ?? new TossOptions();
        _time = time ?? TimeProvider.System;
        _session = new MarketSessionCalculator(_time);
        _backoff = new ReconnectPolicy(timeScale: _options.ReconnectTimeScale);
        loggerFactory ??= NullLoggerFactory.Instance;
        _logger = loggerFactory.CreateLogger<TossMarketDataProvider>();

        if (TossCredentials.TryParse(apiKey, out var credentials))
        {
            _rest = new TossRestClient(http, credentials, _time, _options.RestBase, _options.MinRequestSpacing,
                loggerFactory.CreateLogger<TossRestClient>());
        }
        else
        {
            _logger.LogWarning("Toss key is not in the CLIENTID:CLIENTSECRET format");
            _authFailed = true;
        }

        Capabilities = new ProviderCapabilities(
            ProviderId,
            "토스증권",
            IsMock: false,
            IsRealTime: true, // live prices, polled every second
            SupportsStreaming: false,
            SupportsVolume: false,
            SupportsMarketStatus: false, // the service falls back to its US calendar
            SupportedIndexSymbols: new HashSet<string>(StringComparer.OrdinalIgnoreCase));
    }

    public ProviderCapabilities Capabilities { get; }

    public ChannelReader<MarketDataEvent> Events => _channel.Reader;

    public Task StartAsync(CancellationToken ct)
    {
        if (_rest is null)
        {
            _channel.Writer.TryWrite(new ConnectionChanged(ConnectionState.AuthFailed, BadKeyFormat));
            return Task.CompletedTask;
        }

        lock (_gate)
        {
            if (_stopped || _pollLoop is not null)
            {
                return Task.CompletedTask;
            }

            var token = _cts.Token;
            _pollLoop = Task.Run(() => PollLoopAsync(token), CancellationToken.None);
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
            loop = _pollLoop;
        }

        await _cts.CancelAsync().ConfigureAwait(false);
        if (loop is not null)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        // _cts/_rest are not disposed: late service calls must not hit disposed objects (C1).
        _channel.Writer.TryComplete();
    }

    public ValueTask DisposeAsync() => new(StopAsync(CancellationToken.None));

    public Task SetSubscriptionsAsync(IReadOnlyCollection<Instrument> instruments, CancellationToken ct)
    {
        var unsupported = new List<Instrument>();
        lock (_gate)
        {
            _wanted.Clear();
            _wanted.AddRange(instruments.DistinctBy(i => i.Symbol, StringComparer.OrdinalIgnoreCase));
            var symbols = _wanted.Select(i => i.Symbol).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _reportedUnsupported.IntersectWith(symbols);
            foreach (var key in _lastEmitted.Keys.Where(k => !symbols.Contains(k)).ToList())
            {
                _lastEmitted.Remove(key);
            }

            foreach (var instrument in _wanted.Where(i => i.Kind == InstrumentKind.Index))
            {
                if (_reportedUnsupported.Add(instrument.Symbol))
                {
                    unsupported.Add(instrument);
                }
            }

            _pollRequested = true; // fetch new symbols on the next tick, not after the interval
        }

        foreach (var instrument in unsupported)
        {
            Emit(new SymbolUnsupported(instrument.Symbol, NotOnToss));
        }

        return Task.CompletedTask;
    }

    public async Task<QuoteResult> GetSnapshotAsync(Instrument instrument, CancellationToken ct)
    {
        if (instrument.Kind == InstrumentKind.Index)
        {
            return QuoteResult.NotSupported(NotOnToss);
        }

        if (_authFailed || _rest is null)
        {
            return QuoteResult.Failed(_rest is null ? BadKeyFormat : "API key invalid");
        }

        var result = await _rest.GetPricesAsync([instrument.Symbol], ct).ConfigureAwait(false);
        if (!HandleFailure(result))
        {
            return QuoteResult.Failed(result.Reason ?? "Error");
        }

        var price = result.Value!.FirstOrDefault(p => string.Equals(p.Symbol, instrument.Symbol, StringComparison.OrdinalIgnoreCase));
        if (price?.LastPrice is not > 0m)
        {
            return QuoteResult.NotSupported(NotOnToss);
        }

        await RefreshDailyAsync(instrument.Symbol, force: false, ct).ConfigureAwait(false);
        return QuoteResult.Ok(ToQuote(instrument.Symbol, price));
    }

    /// <summary>Validates an exact ticker or KR code (Toss has no free-text search) and returns its name.</summary>
    public async Task<SearchResult> SearchAsync(string query, CancellationToken ct)
    {
        if (_authFailed || _rest is null || !Instrument.TryNormalizeSymbol(query, out var symbol))
        {
            return SearchResult.Empty;
        }

        var result = await _rest.GetStocksAsync([symbol], ct).ConfigureAwait(false);
        if (!HandleFailure(result))
        {
            return SearchResult.Failed(result.Reason ?? "Error");
        }

        var info = result.Value!.FirstOrDefault(s => string.Equals(s.Symbol, symbol, StringComparison.OrdinalIgnoreCase));
        if (info is null || string.Equals(info.Status, "DELISTED", StringComparison.OrdinalIgnoreCase))
        {
            return SearchResult.Empty;
        }

        var name = string.IsNullOrWhiteSpace(info.Name) ? info.EnglishName ?? symbol : info.Name;
        var description = string.IsNullOrWhiteSpace(info.Market) ? name : name + " · " + info.Market;
        var kind = string.Equals(info.SecurityType, "ETF", StringComparison.OrdinalIgnoreCase) ? InstrumentKind.Etf : InstrumentKind.Stock;
        return new SearchResult([new SearchHit(symbol, description, kind)]);
    }

    public Task<MarketSession?> GetMarketSessionAsync(CancellationToken ct) => Task.FromResult<MarketSession?>(null);

    public void ReconnectNow()
    {
        lock (_gate)
        {
            _backoff.Reset();
            _pollRequested = true;
        }
    }

    /// <summary>Minute bars of the current trading day (as <see cref="PriceHistory"/> defines it), oldest first.</summary>
    public async Task<IReadOnlyList<PricePoint>> GetIntradayAsync(Instrument instrument, CancellationToken ct)
    {
        if (instrument.Kind == InstrumentKind.Index || _authFailed || _rest is null)
        {
            return [];
        }

        var history = new PriceHistory(_session.ToMarketTime);
        var points = new List<PricePoint>();
        DateOnly? day = null;
        DateTimeOffset? before = null;
        var retries = 0;
        for (var page = 0; page < _options.MaxIntradayPages; page++)
        {
            var result = await _rest.GetCandlesAsync(instrument.Symbol, "1m", 200, before, ct).ConfigureAwait(false);
            if (result.Failure == RestFailure.RateLimited && retries < _options.HistoryRateLimitRetries)
            {
                // Startup fetches every row's day at once and often hits the limit: sit out the pause and retry the
                // same page. Giving up here left the row without a chart until the next snapshot refresh (5 min when closed).
                retries++;
                page--;
                var wait = (result.RetryAt ?? _time.GetUtcNow() + TossRestClient.DefaultRateLimitPause) - _time.GetUtcNow();
                await Task.Delay(Clamp(wait, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(5)), _time, ct).ConfigureAwait(false);
                continue;
            }

            if (!HandleFailure(result))
            {
                return []; // a partial day would never be refetched (history then has points); try again next refresh
            }

            var reachedPreviousDay = false;
            foreach (var bar in result.Value!.Candles ?? [])
            {
                if (bar.Timestamp is not { } time || bar.Close is not > 0m)
                {
                    continue;
                }

                day ??= history.TradingDayOf(time);
                if (history.TradingDayOf(time) != day)
                {
                    reachedPreviousDay = true;
                    break;
                }

                points.Add(new PricePoint(time, bar.Close.Value, VolumeOf(bar), Positive(bar.Open), Positive(bar.High), Positive(bar.Low)));
            }

            before = result.Value.NextBefore;
            if (reachedPreviousDay || before is null)
            {
                break;
            }
        }

        return points.OrderBy(p => p.Time).DistinctBy(p => p.Time).ToList();
    }

    public Task<IReadOnlyList<PricePoint>?> GetHistoryAsync(Instrument instrument, ChartRange range, CancellationToken ct) =>
        GetHistoryAsync(instrument, range, null, ct);

    /// <summary>
    /// The week view needs ~25 pages of minute bars (one at a time: each page names the next), so it reports the
    /// downsampled series after every page; the chart shows the latest days at once and grows to the left.
    /// </summary>
    public async Task<IReadOnlyList<PricePoint>?> GetHistoryAsync(
        Instrument instrument, ChartRange range, Action<IReadOnlyList<PricePoint>>? onPartial, CancellationToken ct)
    {
        if (instrument.Kind == InstrumentKind.Index)
        {
            return null;
        }

        if (_authFailed || _rest is null)
        {
            return [];
        }

        var now = _time.GetUtcNow();
        switch (range)
        {
            case ChartRange.Week:
                var bucket = TimeSpan.FromMinutes(5);
                var minutes = await FetchCandlesAsync(instrument.Symbol, "1m", _options.MaxWeekPages, now.AddDays(-7), ct,
                    onPartial is null ? null : soFar => onPartial(Downsample(soFar, bucket))).ConfigureAwait(false);
                return Downsample(minutes, bucket);
            case ChartRange.Month:
                return await FetchCandlesAsync(instrument.Symbol, "1d", 1, now.AddMonths(-1), ct).ConfigureAwait(false);
            case ChartRange.ThreeMonths:
                return await FetchCandlesAsync(instrument.Symbol, "1d", 1, now.AddMonths(-3), ct).ConfigureAwait(false);
            case ChartRange.Year:
                return await FetchCandlesAsync(instrument.Symbol, "1d", 3, now.AddYears(-1), ct).ConfigureAwait(false);
            case ChartRange.TwoYears:
                return await FetchCandlesAsync(instrument.Symbol, "1d", 4, now.AddYears(-2), ct).ConfigureAwait(false);
            case ChartRange.All:
                return await FetchCandlesAsync(instrument.Symbol, "1d", _options.MaxAllPages, null, ct).ConfigureAwait(false);
            default:
                return null; // hour/day come from the live intraday history
        }
    }

    /// <summary>Pages back through candles (newest first) until <paramref name="since"/> or the page limit.</summary>
    private async Task<IReadOnlyList<PricePoint>> FetchCandlesAsync(
        string symbol, string interval, int maxPages, DateTimeOffset? since, CancellationToken ct,
        Action<IReadOnlyList<PricePoint>>? onPage = null)
    {
        var points = new List<PricePoint>();
        DateTimeOffset? before = null;
        var retries = 0;
        var page = 0;
        while (page < maxPages)
        {
            if (page > 0 && _options.HistoryPageSpacing > TimeSpan.Zero)
            {
                await Task.Delay(_options.HistoryPageSpacing, _time, ct).ConfigureAwait(false);
            }

            var result = await _rest!.GetCandlesAsync(symbol, interval, 200, before, ct).ConfigureAwait(false);
            if (result.Failure == RestFailure.RateLimited && retries < _options.HistoryRateLimitRetries)
            {
                // Sit out the pause and retry the same page instead of returning a truncated chart.
                retries++;
                var wait = (result.RetryAt ?? _time.GetUtcNow() + TossRestClient.DefaultRateLimitPause) - _time.GetUtcNow();
                await Task.Delay(Clamp(wait, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(5)), _time, ct).ConfigureAwait(false);
                continue;
            }

            if (!HandleFailure(result))
            {
                _logger.LogWarning("Toss {Interval} history for {Symbol} stopped at page {Page} ({Failure}); {Count} points kept",
                    interval, symbol, page, result.Failure, points.Count);
                break; // keep what was fetched so far
            }

            page++;

            var reachedStart = false;
            foreach (var bar in result.Value!.Candles ?? [])
            {
                if (bar.Timestamp is not { } time || bar.Close is not > 0m)
                {
                    continue;
                }

                if (since is { } s && time < s)
                {
                    reachedStart = true;
                    break;
                }

                points.Add(new PricePoint(time, bar.Close.Value, VolumeOf(bar), Positive(bar.Open), Positive(bar.High), Positive(bar.Low)));
            }

            before = result.Value.NextBefore;
            if (reachedStart || before is null)
            {
                break;
            }

            if (onPage is not null && points.Count > 0)
            {
                onPage(points.OrderBy(p => p.Time).DistinctBy(p => p.Time).ToList());
            }
        }

        return points.OrderBy(p => p.Time).DistinctBy(p => p.Time).ToList();
    }

    private static decimal? Positive(decimal? value) => value is > 0m ? value : null;

    private static TimeSpan Clamp(TimeSpan value, TimeSpan min, TimeSpan max) =>
        value < min ? min : value > max ? max : value;

    /// <summary>Keeps the last price in each bucket (volume summed) so a week of minute bars stays light to draw.</summary>
    private static List<PricePoint> Downsample(IReadOnlyList<PricePoint> points, TimeSpan bucket)
    {
        var size = (long)bucket.TotalSeconds;
        return points
            .GroupBy(p => p.Time.ToUnixTimeSeconds() / size)
            .Select(g => g.Last() with { Volume = g.Any(p => p.Volume is not null) ? g.Sum(p => p.Volume ?? 0) : null })
            .ToList();
    }

    private static long? VolumeOf(TossCandle bar) =>
        bar.Volume is { } v && v >= 0m && v <= long.MaxValue ? (long)decimal.Truncate(v) : null;

    private async Task PollLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(_options.LoopTick, _time, ct).ConfigureAwait(false);
                if (_authFailed)
                {
                    continue;
                }

                List<string> symbols;
                lock (_gate)
                {
                    if (!_pollRequested && _time.GetUtcNow() < _nextPollAt)
                    {
                        continue;
                    }

                    _pollRequested = false;
                    symbols = _wanted.Where(i => i.Kind != InstrumentKind.Index).Select(i => i.Symbol).ToList();
                }

                var next = await PollOnceAsync(symbols, ct).ConfigureAwait(false);
                lock (_gate)
                {
                    _nextPollAt = next; // a subscription change during the poll still triggers the next tick
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031 // background work must never crash the app (FR-022)
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Toss polling stopped");
        }
    }

    /// <returns>When the next poll should run.</returns>
    private async Task<DateTimeOffset> PollOnceAsync(List<string> symbols, CancellationToken ct)
    {
        if (symbols.Count == 0)
        {
            // Nothing to fetch: just confirm the credentials work so the status bar can say "connected".
            var auth = await _rest!.AuthenticateAsync(ct).ConfigureAwait(false);
            return AfterPoll(auth);
        }

        foreach (var symbol in symbols)
        {
            if (!_daily.TryGetValue(symbol, out var bars) || _time.GetUtcNow() - bars.FetchedAt >= _options.DailyRefreshInterval)
            {
                await RefreshDailyAsync(symbol, force: true, ct).ConfigureAwait(false);
            }
        }

        await RefreshNamesAsync(symbols, ct).ConfigureAwait(false);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        RestResult<List<TossPrice>>? last = null;
        foreach (var chunk in symbols.Chunk(MaxSymbolsPerRequest))
        {
            last = await _rest!.GetPricesAsync(chunk, ct).ConfigureAwait(false);
            if (!last.Succeeded)
            {
                return AfterPoll(last);
            }

            foreach (var price in last.Value!)
            {
                if (price.Symbol is not { } symbol || price.LastPrice is not > 0m || !chunk.Contains(symbol, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                var wanted = chunk.First(s => string.Equals(s, symbol, StringComparison.OrdinalIgnoreCase));
                seen.Add(wanted);
                var quote = ToQuote(wanted, price);
                bool changed;
                lock (_gate)
                {
                    var key = (quote.Price, quote.MarketTime, quote.PreviousClose, quote.Name);
                    changed = !_lastEmitted.TryGetValue(wanted, out var previous) || previous != key;
                    _lastEmitted[wanted] = key;
                }

                if (changed)
                {
                    Emit(quote);
                }
            }
        }

        var missing = new List<string>();
        lock (_gate)
        {
            foreach (var symbol in symbols.Where(s => !seen.Contains(s)))
            {
                if (_wanted.Any(i => string.Equals(i.Symbol, symbol, StringComparison.OrdinalIgnoreCase))
                    && _reportedUnsupported.Add(symbol))
                {
                    missing.Add(symbol);
                }
            }
        }

        foreach (var symbol in missing)
        {
            Emit(new SymbolUnsupported(symbol, NotOnToss));
        }

        return AfterPoll(last!);
    }

    private DateTimeOffset AfterPoll<T>(RestResult<T> result)
        where T : class
    {
        var now = _time.GetUtcNow();
        if (HandleFailure(result))
        {
            _backoff.Reset();
            return now + _options.PollInterval;
        }

        switch (result.Failure)
        {
            case RestFailure.RateLimited:
                return result.RetryAt ?? now + TossRestClient.DefaultRateLimitPause;
            case RestFailure.AuthFailed:
                return DateTimeOffset.MaxValue;
            default:
                SetState(ConnectionState.Reconnecting, result.Reason);
                return now + _backoff.NextDelay();
        }
    }

    private async Task RefreshDailyAsync(string symbol, bool force, CancellationToken ct)
    {
        if (!force && _daily.TryGetValue(symbol, out var cached)
            && _time.GetUtcNow() - cached.FetchedAt < _options.DailyRefreshInterval)
        {
            return;
        }

        var result = await _rest!.GetCandlesAsync(symbol, "1d", 5, null, ct).ConfigureAwait(false);
        if (result.Succeeded)
        {
            var bars = (result.Value!.Candles ?? [])
                .Where(c => c.Timestamp is not null && c.Close is > 0m)
                .Select(c => new DailyBar(c.Timestamp!.Value, c.Close!.Value,
                    string.Equals(c.Currency, "KRW", StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(b => b.Day)
                .ToList();
            _daily[symbol] = new DailyBars(bars, _time.GetUtcNow());
        }
        else if (result.Reason == "stock-not-found")
        {
            _daily[symbol] = new DailyBars([], _time.GetUtcNow()); // don't retry every second
        }
    }

    private QuoteUpdated ToQuote(string symbol, TossPrice price)
    {
        var now = _time.GetUtcNow();
        return new QuoteUpdated(symbol, price.LastPrice!.Value, PreviousCloseAt(symbol, price.Timestamp ?? now),
            Volume: null, price.Timestamp, now, _names.GetValueOrDefault(symbol), Currency: price.Currency);
    }

    /// <summary>Looks up names for symbols not seen before (one request per 200). Failures are retried on a later poll.</summary>
    private async Task RefreshNamesAsync(List<string> symbols, CancellationToken ct)
    {
        var unknown = symbols.Where(s => !_names.ContainsKey(s)).ToList();
        foreach (var chunk in unknown.Chunk(MaxSymbolsPerRequest))
        {
            var result = await _rest!.GetStocksAsync(chunk, ct).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                return; // the price request reports the failure; names are best-effort
            }

            foreach (var symbol in chunk)
            {
                var info = result.Value!.FirstOrDefault(i => string.Equals(i.Symbol, symbol, StringComparison.OrdinalIgnoreCase));
                _names[symbol] = DisplayName(info);
            }
        }
    }

    /// <summary>The Korean name, or the English one when the Korean "name" is missing or just the ticker (e.g. SOXL).</summary>
    private static string? DisplayName(TossStockInfo? info)
    {
        if (info is null)
        {
            return null;
        }

        var name = info.Name?.Trim();
        var english = info.EnglishName?.Trim();
        var nameIsTicker = string.Equals(name, info.Symbol?.Trim(), StringComparison.OrdinalIgnoreCase);
        return !string.IsNullOrEmpty(name) && !nameIsTicker ? name
            : !string.IsNullOrEmpty(english) ? english
            : string.IsNullOrEmpty(name) ? null : name;
    }

    /// <summary>Close of the latest daily bar whose business day had ended by <paramref name="asOf"/>.</summary>
    private decimal? PreviousCloseAt(string symbol, DateTimeOffset asOf)
    {
        if (!_daily.TryGetValue(symbol, out var daily))
        {
            return null;
        }

        foreach (var bar in daily.Bars)
        {
            if (bar.Day + (bar.IsKorean ? KrDayRollover : UsDayRollover) <= asOf)
            {
                return bar.Close;
            }
        }

        return null;
    }

    /// <returns>true when the call succeeded.</returns>
    private bool HandleFailure<T>(RestResult<T> result)
        where T : class
    {
        switch (result.Failure)
        {
            case RestFailure.None:
                SetState(ConnectionState.Connected);
                return result.Value is not null;
            case RestFailure.RateLimited:
                SetState(ConnectionState.RateLimited, "Rate limited", result.RetryAt);
                return false;
            case RestFailure.AuthFailed:
                Emit(new ConnectionChanged(ConnectionState.AuthFailed, result.Reason ?? "API key invalid"));
                return false;
            default:
                return false;
        }
    }

    private void SetState(ConnectionState state, string? reason = null, DateTimeOffset? retryAt = null)
    {
        lock (_gate)
        {
            if (_state == state)
            {
                return;
            }

            _state = state;
        }

        Emit(new ConnectionChanged(state, reason, retryAt));
    }

    private void Emit(MarketDataEvent e)
    {
        if (e is ConnectionChanged { State: ConnectionState.AuthFailed })
        {
            if (_authFailed)
            {
                return; // already reported
            }

            _authFailed = true;
        }
        else if (_authFailed && e is ConnectionChanged or QuoteUpdated)
        {
            return; // no automatic recovery from bad credentials (contract C6)
        }

        _channel.Writer.TryWrite(e);
    }

    private sealed record DailyBar(DateTimeOffset Day, decimal Close, bool IsKorean);

    private sealed record DailyBars(IReadOnlyList<DailyBar> Bars, DateTimeOffset FetchedAt);
}
