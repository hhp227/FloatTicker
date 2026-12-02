using System.Collections.Concurrent;
using System.Globalization;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockFloat.Data.Networking;
using StockFloat.Data.Providers.Kis.Dtos;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Models;
using StockFloat.Domain.Services;

namespace StockFloat.Data.Providers.Kis;

public sealed record KisOptions
{
    public Uri RestBase { get; init; } = new("https://openapi.koreainvestment.com:9443/");

    public KisStreamOptions Stream { get; init; } = new();

    /// <summary>Overseas indices have no realtime WebSocket TR, so they are polled over REST.</summary>
    public TimeSpan IndexPollInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Index polling outside the regular session (values barely change).</summary>
    public TimeSpan ClosedIndexPollInterval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Gap between REST calls (~14/s, under KIS's per-second limit for real accounts).</summary>
    public TimeSpan MinRequestSpacing { get; init; } = TimeSpan.FromMilliseconds(70);

    /// <summary>Retry delay for exchange lookups that failed for transient reasons.</summary>
    public TimeSpan ResolveRetryInterval { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan LoopTick { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>KIS paper-trading (모의투자) servers. Needs a paper-trading app key.</summary>
    public static KisOptions Paper { get; } = new()
    {
        RestBase = new("https://openapivts.koreainvestment.com:29443/"),
        Stream = new KisStreamOptions { Endpoint = new("ws://ops.koreainvestment.com:31000/tryitout") },
    };
}

/// <summary>
/// 한국투자증권 KIS Developers provider. US stocks/ETFs stream over WebSocket (HDFSCNT0, 0-minute delay for US);
/// overseas indices IXIC/NDX/SOX/SPX are polled over REST (해외지수분봉조회), since KIS has no realtime overseas index
/// TR. DJI is not offered by KIS and is reported unsupported. Nothing outside this folder knows about KIS.
/// </summary>
public sealed class KisMarketDataProvider : IMarketDataProvider, IReconnectable, IIntradayHistorySource
{
    public const string ProviderId = "kis";

    /// <summary>KIS exchange codes for US listings, in lookup order (NYSE Arca ETFs are under AMS).</summary>
    public static IReadOnlyList<string> UsExchanges { get; } = ["NAS", "NYS", "AMS"];

    private const string BadKeyFormat = "Key format: APPKEY:APPSECRET";

    private readonly KisRestClient? _rest;
    private readonly KisStreamClient? _stream;
    private readonly KisSymbolMapper _mapper = new();
    private readonly KisOptions _options;
    private readonly TimeProvider _time;
    private readonly MarketSessionCalculator _session;
    private readonly ILogger _logger;
    private readonly Channel<MarketDataEvent> _channel = Channel.CreateBounded<MarketDataEvent>(
        new BoundedChannelOptions(1024) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    private readonly Lock _gate = new();
    private readonly List<Instrument> _wanted = [];
    private readonly HashSet<string> _reportedUnsupported = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Symbol → exchange code, or null when the symbol is on none of the US exchanges.</summary>
    private readonly ConcurrentDictionary<string, string?> _exchanges = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _reconcileLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private Task? _pollLoop;
    private DateTimeOffset _lastIndexPoll = DateTimeOffset.MinValue;
    private DateTimeOffset? _reconcileRetryAt;
    private ConnectionState _lastRestState = ConnectionState.Connected;
    private volatile bool _authFailed;
    private bool _stopped;

    /// <param name="apiKey">Stored secret in the form <c>APPKEY:APPSECRET</c>.</param>
    public KisMarketDataProvider(
        string apiKey,
        HttpClient http,
        TimeProvider? time = null,
        KisOptions? options = null,
        IKisTokenCache? tokenCache = null,
        Func<IWebSocketConnection>? connectionFactory = null,
        ILoggerFactory? loggerFactory = null)
    {
        _options = options ?? new KisOptions();
        _time = time ?? TimeProvider.System;
        _session = new MarketSessionCalculator(_time);
        loggerFactory ??= NullLoggerFactory.Instance;
        _logger = loggerFactory.CreateLogger<KisMarketDataProvider>();

        if (KisCredentials.TryParse(apiKey, out var credentials))
        {
            _rest = new KisRestClient(http, credentials, tokenCache ?? new InMemoryKisTokenCache(), _time, _options.RestBase,
                _options.MinRequestSpacing, loggerFactory.CreateLogger<KisRestClient>());
            _stream = new KisStreamClient(_rest, connectionFactory ?? (() => new ClientWebSocketConnection()), _time, Emit,
                () => _session.Current is MarketSession.PreMarket or MarketSession.Regular or MarketSession.AfterHours,
                _options.Stream, loggerFactory.CreateLogger<KisStreamClient>());
        }
        else
        {
            _logger.LogWarning("KIS key is not in the APPKEY:APPSECRET format");
            _authFailed = true;
        }

        Capabilities = new ProviderCapabilities(
            ProviderId,
            "한국투자증권 KIS",
            IsMock: false,
            IsRealTime: true, // US trades are 0-minute delay; indices are polled every few seconds
            SupportsStreaming: true,
            SupportsVolume: true,
            SupportsMarketStatus: false, // no US session endpoint; the service falls back to its calendar
            SupportedIndexSymbols: KisSymbolMapper.IndexSymbols.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase));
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

        _stream!.Start();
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
        if (_stream is not null)
        {
            await _stream.DisposeAsync().ConfigureAwait(false);
        }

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

        // _cts/_rest are not disposed: late background or service calls must not hit disposed objects (C1).
        // Neither holds unmanaged resources (no timers / wait handles are created).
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
            _reportedUnsupported.IntersectWith(_wanted.Select(i => i.Symbol));
            foreach (var instrument in _wanted)
            {
                if (_mapper.ToProviderSymbol(instrument) is null && _reportedUnsupported.Add(instrument.Symbol))
                {
                    unsupported.Add(instrument);
                }
            }
        }

        foreach (var instrument in unsupported)
        {
            Emit(new SymbolUnsupported(instrument.Symbol, "Not available on KIS"));
        }

        // Exchange lookups are REST calls: never make the caller wait for them (C8).
        CancellationToken token;
        lock (_gate)
        {
            if (_stopped || _authFailed || _rest is null)
            {
                return Task.CompletedTask;
            }

            token = _cts.Token;
        }

        _ = Task.Run(() => ReconcileStreamAsync(token), CancellationToken.None);

        return Task.CompletedTask;
    }

    public async Task<QuoteResult> GetSnapshotAsync(Instrument instrument, CancellationToken ct)
    {
        var external = _mapper.ToProviderSymbol(instrument);
        if (external is null)
        {
            return QuoteResult.NotSupported("Not available on KIS");
        }

        if (_authFailed || _rest is null)
        {
            return QuoteResult.Failed(_rest is null ? BadKeyFormat : "API key invalid");
        }

        return instrument.Kind == InstrumentKind.Index
            ? await GetIndexSnapshotAsync(instrument, external, ct).ConfigureAwait(false)
            : await GetStockSnapshotAsync(instrument, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Validates a ticker (KIS has no free-text search for US listings): an index name, or an exact US symbol found
    /// on NASDAQ/NYSE/AMEX.
    /// </summary>
    public async Task<SearchResult> SearchAsync(string query, CancellationToken ct)
    {
        if (_authFailed || _rest is null || !Instrument.TryNormalizeSymbol(query, out var symbol))
        {
            return SearchResult.Empty;
        }

        if (KisSymbolMapper.IndexSymbols.ContainsKey(symbol))
        {
            return new SearchResult([new SearchHit(symbol, DefaultInstruments.FindIndex(symbol)?.Name ?? symbol, InstrumentKind.Index)]);
        }

        var (exchange, _, failure, reason) = await ResolveAsync(symbol, ct).ConfigureAwait(false);
        if (failure != RestFailure.None)
        {
            return SearchResult.Failed(reason ?? "Error");
        }

        return exchange is null
            ? SearchResult.Empty
            : new SearchResult([new SearchHit(symbol, symbol + " · " + ExchangeName(exchange), InstrumentKind.Stock)]);
    }

    public Task<MarketSession?> GetMarketSessionAsync(CancellationToken ct) => Task.FromResult<MarketSession?>(null);

    public void ReconnectNow() => _stream?.ReconnectNow();

    /// <summary>Today's minute bars for indices (stocks: none — charts then build from live ticks).</summary>
    public async Task<IReadOnlyList<PricePoint>> GetIntradayAsync(Instrument instrument, CancellationToken ct)
    {
        if (instrument.Kind != InstrumentKind.Index || _authFailed || _rest is null
            || _mapper.ToProviderSymbol(instrument) is not { } code)
        {
            return [];
        }

        var result = await _rest.GetIndexMinuteChartAsync(code, ct).ConfigureAwait(false);
        return HandleFailure(result.Failure, result.RetryAt) ? ToPricePoints(result.Value!.Bars) : [];
    }

    private async Task<QuoteResult> GetIndexSnapshotAsync(Instrument instrument, string code, CancellationToken ct)
    {
        var result = await _rest!.GetIndexMinuteChartAsync(code, ct).ConfigureAwait(false);
        if (!HandleFailure(result.Failure, result.RetryAt))
        {
            return QuoteResult.Failed(result.Reason ?? "Error");
        }

        var summary = result.Value!.Summary;
        if (KisNumber.PositiveOrNull(summary?.Price) is not { } price)
        {
            return QuoteResult.NotSupported("No data from KIS");
        }

        var bars = ToPricePoints(result.Value.Bars);
        return QuoteResult.Ok(new QuoteUpdated(instrument.Symbol, price, KisNumber.PositiveOrNull(summary!.PreviousClose),
            KisNumber.LongOrNull(summary.Volume), bars.Count > 0 ? bars[^1].Time : null, _time.GetUtcNow()));
    }

    private async Task<QuoteResult> GetStockSnapshotAsync(Instrument instrument, CancellationToken ct)
    {
        var (exchange, output, failure, reason) = await ResolveAsync(instrument.Symbol, ct).ConfigureAwait(false);
        if (failure != RestFailure.None)
        {
            return QuoteResult.Failed(reason ?? "Error");
        }

        if (exchange is null || KisNumber.PositiveOrNull(output?.Last) is not { } price)
        {
            return QuoteResult.NotSupported("Not listed on NASDAQ/NYSE/AMEX");
        }

        return QuoteResult.Ok(new QuoteUpdated(instrument.Symbol, price, KisNumber.PositiveOrNull(output!.PreviousClose),
            KisNumber.LongOrNull(output.Volume), null, _time.GetUtcNow()));
    }

    /// <summary>Finds the US exchange of <paramref name="symbol"/> (cached) and returns its current price output.</summary>
    private async Task<(string? Exchange, KisPriceOutput? Output, RestFailure Failure, string? Reason)> ResolveAsync(string symbol, CancellationToken ct)
    {
        IEnumerable<string> candidates = _exchanges.TryGetValue(symbol, out var known)
            ? known is null ? [] : [known]
            : UsExchanges;

        foreach (var exchange in candidates)
        {
            var result = await _rest!.GetPriceAsync(exchange, symbol, ct).ConfigureAwait(false);
            if (!HandleFailure(result.Failure, result.RetryAt))
            {
                return (null, null, result.Failure == RestFailure.None ? RestFailure.Error : result.Failure, result.Reason);
            }

            var output = result.Value!.Output;
            if (KisNumber.PositiveOrNull(output?.Last) is not null)
            {
                _exchanges[symbol] = exchange;
                return (exchange, output, RestFailure.None, null);
            }
        }

        if (known is null)
        {
            _exchanges[symbol] = null; // definitively not a US listing
        }

        return (null, null, RestFailure.None, null);
    }

    /// <summary>Resolves exchanges for the wanted stocks and hands the tr_keys to the stream.</summary>
    private async Task ReconcileStreamAsync(CancellationToken ct)
    {
        try
        {
            await _reconcileLock.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            List<Instrument> stocks;
            lock (_gate)
            {
                stocks = _wanted.Where(i => i.Kind != InstrumentKind.Index).ToList();
                _reconcileRetryAt = null;
            }

            var keys = new Dictionary<string, string>(StringComparer.Ordinal);
            var notListed = new List<string>();
            var retry = false;
            foreach (var stock in stocks)
            {
                if (_authFailed)
                {
                    return;
                }

                var (exchange, _, failure, _) = await ResolveAsync(stock.Symbol, ct).ConfigureAwait(false);
                if (failure != RestFailure.None)
                {
                    retry = true;
                    continue;
                }

                if (exchange is null)
                {
                    notListed.Add(stock.Symbol);
                    continue;
                }

                if (keys.Count >= _options.Stream.MaxSubscriptions)
                {
                    Emit(new SymbolError(stock.Symbol, "Realtime registration limit reached"));
                    continue;
                }

                keys[KisStreamClient.TrKey(exchange, stock.Symbol)] = stock.Symbol;
            }

            lock (_gate)
            {
                notListed.RemoveAll(s => !_reportedUnsupported.Add(s));
                if (retry)
                {
                    _reconcileRetryAt = _time.GetUtcNow() + _options.ResolveRetryInterval;
                }
            }

            foreach (var symbol in notListed)
            {
                Emit(new SymbolUnsupported(symbol, "Not listed on NASDAQ/NYSE/AMEX"));
            }

            await _stream!.SetKeysAsync(keys, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031 // background work must never crash the app (FR-022)
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogWarning(ex, "KIS subscription update failed");
        }
        finally
        {
            _reconcileLock.Release();
        }
    }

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

                var now = _time.GetUtcNow();
                bool reconcile;
                List<Instrument> indices;
                lock (_gate)
                {
                    reconcile = _reconcileRetryAt is { } at && now >= at;
                    indices = _wanted.Where(i => i.Kind == InstrumentKind.Index && _mapper.ToProviderSymbol(i) is not null).ToList();
                }

                if (reconcile)
                {
                    await ReconcileStreamAsync(ct).ConfigureAwait(false);
                }

                var interval = _session.GetSession(now) == MarketSession.Regular
                    ? _options.IndexPollInterval
                    : _options.ClosedIndexPollInterval;
                if (indices.Count == 0 || now - _lastIndexPoll < interval)
                {
                    continue;
                }

                _lastIndexPoll = now;
                foreach (var index in indices)
                {
                    var result = await GetSnapshotAsync(index, ct).ConfigureAwait(false);
                    if (result is { Kind: QuoteResultKind.Success, Value: { } quote })
                    {
                        Emit(quote);
                    }
                    else if (result.Kind == QuoteResultKind.Unsupported)
                    {
                        Emit(new SymbolUnsupported(index.Symbol, result.Reason ?? "Not supported"));
                    }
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
            _logger.LogError(ex, "KIS index polling stopped");
        }
    }

    /// <summary>
    /// Minute bars → points, oldest first. The bar date/time are read as exchange (New York) time; if that would put
    /// the latest bar in the future they are re-read as Korea time.
    /// </summary>
    private List<PricePoint> ToPricePoints(IReadOnlyList<KisIndexBar>? bars)
    {
        if (bars is null || bars.Count == 0)
        {
            return [];
        }

        var parsed = bars
            .Select(b => (Local: ParseLocal(b.Date, b.Time), Price: KisNumber.PositiveOrNull(b.Price)))
            .Where(b => b.Local is not null && b.Price is not null)
            .Select(b => (Local: b.Local!.Value, Price: b.Price!.Value))
            .ToList();
        if (parsed.Count == 0)
        {
            return [];
        }

        var latestDay = parsed.Max(b => b.Local.Date);
        var today = parsed.Where(b => b.Local.Date == latestDay).ToList();
        var now = _time.GetUtcNow();
        var zone = _session.Zone;
        Func<DateTime, DateTimeOffset> toInstant = zone is null
            ? local => new DateTimeOffset(local, TimeSpan.FromHours(9))
            : local => new DateTimeOffset(local, zone.GetUtcOffset(local));
        if (zone is not null && toInstant(today.Max(b => b.Local)) > now + TimeSpan.FromMinutes(5))
        {
            toInstant = local => new DateTimeOffset(local, TimeSpan.FromHours(9));
        }

        return today
            .Select(b => new PricePoint(toInstant(b.Local), b.Price))
            .OrderBy(p => p.Time)
            .DistinctBy(p => p.Time)
            .ToList();
    }

    private static DateTime? ParseLocal(string? date, string? time) =>
        DateTime.TryParseExact((date ?? string.Empty) + (time ?? string.Empty).PadLeft(6, '0'), "yyyyMMddHHmmss",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
            ? local
            : null;

    private static string ExchangeName(string code) => code switch
    {
        "NAS" => "NASDAQ",
        "NYS" => "NYSE",
        "AMS" => "AMEX",
        _ => code,
    };

    /// <returns>true when the call succeeded.</returns>
    private bool HandleFailure(RestFailure failure, DateTimeOffset? retryAt)
    {
        switch (failure)
        {
            case RestFailure.None:
                if (_lastRestState == ConnectionState.RateLimited)
                {
                    _lastRestState = ConnectionState.Connected;
                    Emit(new ConnectionChanged(ConnectionState.Connected));
                }

                return true;
            case RestFailure.RateLimited:
                if (_lastRestState != ConnectionState.RateLimited)
                {
                    _lastRestState = ConnectionState.RateLimited;
                    Emit(new ConnectionChanged(ConnectionState.RateLimited, "Rate limited", retryAt));
                }

                return false;
            case RestFailure.AuthFailed:
                if (!_authFailed)
                {
                    _stream?.Stop();
                    Emit(new ConnectionChanged(ConnectionState.AuthFailed, "API key invalid"));
                }

                return false;
            default:
                return false;
        }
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
}
