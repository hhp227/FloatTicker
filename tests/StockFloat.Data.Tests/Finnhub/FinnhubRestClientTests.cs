using System.Net;
using Microsoft.Extensions.Time.Testing;
using StockFloat.Data.Networking;
using StockFloat.Data.Providers.Finnhub;

namespace StockFloat.Data.Tests.Finnhub;

public sealed class FinnhubRestClientTests : IDisposable
{
    private const string Key = "sk_test_secret_123";
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 30, 15, 0, 0, TimeSpan.Zero));
    private readonly FakeHttpHandler _handler = new() { Responder = FakeHttpHandler.Default };
    private readonly HttpClient _http;
    private readonly TokenBucketRateLimiter _limiter;
    private readonly FinnhubRestClient _client;

    public FinnhubRestClientTests()
    {
        _http = new HttpClient(_handler);
        _limiter = new TokenBucketRateLimiter(_time);
        _client = new FinnhubRestClient(_http, Key, _time, _limiter);
    }

    public void Dispose() => _http.Dispose();

    [Fact]
    public async Task Quote_IsParsed_AndTokenOnlyInHeader()
    {
        var result = await _client.GetQuoteAsync("NVDA", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(180.5m, result.Value!.Current);
        Assert.Equal(179m, result.Value.PreviousClose);
        var request = Assert.Single(_handler.Requests);
        Assert.Equal(Key, request.Headers.GetValues("X-Finnhub-Token").Single());
        Assert.DoesNotContain(Key, request.RequestUri!.ToString(), StringComparison.Ordinal);
        Assert.StartsWith("https://", request.RequestUri.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TooManyRequests_WithRetryAfter_PausesAndReportsRetryAt()
    {
        _handler.Responder = _ =>
        {
            var r = FakeHttpHandler.Json("{}", HttpStatusCode.TooManyRequests);
            r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(20));
            return r;
        };

        var result = await _client.GetQuoteAsync("NVDA", CancellationToken.None);
        var second = await _client.GetQuoteAsync("NVDA", CancellationToken.None);

        Assert.Equal(RestFailure.RateLimited, result.Failure);
        Assert.Equal(_time.GetUtcNow().AddSeconds(20), result.RetryAt);
        Assert.Equal(RestFailure.RateLimited, second.Failure);
        Assert.Single(_handler.Requests); // no request sent while paused (contract C5)
    }

    [Fact]
    public async Task TooManyRequests_WithoutRetryAfter_Uses60Seconds()
    {
        _handler.Responder = _ => FakeHttpHandler.Json("{}", HttpStatusCode.TooManyRequests);

        var result = await _client.GetQuoteAsync("NVDA", CancellationToken.None);

        Assert.Equal(_time.GetUtcNow().AddSeconds(60), result.RetryAt);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task AuthErrors_AreAuthFailed(HttpStatusCode status)
    {
        _handler.Responder = _ => FakeHttpHandler.Json("""{"error":"Invalid API key"}""", status);

        Assert.Equal(RestFailure.AuthFailed, (await _client.GetQuoteAsync("NVDA", CancellationToken.None)).Failure);
    }

    [Fact]
    public async Task ServerError_InvalidJson_AndNetworkError_AreErrorsWithoutExceptions()
    {
        _handler.Responder = _ => FakeHttpHandler.Json("oops", HttpStatusCode.InternalServerError);
        var http500 = await _client.GetQuoteAsync("NVDA", CancellationToken.None);
        _handler.Responder = _ => FakeHttpHandler.Json("{ not json");
        var invalid = await _client.GetQuoteAsync("NVDA", CancellationToken.None);
        _handler.Responder = _ => throw new HttpRequestException("no route to host");
        var network = await _client.GetQuoteAsync("NVDA", CancellationToken.None);

        Assert.Equal((RestFailure.Error, "HTTP 500"), (http500.Failure, http500.Reason));
        Assert.Equal(RestFailure.Error, invalid.Failure);
        Assert.Equal(RestFailure.Error, network.Failure);
    }
}
