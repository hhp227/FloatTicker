using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockFloat.Data.Logging;
using StockFloat.Data.Networking;
using StockFloat.Data.Providers.Toss.Dtos;

namespace StockFloat.Data.Providers.Toss;

/// <summary>
/// Toss Securities Open API REST client. Handles the OAuth2 client-credentials token (one active token per client —
/// issuing a new one revokes the old, so it is only reissued near expiry or when rejected), request spacing, and maps
/// Toss errors onto <see cref="RestFailure"/>. Never throws except on caller cancellation (C1).
/// </summary>
public sealed class TossRestClient : IDisposable
{
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Used when a 429 carries no Retry-After.</summary>
    public static readonly TimeSpan DefaultRateLimitPause = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan TokenRefreshMargin = TimeSpan.FromMinutes(10);

    private readonly HttpClient _http;
    private readonly TossCredentials _credentials;
    private readonly TimeProvider _time;
    private readonly Uri _baseUri;
    private readonly TimeSpan _minSpacing;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private (string Value, DateTimeOffset ExpiresAt)? _token;
    private DateTimeOffset _lastSend = DateTimeOffset.MinValue;
    private DateTimeOffset? _pausedUntil;

    public TossRestClient(
        HttpClient http,
        TossCredentials credentials,
        TimeProvider time,
        Uri baseUri,
        TimeSpan minRequestSpacing,
        ILogger? logger = null)
    {
        _http = http;
        _credentials = credentials;
        _time = time;
        _baseUri = baseUri;
        _minSpacing = minRequestSpacing;
        _logger = logger ?? NullLogger.Instance;
        SecretRedactor.RegisterSecret(credentials.ClientId);
        SecretRedactor.RegisterSecret(credentials.ClientSecret);
    }

    public void Dispose()
    {
        _tokenLock.Dispose();
        _sendLock.Dispose();
    }

    public DateTimeOffset? PausedUntil => _pausedUntil is { } until && _time.GetUtcNow() < until ? until : null;

    /// <summary>Makes sure a valid access token exists (issuing one only when needed).</summary>
    public Task<RestResult<string>> AuthenticateAsync(CancellationToken ct) => GetTokenAsync(forceNew: false, ct);

    /// <summary>Current prices for up to 200 symbols (US tickers and KR 6-character codes mixed).</summary>
    public async Task<RestResult<List<TossPrice>>> GetPricesAsync(IEnumerable<string> symbols, CancellationToken ct)
    {
        var result = await GetAsync("api/v1/prices?symbols=" + JoinSymbols(symbols),
            TossJsonContext.Default.TossResponseListTossPrice, ct).ConfigureAwait(false);
        return Unwrap(result);
    }

    public async Task<RestResult<List<TossStockInfo>>> GetStocksAsync(IEnumerable<string> symbols, CancellationToken ct)
    {
        var result = await GetAsync("api/v1/stocks?symbols=" + JoinSymbols(symbols),
            TossJsonContext.Default.TossResponseListTossStockInfo, ct).ConfigureAwait(false);
        return Unwrap(result);
    }

    /// <param name="interval"><c>1m</c> or <c>1d</c>.</param>
    /// <param name="count">1–200.</param>
    /// <param name="before">Paging cursor (inclusive); null for the newest bars.</param>
    public async Task<RestResult<TossCandlePage>> GetCandlesAsync(
        string symbol, string interval, int count, DateTimeOffset? before, CancellationToken ct)
    {
        var url = "api/v1/candles?symbol=" + Uri.EscapeDataString(symbol)
                  + "&interval=" + Uri.EscapeDataString(interval)
                  + "&count=" + count.ToString(CultureInfo.InvariantCulture);
        if (before is { } b)
        {
            url += "&before=" + Uri.EscapeDataString(b.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture));
        }

        var result = await GetAsync(url, TossJsonContext.Default.TossResponseTossCandlePage, ct).ConfigureAwait(false);
        return Unwrap(result);
    }

    private static string JoinSymbols(IEnumerable<string> symbols) =>
        string.Join(',', symbols.Select(Uri.EscapeDataString));

    private static RestResult<T> Unwrap<T>(RestResult<TossResponse<T>> result)
        where T : class =>
        !result.Succeeded
            ? new(null, result.Failure, result.Reason, result.RetryAt)
            : result.Value!.Result is { } value
                ? new(value)
                : new(null, RestFailure.Error, "Empty response");

    private const string TokenRejected = "Token rejected";

    private async Task<RestResult<T>> GetAsync<T>(string relative, JsonTypeInfo<T> type, CancellationToken ct)
        where T : class
    {
        // One retry with a fresh token when Toss says the current one is expired/revoked.
        for (var attempt = 0; ; attempt++)
        {
            var token = await GetTokenAsync(forceNew: attempt > 0, ct).ConfigureAwait(false);
            if (!token.Succeeded)
            {
                return new(null, token.Failure, token.Reason, token.RetryAt);
            }

            var result = await SendAsync(() =>
            {
                var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_baseUri, relative));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Value!);
                return request;
            }, type, ct).ConfigureAwait(false);

            if (result.Failure == RestFailure.AuthFailed && result.Reason == TokenRejected && attempt == 0)
            {
                continue;
            }

            return result.Reason == TokenRejected ? result with { Reason = "API key invalid" } : result;
        }
    }

    private async Task<RestResult<string>> GetTokenAsync(bool forceNew, CancellationToken ct)
    {
        await _tokenLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = _time.GetUtcNow();
            if (!forceNew && _token is { } current && current.ExpiresAt - TokenRefreshMargin > now)
            {
                return new(current.Value);
            }

            _token = null;
            var result = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, new Uri(_baseUri, "oauth2/token"))
            {
                Content = new FormUrlEncodedContent(
                [
                    new("grant_type", "client_credentials"),
                    new("client_id", _credentials.ClientId),
                    new("client_secret", _credentials.ClientSecret),
                ]),
            }, TossJsonContext.Default.TossTokenResponse, ct).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                // A refused token request means the client id/secret (or the allowed IP list) are wrong.
                return new(null, result.Failure, result.Reason == TokenRejected ? "API key invalid" : result.Reason, result.RetryAt);
            }

            var dto = result.Value!;
            if (string.IsNullOrWhiteSpace(dto.AccessToken))
            {
                return new(null, RestFailure.Error, "No access token");
            }

            var expires = now + TimeSpan.FromSeconds(dto.ExpiresInSeconds is > 0 ? dto.ExpiresInSeconds.Value : 86_400);
            SecretRedactor.RegisterSecret(dto.AccessToken);
            _token = (dto.AccessToken, expires);
            _logger.LogInformation("Toss access token issued (expires {ExpiresAt:u})", expires);
            return new(dto.AccessToken);
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private async Task<RestResult<T>> SendAsync<T>(Func<HttpRequestMessage> createRequest, JsonTypeInfo<T> type, CancellationToken ct)
        where T : class
    {
        if (PausedUntil is { } paused)
        {
            return new(null, RestFailure.RateLimited, "Rate limited", paused);
        }

        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var wait = _lastSend + _minSpacing - _time.GetUtcNow();
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, _time, ct).ConfigureAwait(false);
            }

            _lastSend = _time.GetUtcNow();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(RequestTimeout);
            using var request = createRequest();
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return Classify<T>(response, text);
            }

            var dto = text.Length > 0 ? JsonSerializer.Deserialize(text, type) : null;
            return dto is null ? new(null, RestFailure.Error, "Empty response") : new(dto);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new(null, RestFailure.Error, "Request timed out");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogInformation("Toss request failed: {Error}", SecretRedactor.Redact(ex.Message));
            return new(null, RestFailure.Error, "Network error");
        }
        catch (JsonException)
        {
            return new(null, RestFailure.Error, "Invalid response");
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private RestResult<T> Classify<T>(HttpResponseMessage response, string body)
        where T : class
    {
        var status = response.StatusCode;
        var code = ReadErrorCode(body);

        if (status == HttpStatusCode.TooManyRequests)
        {
            var pause = response.Headers.RetryAfter switch
            {
                { Delta: { } delta } => delta,
                { Date: { } date } => date - _time.GetUtcNow(),
                _ => DefaultRateLimitPause,
            };
            if (pause <= TimeSpan.Zero)
            {
                pause = DefaultRateLimitPause;
            }

            var until = _time.GetUtcNow() + pause;
            _pausedUntil = until;
            _logger.LogWarning("Toss rate limit ({Code}); pausing until {RetryAt:u}", code ?? "-", until);
            return new(null, RestFailure.RateLimited, "Rate limited", until);
        }

        switch (code)
        {
            case "invalid-token" or "expired-token" or "token-revoked":
                return new(null, RestFailure.AuthFailed, TokenRejected);
            case "ip-not-allowed" or "access_denied":
                _logger.LogWarning("Toss refused this PC's IP address ({Code})", code);
                return new(null, RestFailure.AuthFailed, "IP address not allowed");
        }

        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            _logger.LogWarning("Toss rejected the credentials ({Status} {Code})", (int)status, code ?? "-");
            return new(null, RestFailure.AuthFailed, "API key invalid");
        }

        if (status == HttpStatusCode.NotFound && code == "stock-not-found")
        {
            return new(null, RestFailure.Error, "stock-not-found");
        }

        _logger.LogInformation("Toss HTTP {Status} ({Code})", (int)status, code ?? "-");
        return new(null, RestFailure.Error, "HTTP " + ((int)status).ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Reads the error code from either the API envelope or the OAuth error shape.</summary>
    private static string? ReadErrorCode(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("error", out var error))
            {
                return null;
            }

            return error.ValueKind switch
            {
                JsonValueKind.String => error.GetString(),
                JsonValueKind.Object when error.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String => c.GetString(),
                _ => null,
            };
        }
        catch (JsonException)
        {
            return null; // non-JSON (or compressed) error page; the status code decides
        }
    }
}
