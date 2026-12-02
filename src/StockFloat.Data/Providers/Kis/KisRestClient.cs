using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockFloat.Data.Logging;
using StockFloat.Data.Networking;
using StockFloat.Data.Providers.Kis.Dtos;

namespace StockFloat.Data.Providers.Kis;

/// <summary>
/// KIS Developers REST client. Handles the access token (reuse → cache → issue), request spacing below the per-second
/// limit, and maps KIS error codes onto <see cref="RestFailure"/>. Never throws except on caller cancellation (C1).
/// Credentials and tokens are sent only in headers/bodies and registered with <see cref="SecretRedactor"/>.
/// </summary>
public sealed class KisRestClient : IDisposable
{
    public const string PriceTrId = "HHDFS00000300";
    public const string IndexMinuteChartTrId = "FHKST03030200";

    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>EGW00201 (too many requests per second) carries no Retry-After.</summary>
    public static readonly TimeSpan PerSecondLimitPause = TimeSpan.FromSeconds(1);

    /// <summary>EGW00133: token issuance is limited to once per minute.</summary>
    public static readonly TimeSpan TokenIssuePause = TimeSpan.FromSeconds(65);

    private static readonly TimeSpan TokenRefreshMargin = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan KoreaOffset = TimeSpan.FromHours(9);

    private readonly HttpClient _http;
    private readonly KisCredentials _credentials;
    private readonly IKisTokenCache _tokenCache;
    private readonly TimeProvider _time;
    private readonly Uri _baseUri;
    private readonly TimeSpan _minSpacing;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private KisAccessToken? _token;
    private DateTimeOffset _lastSend = DateTimeOffset.MinValue;
    private DateTimeOffset? _pausedUntil;

    public KisRestClient(
        HttpClient http,
        KisCredentials credentials,
        IKisTokenCache tokenCache,
        TimeProvider time,
        Uri baseUri,
        TimeSpan minRequestSpacing,
        ILogger? logger = null)
    {
        _http = http;
        _credentials = credentials;
        _tokenCache = tokenCache;
        _time = time;
        _baseUri = baseUri;
        _minSpacing = minRequestSpacing;
        _logger = logger ?? NullLogger.Instance;
        SecretRedactor.RegisterSecret(credentials.AppKey);
        SecretRedactor.RegisterSecret(credentials.AppSecret);
    }

    public void Dispose()
    {
        _tokenLock.Dispose();
        _sendLock.Dispose();
    }

    public DateTimeOffset? PausedUntil => _pausedUntil is { } until && _time.GetUtcNow() < until ? until : null;

    /// <summary>[해외주식] 현재체결가. <paramref name="exchange"/>: NAS | NYS | AMS.</summary>
    public Task<RestResult<KisPriceResponse>> GetPriceAsync(string exchange, string symbol, CancellationToken ct) =>
        GetAsync("uapi/overseas-price/v1/quotations/price?AUTH=&EXCD=" + Uri.EscapeDataString(exchange)
                 + "&SYMB=" + Uri.EscapeDataString(symbol),
            PriceTrId, KisJsonContext.Default.KisPriceResponse, ct);

    /// <summary>[해외주식] 해외지수분봉조회 for today's regular session (e.g. COMP, NDX, SOX, SPX).</summary>
    public Task<RestResult<KisIndexChartResponse>> GetIndexMinuteChartAsync(string indexCode, CancellationToken ct) =>
        GetAsync("uapi/overseas-price/v1/quotations/inquire-time-indexchartprice?FID_COND_MRKT_DIV_CODE=N&FID_INPUT_ISCD="
                 + Uri.EscapeDataString(indexCode) + "&FID_HOUR_CLS_CODE=0&FID_PW_DATA_INCU_YN=N",
            IndexMinuteChartTrId, KisJsonContext.Default.KisIndexChartResponse, ct);

    /// <summary>WebSocket approval key (POST /oauth2/Approval).</summary>
    public async Task<RestResult<string>> GetApprovalKeyAsync(CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new KisApprovalRequest("client_credentials", _credentials.AppKey, _credentials.AppSecret),
            KisJsonContext.Default.KisApprovalRequest);
        var result = await PostAsync("oauth2/Approval", body, KisJsonContext.Default.KisApprovalResponse, ct).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return new(null, result.Failure, result.Reason, result.RetryAt);
        }

        var key = result.Value!.ApprovalKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            return new(null, RestFailure.Error, "No approval key");
        }

        SecretRedactor.RegisterSecret(key);
        return new(key);
    }

    private async Task<RestResult<T>> GetAsync<T>(string relative, string trId, JsonTypeInfo<T> type, CancellationToken ct)
        where T : KisResponseBase
    {
        // One retry with a fresh token when KIS says the cached one is expired/invalid.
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
                request.Headers.TryAddWithoutValidation("authorization", "Bearer " + token.Value!.Value);
                request.Headers.TryAddWithoutValidation("appkey", _credentials.AppKey);
                request.Headers.TryAddWithoutValidation("appsecret", _credentials.AppSecret);
                request.Headers.TryAddWithoutValidation("tr_id", trId);
                request.Headers.TryAddWithoutValidation("custtype", "P");
                return request;
            }, type, ct).ConfigureAwait(false);

            if (result.Failure == RestFailure.AuthFailed && result.Reason == TokenRejected && attempt == 0)
            {
                _token = null;
                _tokenCache.Clear(_credentials.AppKey);
                continue;
            }

            return result.Reason == TokenRejected ? result with { Reason = "API key invalid" } : result;
        }
    }

    private const string TokenRejected = "Token rejected";

    private async Task<RestResult<KisAccessToken>> GetTokenAsync(bool forceNew, CancellationToken ct)
    {
        await _tokenLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = _time.GetUtcNow();
            if (!forceNew)
            {
                if (_token is { } current && current.ExpiresAt - TokenRefreshMargin > now)
                {
                    return new(current);
                }

                if (_tokenCache.Load(_credentials.AppKey) is { } cached && cached.ExpiresAt - TokenRefreshMargin > now)
                {
                    SecretRedactor.RegisterSecret(cached.Value);
                    _token = cached;
                    return new(cached);
                }
            }

            var body = JsonSerializer.Serialize(new KisTokenRequest("client_credentials", _credentials.AppKey, _credentials.AppSecret),
                KisJsonContext.Default.KisTokenRequest);
            var result = await PostAsync("oauth2/tokenP", body, KisJsonContext.Default.KisTokenResponse, ct).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                // A token request that is refused means the app key/secret are wrong.
                return new(null, result.Failure, result.Failure == RestFailure.AuthFailed ? "API key invalid" : result.Reason, result.RetryAt);
            }

            var dto = result.Value!;
            if (string.IsNullOrWhiteSpace(dto.AccessToken))
            {
                return new(null, RestFailure.Error, "No access token");
            }

            var expires = ParseKst(dto.ExpiresAtKst)
                          ?? now + TimeSpan.FromSeconds(dto.ExpiresInSeconds is > 0 ? dto.ExpiresInSeconds.Value : 86_400);
            var token = new KisAccessToken(dto.AccessToken, expires);
            SecretRedactor.RegisterSecret(token.Value);
            _token = token;
            _tokenCache.Save(_credentials.AppKey, token);
            _logger.LogInformation("KIS access token issued (expires {ExpiresAt:u})", expires);
            return new(token);
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private Task<RestResult<T>> PostAsync<T>(string relative, string json, JsonTypeInfo<T> type, CancellationToken ct)
        where T : KisResponseBase =>
        SendAsync(() => new HttpRequestMessage(HttpMethod.Post, new Uri(_baseUri, relative))
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        }, type, ct);

    private async Task<RestResult<T>> SendAsync<T>(Func<HttpRequestMessage> createRequest, JsonTypeInfo<T> type, CancellationToken ct)
        where T : KisResponseBase
    {
        if (PausedUntil is { } paused)
        {
            return new(null, RestFailure.RateLimited, "Rate limited", paused);
        }

        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Serialize and space requests: KIS limits requests per second per app key.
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
            T? dto = null;
            try
            {
                dto = text.Length > 0 ? JsonSerializer.Deserialize(text, type) : null;
            }
            catch (JsonException) when (!response.IsSuccessStatusCode)
            {
                // Non-JSON error page; handled by status code below.
            }

            if (Classify(response.StatusCode, dto) is { } failure)
            {
                return failure.Failure == RestFailure.RateLimited ? Pause<T>(failure) : new(null, failure.Failure, failure.Reason);
            }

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
            _logger.LogInformation("KIS request failed: {Error}", SecretRedactor.Redact(ex.Message));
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

    private RestResult<T> Pause<T>((RestFailure Failure, string Reason, TimeSpan Pause) failure)
        where T : class
    {
        var until = _time.GetUtcNow() + failure.Pause;
        _pausedUntil = until;
        _logger.LogWarning("KIS rate limit ({Reason}); pausing until {RetryAt:u}", failure.Reason, until);
        return new(null, RestFailure.RateLimited, "Rate limited", until);
    }

    /// <summary>Maps HTTP status + KIS message code to a failure, or null on success.</summary>
    private (RestFailure Failure, string Reason, TimeSpan Pause)? Classify(HttpStatusCode status, KisResponseBase? dto)
    {
        var code = dto?.Code;
        switch (code)
        {
            case "EGW00201": // 초당 거래건수를 초과하였습니다
                return (RestFailure.RateLimited, "Too many requests per second", PerSecondLimitPause);
            case "EGW00133": // 접근토큰 발급 잠시 후 다시 시도하세요(1분당 1회)
                return (RestFailure.RateLimited, "Token issuance limited", TokenIssuePause);
            case "EGW00121" or "EGW00123": // 유효하지 않은 / 기간이 만료된 token
                return (RestFailure.AuthFailed, TokenRejected, TimeSpan.Zero);
            case "EGW00102" or "EGW00103" or "EGW00104" or "EGW00105": // AppKey/AppSecret 오류
                return (RestFailure.AuthFailed, "API key invalid", TimeSpan.Zero);
        }

        if (status is HttpStatusCode.TooManyRequests)
        {
            return (RestFailure.RateLimited, "Rate limited", PerSecondLimitPause);
        }

        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            _logger.LogWarning("KIS rejected the credentials ({Status} {Code})", (int)status, code ?? "-");
            return (RestFailure.AuthFailed, "API key invalid", TimeSpan.Zero);
        }

        if (!((int)status is >= 200 and < 300))
        {
            _logger.LogInformation("KIS HTTP {Status} ({Code}: {Message})", (int)status, code ?? "-",
                SecretRedactor.Redact(dto?.Message ?? dto?.ErrorDescription));
            return (RestFailure.Error, "HTTP " + ((int)status).ToString(CultureInfo.InvariantCulture), TimeSpan.Zero);
        }

        if (dto is { IsOk: false })
        {
            _logger.LogInformation("KIS error {Code}: {Message}", code ?? "-", SecretRedactor.Redact(dto.Message));
            return (RestFailure.Error, code ?? "Error", TimeSpan.Zero);
        }

        return null;
    }

    private static DateTimeOffset? ParseKst(string? text) =>
        DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
            ? new DateTimeOffset(local, KoreaOffset)
            : null;
}
