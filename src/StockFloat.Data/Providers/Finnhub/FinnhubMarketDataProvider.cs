using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockFloat.Data.Networking;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Models;
using StockFloat.Domain.Services;

namespace StockFloat.Data.Providers.Finnhub;

public sealed record FinnhubOptions
{
    /// <summary>Whether trade-stream prices are labelled Live (verify per plan — tasks T072).</summary>
    public bool IsRealTime { get; init; } = true;

    public int RequestsPerMinute { get; init; } = 30;

    public FinnhubStreamOptions Stream { get; init; } = new();
}

/// <summary>
/// Finnhub provider (US7): trade WebSocket for live prices + REST for previous close, search and market status.
/// Registered in <see cref="ProviderRegistry"/>; nothing outside this folder knows about Finnhub.
/// </summary>
public sealed class FinnhubMarketDataProvider : IMarketDataProvider, IReconnectable
{
    public const string ProviderId = "finnhub";

    private static readonly HashSet<string> StockTypes = new(StringComparer.OrdinalIgnoreCase) { "Common Stock", "ADR", "ETP", "ETF", "REIT" };

    private readonly FinnhubRestClient _rest;
    private readonly FinnhubStreamClient _stream;
    private readonly FinnhubSymbolMapper _mapper = new();
    private readonly TimeProvider _time;
    private readonly MarketSessionCalculator _session;
    private readonly ILogger _logger;
    private readonly Channel<MarketDataEvent> _channel = Channel.CreateBounded<MarketDataEvent>(
        new BoundedChannelOptions(1024) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    private readonly Lock _gate = new();
    private readonly HashSet<string> _subscribed = new(StringComparer.OrdinalIgnoreCase);
    private ConnectionState _lastRestState = ConnectionState.Connected;
    private bool _authFailed;
    private bool _stopped;

    public FinnhubMarketDataProvider(
        string apiKey,
        HttpClient http,
        TimeProvider? time = null,
        FinnhubOptions? options = null,
        Func<IWebSocketConnection>? connectionFactory = null,
        ILoggerFactory? loggerFactory = null)
    {
        options ??= new FinnhubOptions();
        _time = time ?? TimeProvider.System;
        _session = new MarketSessionCalculator(_time);
        loggerFactory ??= NullLoggerFactory.Instance;
        _logger = loggerFactory.CreateLogger<FinnhubMarketDataProvider>();
        _rest = new FinnhubRestClient(http, apiKey, _time, new TokenBucketRateLimiter(_time, options.RequestsPerMinute),
            loggerFactory.CreateLogger<FinnhubRestClient>());
        _stream = new FinnhubStreamClient(apiKey, connectionFactory ?? (() => new ClientWebSocketConnection()), _time, _mapper, Emit,
            () => _session.Current is MarketSession.PreMarket or MarketSession.Regular or MarketSession.AfterHours,
            options.Stream, loggerFactory.CreateLogger<FinnhubStreamClient>());

        Capabilities = new ProviderCapabilities(
            ProviderId,
            "Finnhub",
            IsMock: false,
            IsRealTime: options.IsRealTime,
            SupportsStreaming: true,
            SupportsVolume: false, // trade messages carry per-trade size only; daily volume is not available
            SupportsMarketStatus: true,
            SupportedIndexSymbols: FinnhubSymbolMapper.IndexSymbols.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase));
    }

    public ProviderCapabilities Capabilities { get; }

    public ChannelReader<MarketDataEvent> Events => _channel.Reader;

    public Task StartAsync(CancellationToken ct)
    {
        _stream.Start();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
        }

        await _stream.DisposeAsync().ConfigureAwait(false);
        _channel.Writer.TryComplete();
    }

    public ValueTask DisposeAsync() => new(StopAsync(CancellationToken.None));

    public async Task SetSubscriptionsAsync(IReadOnlyCollection<Instrument> instruments, CancellationToken ct)
    {
        var providerSymbols = new List<string>();
        foreach (var instrument in instruments)
        {
            var external = _mapper.ToProviderSymbol(instrument);
            bool isNew;
            lock (_gate)
            {
                isNew = _subscribed.Add(instrument.Symbol);
            }

            if (external is null)
            {
                if (isNew)
                {
                    Emit(new SymbolUnsupported(instrument.Symbol, "Not available on Finnhub"));
                }

                continue;
            }

            providerSymbols.Add(external);
        }

        lock (_gate)
        {
            _subscribed.IntersectWith(instruments.Select(i => i.Symbol));
        }

        await _stream.SetSymbolsAsync(providerSymbols, ct).ConfigureAwait(false);
    }

    public async Task<QuoteResult> GetSnapshotAsync(Instrument instrument, CancellationToken ct)
    {
        var external = _mapper.ToProviderSymbol(instrument);
        if (external is null)
        {
            return QuoteResult.NotSupported("Not available on Finnhub");
        }

        if (_authFailed)
        {
            return QuoteResult.Failed("API key invalid");
        }

        var result = await _rest.GetQuoteAsync(external, ct).ConfigureAwait(false);
        if (!HandleFailure(result.Failure, result.RetryAt))
        {
            return QuoteResult.Failed(result.Reason ?? "Error");
        }

        var dto = result.Value!;
        if (dto.Current is not { } price || !PriceChangeCalculator.IsValidPrice(price))
        {
            return QuoteResult.NotSupported("No data from Finnhub");
        }

        var previousClose = dto.PreviousClose is > 0m ? dto.PreviousClose : null;
        var marketTime = dto.Timestamp is > 0 ? DateTimeOffset.FromUnixTimeSeconds(dto.Timestamp.Value) : (DateTimeOffset?)null;
        return QuoteResult.Ok(new QuoteUpdated(instrument.Symbol, price, previousClose, null, marketTime, _time.GetUtcNow()));
    }

    public async Task<SearchResult> SearchAsync(string query, CancellationToken ct)
    {
        var q = (query ?? string.Empty).Trim();
        if (q.Length == 0 || _authFailed)
        {
            return SearchResult.Empty;
        }

        var result = await _rest.SearchAsync(q, ct).ConfigureAwait(false);
        if (!HandleFailure(result.Failure, result.RetryAt))
        {
            return SearchResult.Failed(result.Reason ?? "Error");
        }

        var hits = (result.Value!.Result ?? [])
            .Where(r => r.Symbol is not null && IsUsListing(r.Symbol) && (r.Type is null || r.Type.Length == 0 || StockTypes.Contains(r.Type)))
            .Select(r => Instrument.TryNormalizeSymbol(r.Symbol, out var s)
                ? new SearchHit(s, r.Description ?? s, string.Equals(r.Type, "ETP", StringComparison.OrdinalIgnoreCase) ? InstrumentKind.Etf : InstrumentKind.Stock)
                : null)
            .Where(h => h is not null)
            .Select(h => h!)
            .DistinctBy(h => h.Symbol)
            .Take(15)
            .ToList();
        return new SearchResult(hits);
    }

    public async Task<MarketSession?> GetMarketSessionAsync(CancellationToken ct)
    {
        if (_authFailed)
        {
            return null;
        }

        var result = await _rest.GetMarketStatusAsync(ct).ConfigureAwait(false);
        if (!HandleFailure(result.Failure, result.RetryAt))
        {
            return null;
        }

        var status = result.Value!;
        return status.Session?.ToLowerInvariant() switch
        {
            "pre-market" => MarketSession.PreMarket,
            "regular" => MarketSession.Regular,
            "post-market" => MarketSession.AfterHours,
            _ when !status.IsOpen => MarketSession.Closed,
            _ => null,
        };
    }

    public void ReconnectNow() => _stream.ReconnectNow();

    /// <summary>"NVDA.MX" (foreign exchange suffix) is excluded; share classes like "BRK.B" are kept.</summary>
    private static bool IsUsListing(string symbol)
    {
        var dot = symbol.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 || symbol.Length - dot - 1 == 1;
    }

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
                    _authFailed = true;
                    _stream.Stop();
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
            _authFailed = true;
        }
        else if (_authFailed && e is ConnectionChanged or QuoteUpdated)
        {
            return; // no automatic recovery from bad credentials (contract C6)
        }

        _channel.Writer.TryWrite(e);
    }
}
