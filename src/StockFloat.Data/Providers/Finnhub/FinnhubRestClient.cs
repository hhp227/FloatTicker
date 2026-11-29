using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockFloat.Data.Networking;
using StockFloat.Data.Providers.Finnhub.Dtos;

namespace StockFloat.Data.Providers.Finnhub;

public enum RestFailure
{
    None = 0,
    RateLimited,
    AuthFailed,
    Error,
}

public sealed record RestResult<T>(T? Value, RestFailure Failure = RestFailure.None, string? Reason = null, DateTimeOffset? RetryAt = null)
    where T : class
{
    public bool Succeeded => Failure == RestFailure.None && Value is not null;
}

/// <summary>
/// Finnhub REST (https://finnhub.io/api/v1/). The key is sent only in the <c>X-Finnhub-Token</c> header, never in
/// the URL (research R2). All failures are returned as values — no exceptions (contract C1).
/// </summary>
public sealed class FinnhubRestClient
{
    public static readonly Uri BaseUri = new("https://finnhub.io/api/v1/");
    public static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly HttpClient _http;
    private readonly string _apiKey;
    private readonly TimeProvider _time;
    private readonly TokenBucketRateLimiter _limiter;
    private readonly ILogger _logger;

    public FinnhubRestClient(HttpClient http, string apiKey, TimeProvider time, TokenBucketRateLimiter limiter, ILogger? logger = null)
    {
        _http = http;
        _apiKey = apiKey;
        _time = time;
        _limiter = limiter;
        _logger = logger ?? NullLogger.Instance;
    }

    public Task<RestResult<QuoteDto>> GetQuoteAsync(string symbol, CancellationToken ct) =>
        SendAsync("quote?symbol=" + Uri.EscapeDataString(symbol), FinnhubJsonContext.Default.QuoteDto, ct);

    public Task<RestResult<SearchDto>> SearchAsync(string query, CancellationToken ct) =>
        SendAsync("search?q=" + Uri.EscapeDataString(query) + "&exchange=US", FinnhubJsonContext.Default.SearchDto, ct);

    public Task<RestResult<MarketStatusDto>> GetMarketStatusAsync(CancellationToken ct) =>
        SendAsync("stock/market-status?exchange=US", FinnhubJsonContext.Default.MarketStatusDto, ct);

    private async Task<RestResult<T>> SendAsync<T>(string relative, JsonTypeInfo<T> type, CancellationToken ct)
        where T : class
    {
        if (!await _limiter.WaitAsync(ct).ConfigureAwait(false))
        {
            return new(null, RestFailure.RateLimited, "Rate limited", _limiter.PausedUntil);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(BaseUri, relative));
        request.Headers.Add("X-Finnhub-Token", _apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            switch (response.StatusCode)
            {
                case HttpStatusCode.TooManyRequests:
                    var retryAt = _time.GetUtcNow() + RetryAfter(response.Headers.RetryAfter);
                    _limiter.PauseUntil(retryAt);
                    _logger.LogWarning("Finnhub rate limit hit; pausing until {RetryAt}", retryAt);
                    return new(null, RestFailure.RateLimited, "Rate limited", retryAt);
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                    _logger.LogWarning("Finnhub rejected the API key ({Status})", (int)response.StatusCode);
                    return new(null, RestFailure.AuthFailed, "API key invalid");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new(null, RestFailure.Error, "HTTP " + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture));
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var value = await JsonSerializer.DeserializeAsync(stream, type, timeout.Token).ConfigureAwait(false);
            return value is null ? new(null, RestFailure.Error, "Empty response") : new(value);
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
            _logger.LogInformation("Finnhub request failed: {Error}", ex.Message);
            return new(null, RestFailure.Error, "Network error");
        }
        catch (JsonException)
        {
            return new(null, RestFailure.Error, "Invalid response");
        }
    }

    private TimeSpan RetryAfter(RetryConditionHeaderValue? header)
    {
        if (header?.Delta is { } delta && delta > TimeSpan.Zero)
        {
            return delta;
        }

        if (header?.Date is { } date && date > _time.GetUtcNow())
        {
            return date - _time.GetUtcNow();
        }

        return DefaultRetryAfter;
    }
}
