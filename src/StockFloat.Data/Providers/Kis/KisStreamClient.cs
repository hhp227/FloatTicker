using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockFloat.Data.Logging;
using StockFloat.Data.Networking;
using StockFloat.Data.Providers.Kis.Dtos;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Providers.Kis;

public sealed record KisStreamOptions
{
    public Uri Endpoint { get; init; } = new("ws://ops.koreainvestment.com:21000/tryitout");

    /// <summary>No message (data or PINGPONG) for this long while the market is open → reconnect.</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>KIS allows about 41 registrations per WebSocket session.</summary>
    public int MaxSubscriptions { get; init; } = 40;

    /// <summary>Approval keys are valid ~24 h; refresh well before that.</summary>
    public TimeSpan ApprovalKeyLifetime { get; init; } = TimeSpan.FromHours(12);

    public double ReconnectTimeScale { get; init; } = 1.0;
}

/// <summary>
/// KIS WebSocket for US trades ([실시간-007] 해외주식 실시간지연체결가, tr_id HDFSCNT0 — US is 0-minute delay).
/// tr_key = "D" + exchange (NAS/NYS/AMS) + symbol, e.g. "DNASAAPL". Data frames look like
/// <c>0|HDFSCNT0|001|RSYM^SYMB^...</c> (26 '^'-separated fields per record). Reconnects with backoff and
/// re-registers every key (C4); a rejected approval key stops the loop (C6).
/// </summary>
public sealed class KisStreamClient : IAsyncDisposable, IReconnectable
{
    public const string TradeTrId = "HDFSCNT0";
    internal const int FieldsPerRecord = 26;

    // HDFSCNT0 column indexes (RSYM, SYMB, ZDIV, TYMD, XYMD, XHMS, KYMD, KHMS, OPEN, HIGH, LOW, LAST, SIGN, DIFF, RATE,
    // PBID, PASK, VBID, VASK, EVOL, TVOL, ...).
    private const int RsymIndex = 0;
    private const int KymdIndex = 6;
    private const int KhmsIndex = 7;
    private const int LastIndex = 11;
    private const int TvolIndex = 20;

    private static readonly TimeSpan KoreaOffset = TimeSpan.FromHours(9);

    private readonly KisRestClient _rest;
    private readonly Func<IWebSocketConnection> _connectionFactory;
    private readonly TimeProvider _time;
    private readonly Action<MarketDataEvent> _emit;
    private readonly Func<bool> _isMarketOpen;
    private readonly KisStreamOptions _options;
    private readonly ILogger _logger;
    private readonly ReconnectPolicy _reconnect;
    private readonly Lock _gate = new();

    /// <summary>tr_key → internal symbol.</summary>
    private readonly Dictionary<string, string> _keys = new(StringComparer.Ordinal);
    private (string Key, DateTimeOffset IssuedAt)? _approval;
    private IWebSocketConnection? _connection;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _waitCts;
    private Task? _loop;

    public KisStreamClient(
        KisRestClient rest,
        Func<IWebSocketConnection> connectionFactory,
        TimeProvider time,
        Action<MarketDataEvent> emit,
        Func<bool> isMarketOpen,
        KisStreamOptions? options = null,
        ILogger? logger = null)
    {
        _rest = rest;
        _connectionFactory = connectionFactory;
        _time = time;
        _emit = emit;
        _isMarketOpen = isMarketOpen;
        _options = options ?? new KisStreamOptions();
        _logger = logger ?? NullLogger.Instance;
        _reconnect = new ReconnectPolicy(timeScale: _options.ReconnectTimeScale);
    }

    public bool IsStopped { get; private set; }

    public static string TrKey(string exchange, string symbol) => "D" + exchange + symbol;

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

    /// <summary>Replaces the registered keys (tr_key → internal symbol); sends register/unregister when connected.</summary>
    public async Task SetKeysAsync(IReadOnlyDictionary<string, string> keys, CancellationToken ct)
    {
        List<string> added;
        List<string> removed;
        IWebSocketConnection? connection;
        string? approval;
        lock (_gate)
        {
            removed = _keys.Keys.Where(k => !keys.ContainsKey(k)).ToList();
            added = keys.Keys.Where(k => !_keys.ContainsKey(k)).ToList();
            _keys.Clear();
            foreach (var (key, symbol) in keys)
            {
                _keys[key] = symbol;
            }

            connection = _connection;
            approval = _approval?.Key;
        }

        if (connection is null || approval is null)
        {
            return; // registered on connect
        }

        try
        {
            foreach (var key in removed)
            {
                await connection.SendAsync(Request(approval, "2", key), ct).ConfigureAwait(false);
            }

            foreach (var key in added)
            {
                await connection.SendAsync(Request(approval, "1", key), ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or InvalidOperationException or ObjectDisposedException)
        {
            _logger.LogInformation("KIS registration update deferred until reconnect: {Error}", ex.GetType().Name);
        }
    }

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
            var approval = await GetApprovalAsync(ct).ConfigureAwait(false);
            if (approval is null)
            {
                if (IsStopped || ct.IsCancellationRequested)
                {
                    break;
                }
            }
            else
            {
                await ConnectAndReceiveAsync(approval, ct).ConfigureAwait(false);
                if (IsStopped || ct.IsCancellationRequested)
                {
                    break;
                }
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

    /// <returns>The approval key, or null when it could not be obtained (auth failure stops the client).</returns>
    private async Task<string?> GetApprovalAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_approval is { } a && _time.GetUtcNow() - a.IssuedAt < _options.ApprovalKeyLifetime)
            {
                return a.Key;
            }
        }

        RestResult<string> result;
        try
        {
            result = await _rest.GetApprovalKeyAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        if (result.Succeeded)
        {
            lock (_gate)
            {
                _approval = (result.Value!, _time.GetUtcNow());
            }

            return result.Value;
        }

        if (result.Failure == RestFailure.AuthFailed)
        {
            _logger.LogWarning("KIS rejected the app key for the WebSocket approval key");
            IsStopped = true;
            _emit(new ConnectionChanged(ConnectionState.AuthFailed, "API key invalid"));
            return null;
        }

        _logger.LogInformation("KIS approval key request failed: {Reason}", result.Reason);
        return null;
    }

    private async Task ConnectAndReceiveAsync(string approval, CancellationToken ct)
    {
        var connection = _connectionFactory();
        try
        {
            await connection.ConnectAsync(_options.Endpoint, ct).ConfigureAwait(false);
            List<string> keys;
            lock (_gate)
            {
                _connection = connection;
                keys = [.. _keys.Keys];
            }

            foreach (var key in keys)
            {
                await connection.SendAsync(Request(approval, "1", key), ct).ConfigureAwait(false);
            }

            _reconnect.Reset();
            _emit(new ConnectionChanged(ConnectionState.Connected));
            await ReceiveAsync(connection, ct).ConfigureAwait(false);
            _logger.LogInformation("KIS stream closed; reconnecting");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // any network error leads to a reconnect, never a crash (FR-022)
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogInformation("KIS stream error: {Error}", ex.GetType().Name);
        }
        finally
        {
            lock (_gate)
            {
                _connection = null;
            }

            await connection.DisposeAsync().ConfigureAwait(false);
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
                if (Handle(text) is { } reply)
                {
                    await connection.SendAsync(reply, ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogInformation("KIS stream idle for {Timeout}; reconnecting", _options.IdleTimeout);
        }
    }

    private void ArmIdle(CancellationTokenSource idle) =>
        idle.CancelAfter(_isMarketOpen() ? _options.IdleTimeout : Timeout.InfiniteTimeSpan);

    /// <summary>Handles one frame. Returns text to send back (PINGPONG echo) or null.</summary>
    internal string? Handle(string text)
    {
        if (text.Length == 0)
        {
            return null;
        }

        if (text[0] is '0' or '1')
        {
            HandleData(text);
            return null;
        }

        KisStreamControl? control;
        try
        {
            control = JsonSerializer.Deserialize(text, KisJsonContext.Default.KisStreamControl);
        }
        catch (JsonException)
        {
            return null;
        }

        if (control?.Header?.TrId == "PINGPONG")
        {
            return text; // KIS expects the PINGPONG frame echoed back
        }

        if (control?.Body is { ReturnCode: not null and not "0" } body)
        {
            var message = SecretRedactor.Redact(body.Message);
            _logger.LogWarning("KIS registration for {Key} failed: {Code} {Message}", control.Header?.TrKey, body.MessageCode, message);
            if (message.Contains("approval", StringComparison.OrdinalIgnoreCase))
            {
                lock (_gate)
                {
                    _approval = null; // fetch a fresh key on the next reconnect
                }
            }

            string? symbol = null;
            lock (_gate)
            {
                if (control.Header?.TrKey is { } key)
                {
                    _keys.TryGetValue(key, out symbol);
                }
            }

            if (symbol is not null)
            {
                _emit(new SymbolError(symbol, "Realtime registration failed"));
            }
        }

        return null;
    }

    private void HandleData(string text)
    {
        // 0|HDFSCNT0|001|f0^f1^...  (encrypted frames start with '1'; HDFSCNT0 is never encrypted)
        var parts = text.Split('|', 4);
        if (parts.Length < 4 || parts[0] != "0" || parts[1] != TradeTrId)
        {
            return;
        }

        var fields = parts[3].Split('^');
        var now = _time.GetUtcNow();
        for (var offset = 0; offset + FieldsPerRecord <= fields.Length; offset += FieldsPerRecord)
        {
            string? symbol;
            lock (_gate)
            {
                _keys.TryGetValue(fields[offset + RsymIndex], out symbol);
            }

            if (symbol is null || KisNumber.PositiveOrNull(fields[offset + LastIndex]) is not { } price)
            {
                continue; // contract C2: never emit an unknown/zero price
            }

            _emit(new QuoteUpdated(symbol, price, null, KisNumber.LongOrNull(fields[offset + TvolIndex]),
                ParseKst(fields[offset + KymdIndex], fields[offset + KhmsIndex]), now));
        }
    }

    private static DateTimeOffset? ParseKst(string date, string time) =>
        DateTime.TryParseExact(date + time, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
            ? new DateTimeOffset(local, KoreaOffset)
            : null;

    private static string Request(string approval, string trType, string key) =>
        JsonSerializer.Serialize(
            new KisStreamRequest(new KisStreamRequestHeader(approval, "P", trType, "utf-8"),
                new KisStreamRequestBody(new KisStreamRequestInput(TradeTrId, key))),
            KisJsonContext.Default.KisStreamRequest);
}
