using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockFloat.Data.Networking;
using StockFloat.Data.Providers.Finnhub.Dtos;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Providers.Finnhub;

public sealed record FinnhubStreamOptions
{
    public Uri Endpoint { get; init; } = new("wss://ws.finnhub.io");

    /// <summary>No message (trade or ping) for this long while the market is open → reconnect (research R6).</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public double ReconnectTimeScale { get; init; } = 1.0;
}

/// <summary>
/// Finnhub trade stream: connects, (re)subscribes, parses trades, reconnects with backoff and restores every
/// subscription (contract C4). Bad credentials stop the loop (C6). The connection URI carries the token and is
/// never logged (constitution V).
/// </summary>
public sealed class FinnhubStreamClient : IAsyncDisposable, IReconnectable
{
    private readonly string _apiKey;
    private readonly Func<IWebSocketConnection> _connectionFactory;
    private readonly TimeProvider _time;
    private readonly ISymbolMapper _mapper;
    private readonly Action<MarketDataEvent> _emit;
    private readonly Func<bool> _isMarketOpen;
    private readonly FinnhubStreamOptions _options;
    private readonly ILogger _logger;
    private readonly ReconnectPolicy _reconnect;
    private readonly Lock _gate = new();
    private readonly HashSet<string> _symbols = new(StringComparer.OrdinalIgnoreCase);
    private IWebSocketConnection? _connection;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _waitCts;
    private Task? _loop;

    public FinnhubStreamClient(
        string apiKey,
        Func<IWebSocketConnection> connectionFactory,
        TimeProvider time,
        ISymbolMapper mapper,
        Action<MarketDataEvent> emit,
        Func<bool> isMarketOpen,
        FinnhubStreamOptions? options = null,
        ILogger? logger = null)
    {
        _apiKey = apiKey;
        _connectionFactory = connectionFactory;
        _time = time;
        _mapper = mapper;
        _emit = emit;
        _isMarketOpen = isMarketOpen;
        _options = options ?? new FinnhubStreamOptions();
        _logger = logger ?? NullLogger.Instance;
        _reconnect = new ReconnectPolicy(timeScale: _options.ReconnectTimeScale);
    }

    public bool IsStopped { get; private set; }

    public void Start()
    {
        lock (_gate)
        {
            if (_loop is not null || IsStopped)
            {
                return;
            }

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _loop = Task.Run(() => RunAsync(token), CancellationToken.None);
        }
    }

    /// <summary>Replaces the provider-symbol set; sends (un)subscribe messages when connected.</summary>
    public async Task SetSymbolsAsync(IReadOnlyCollection<string> providerSymbols, CancellationToken ct)
    {
        List<string> added;
        List<string> removed;
        IWebSocketConnection? connection;
        lock (_gate)
        {
            var wanted = providerSymbols.ToHashSet(StringComparer.OrdinalIgnoreCase);
            removed = _symbols.Where(s => !wanted.Contains(s)).ToList();
            added = wanted.Where(s => !_symbols.Contains(s)).ToList();
            _symbols.Clear();
            _symbols.UnionWith(wanted);
            connection = _connection;
        }

        if (connection is null)
        {
            return; // subscribed on connect
        }

        try
        {
            foreach (var s in removed)
            {
                await connection.SendAsync(Message("unsubscribe", s), ct).ConfigureAwait(false);
            }

            foreach (var s in added)
            {
                await connection.SendAsync(Message("subscribe", s), ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or InvalidOperationException or ObjectDisposedException)
        {
            _logger.LogInformation("Subscription update deferred until reconnect: {Error}", ex.GetType().Name);
        }
    }

    /// <summary>Stops reconnecting (used after authentication failures).</summary>
    public void Stop()
    {
        lock (_gate)
        {
            IsStopped = true;
            _cts?.Cancel();
        }
    }

    public void ReconnectNow()
    {
        _reconnect.Reset();
        _waitCts?.Cancel();
    }

    public async ValueTask DisposeAsync()
    {
        Task? loop;
        lock (_gate)
        {
            IsStopped = true;
            _cts?.Cancel();
            loop = _loop;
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

        _cts?.Dispose();
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var connection = _connectionFactory();
            try
            {
                await connection.ConnectAsync(new Uri(_options.Endpoint, "?token=" + Uri.EscapeDataString(_apiKey)), ct).ConfigureAwait(false);
                List<string> symbols;
                lock (_gate)
                {
                    _connection = connection;
                    symbols = [.. _symbols];
                }

                foreach (var s in symbols)
                {
                    await connection.SendAsync(Message("subscribe", s), ct).ConfigureAwait(false);
                }

                _reconnect.Reset();
                _emit(new ConnectionChanged(ConnectionState.Connected));
                await ReceiveAsync(connection, ct).ConfigureAwait(false);
                _logger.LogInformation("Finnhub stream closed; reconnecting");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (WebSocketException ex) when (IsAuthFailure(ex))
            {
                _logger.LogWarning("Finnhub stream rejected the API key");
                _emit(new ConnectionChanged(ConnectionState.AuthFailed, "API key invalid"));
                IsStopped = true;
                break;
            }
#pragma warning disable CA1031 // any network error leads to a reconnect, never a crash (FR-022)
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _logger.LogInformation("Finnhub stream error: {Error}", ex.GetType().Name);
            }
            finally
            {
                lock (_gate)
                {
                    _connection = null;
                }

                await connection.DisposeAsync().ConfigureAwait(false);
            }

            if (ct.IsCancellationRequested)
            {
                break;
            }

            var delay = _reconnect.NextDelay();
            _emit(new ConnectionChanged(ConnectionState.Reconnecting, "Connection lost", _time.GetUtcNow() + delay));
            _waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                await Task.Delay(delay, _time, _waitCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // ReconnectNow()
            }
            catch (OperationCanceledException)
            {
                break;
            }
            finally
            {
                _waitCts.Dispose();
                _waitCts = null;
            }
        }
    }

    private async Task ReceiveAsync(IWebSocketConnection connection, CancellationToken ct)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ArmIdle(idle);
        try
        {
            await foreach (var text in connection.ReceiveAsync(idle.Token).ConfigureAwait(false))
            {
                ArmIdle(idle);
                Handle(text);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogInformation("Finnhub stream idle for {Timeout}; reconnecting", _options.IdleTimeout);
        }
    }

    private void ArmIdle(CancellationTokenSource idle)
    {
        // Only enforce liveness while the market is open; quiet nights are normal.
        if (_isMarketOpen())
        {
            idle.CancelAfter(_options.IdleTimeout);
        }
        else
        {
            idle.CancelAfter(Timeout.InfiniteTimeSpan);
        }
    }

    internal void Handle(string text)
    {
        StreamMessageDto? message;
        try
        {
            message = JsonSerializer.Deserialize(text, FinnhubJsonContext.Default.StreamMessageDto);
        }
        catch (JsonException)
        {
            return;
        }

        if (message?.Type == "error")
        {
            _logger.LogWarning("Finnhub stream error message: {Message}", message.Message);
            return;
        }

        if (message is not { Type: "trade", Data: { Count: > 0 } trades })
        {
            return; // ping or unknown
        }

        var now = _time.GetUtcNow();
        foreach (var latest in trades.Where(t => t.Price > 0m).GroupBy(t => t.Symbol).Select(g => g.MaxBy(t => t.Timestamp)!))
        {
            var symbol = _mapper.ToInternalSymbol(latest.Symbol);
            if (symbol is not null)
            {
                _emit(new QuoteUpdated(symbol, latest.Price, null, null, DateTimeOffset.FromUnixTimeMilliseconds(latest.Timestamp), now));
            }
        }
    }

    private static bool IsAuthFailure(WebSocketException ex) =>
        ex.Message.Contains("401", StringComparison.Ordinal) || ex.Message.Contains("403", StringComparison.Ordinal);

    private static string Message(string type, string symbol) =>
        "{\"type\":\"" + type + "\",\"symbol\":" + JsonSerializer.Serialize(symbol, FinnhubJsonContext.Default.String) + "}";
}
