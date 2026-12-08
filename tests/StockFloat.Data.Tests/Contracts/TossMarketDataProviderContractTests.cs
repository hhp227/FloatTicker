using Microsoft.Extensions.Time.Testing;
using System.Net;
using StockFloat.Data.Logging;
using StockFloat.Data.Providers.Toss;
using StockFloat.Data.Tests.Finnhub;
using StockFloat.Data.Tests.Toss;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Tests.Contracts;

/// <summary>The shared provider contract suite run against Toss with a fake HTTP server, plus Toss specifics.</summary>
public sealed class TossMarketDataProviderContractTests : MarketDataProviderContractTests, IDisposable
{
    private const string Key = "tsck_test_client123:tssk_test_secretSECRET456";

    private readonly List<(FakeHttpHandler Handler, HttpClient Http)> _fakes = [];

    public void Dispose()
    {
        foreach (var f in _fakes)
        {
            f.Http.Dispose();
        }
    }

    protected override IMarketDataProvider CreateProvider() => Create(Key);

    private TossMarketDataProvider Create(string key, TimeProvider? time = null)
    {
        var handler = new FakeHttpHandler { Responder = TossFakeRest.Respond };
        var http = new HttpClient(handler);
        _fakes.Add((handler, http));
        return new TossMarketDataProvider(key, http, time ?? TimeProvider.System,
            new TossOptions
            {
                MinRequestSpacing = TimeSpan.Zero,
                LoopTick = TimeSpan.FromMilliseconds(20),
                PollInterval = TimeSpan.FromMilliseconds(50),
                ReconnectTimeScale = 0.05,
                HistoryPageSpacing = TimeSpan.Zero,
            });
    }

    private FakeHttpHandler Handler => _fakes[^1].Handler;

    protected override (IMarketDataProvider Provider, Instrument Index)? CreateWithUnsupportedIndex() =>
        (CreateProvider(), new Instrument("IXIC", InstrumentKind.Index));

    protected override bool TrySimulateRateLimit(IMarketDataProvider provider, TimeSpan duration)
    {
        Handler.Responder = _ =>
        {
            var response = TossFakeRest.Error(HttpStatusCode.TooManyRequests, "rate-limit-exceeded");
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(duration);
            return response;
        };
        _ = provider.GetSnapshotAsync(SampleInstruments[0], CancellationToken.None);
        return true;
    }

    protected override bool TrySimulateAuthFailure(IMarketDataProvider provider)
    {
        Handler.Responder = r => r.RequestUri!.AbsolutePath.EndsWith("/oauth2/token", StringComparison.Ordinal)
            ? FakeHttpHandler.Json("""{"error":"invalid_client","error_description":"Client authentication failed."}""", HttpStatusCode.Unauthorized)
            : TossFakeRest.Error(HttpStatusCode.Unauthorized, "token-revoked");
        return true;
    }

    [Fact]
    public async Task UsSnapshot_UsesPreviousBusinessDayClose()
    {
        await using var provider = CreateProvider();

        var result = await provider.GetSnapshotAsync(new Instrument("NVDA", InstrumentKind.Stock), CancellationToken.None);

        // Last trade 2026-12-01 04:23 New York → business day 12-01 → previous close is the 11-30 bar.
        Assert.Equal(QuoteResultKind.Success, result.Kind);
        Assert.Equal((152.69m, 152.55m), (result.Value!.Price, result.Value.PreviousClose));
        Assert.Equal(DateTimeOffset.Parse("2026-12-01T18:23:43+09:00", System.Globalization.CultureInfo.InvariantCulture),
            result.Value.MarketTime);
    }

    [Fact]
    public async Task KoreanSnapshot_UsesPreviousKrxClose()
    {
        await using var provider = CreateProvider();

        var result = await provider.GetSnapshotAsync(new Instrument("005930", InstrumentKind.Stock), CancellationToken.None);

        Assert.Equal((193300m, 191100m), (result.Value!.Price, result.Value.PreviousClose));
    }

    [Fact]
    public async Task Polling_FetchesAllSymbolsInOneRequest()
    {
        await using var provider = CreateProvider();
        await provider.StartAsync(CancellationToken.None);
        await provider.SetSubscriptionsAsync([.. SampleInstruments, new Instrument("005930", InstrumentKind.Stock)], CancellationToken.None);

        var symbols = new HashSet<string>();
        foreach (var q in await CollectAsync<QuoteUpdated>(provider, count: 3))
        {
            symbols.Add(q.Symbol);
        }

        Assert.Equal(["005930", "AMD", "NVDA"], symbols.Order());
        Assert.Contains(Handler.Requests, r => r.RequestUri!.AbsolutePath.EndsWith("/prices", StringComparison.Ordinal)
                                              && Uri.UnescapeDataString(r.RequestUri.Query).Contains("NVDA,AMD,005930", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PolledQuotes_CarryStockNames()
    {
        await using var provider = CreateProvider();
        await provider.StartAsync(CancellationToken.None);
        await provider.SetSubscriptionsAsync(
            [new Instrument("NVDA", InstrumentKind.Stock), new Instrument("005930", InstrumentKind.Stock), new Instrument("SOXL", InstrumentKind.Etf)],
            CancellationToken.None);

        var quotes = await CollectAsync<QuoteUpdated>(provider, count: 3);
        var names = quotes.ToDictionary(q => q.Symbol, q => q.Name);
        Assert.Equal("KRW", quotes.Single(q => q.Symbol == "005930").Currency);
        Assert.Equal("USD", quotes.Single(q => q.Symbol == "NVDA").Currency);

        Assert.Equal("엔비디아", names["NVDA"]);
        Assert.Equal("삼성전자", names["005930"]);
        Assert.Equal("X", names["SOXL"]); // Korean name is just the ticker → English name (the fake returns "X")
        Assert.Single(Handler.Requests, r => r.RequestUri!.AbsolutePath.EndsWith("/stocks", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UnchangedPrices_AreNotReEmitted()
    {
        await using var provider = CreateProvider();
        await provider.StartAsync(CancellationToken.None);
        await provider.SetSubscriptionsAsync([SampleInstruments[0]], CancellationToken.None);

        var quotes = await CollectAsync<QuoteUpdated>(provider, count: 2);

        Assert.Single(quotes);
        Assert.True(Handler.Requests.Count(r => r.RequestUri!.AbsolutePath.EndsWith("/prices", StringComparison.Ordinal)) > 2);
    }

    [Fact]
    public async Task UnknownStock_IsReportedUnsupported()
    {
        await using var provider = CreateProvider();
        await provider.StartAsync(CancellationToken.None);
        await provider.SetSubscriptionsAsync([new Instrument("ZZZZ", InstrumentKind.Stock), SampleInstruments[0]], CancellationToken.None);

        var unsupported = await FirstAsync<SymbolUnsupported>(provider, e => e.Symbol == "ZZZZ");

        Assert.Contains("Toss", unsupported.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_ReturnsNameAndMarket()
    {
        await using var provider = CreateProvider();

        var hit = await provider.SearchAsync("nvda", CancellationToken.None);
        var etf = await provider.SearchAsync("SOXL", CancellationToken.None);
        var kr = await provider.SearchAsync("005930", CancellationToken.None);
        var miss = await provider.SearchAsync("ZZZZ", CancellationToken.None);

        Assert.Equal(("NVDA", "엔비디아 · NASDAQ", InstrumentKind.Stock), (hit.Hits[0].Symbol, hit.Hits[0].Description, hit.Hits[0].Kind));
        Assert.Equal(InstrumentKind.Etf, Assert.Single(etf.Hits).Kind);
        Assert.Equal("삼성전자 · KOSPI", Assert.Single(kr.Hits).Description);
        Assert.Empty(miss.Hits);
    }

    [Fact]
    public async Task Intraday_ReturnsCurrentTradingDayOnly_Ascending()
    {
        await using var provider = (TossMarketDataProvider)CreateProvider();

        var points = await provider.GetIntradayAsync(new Instrument("NVDA", InstrumentKind.Stock), CancellationToken.None);

        Assert.Equal([152.85m, 152.8m, 152.69m], points.Select(p => p.Price));
        Assert.Equal(4731L, points[^1].Volume); // the 152.69 minute bar
        Assert.Equal(2, Handler.Requests.Count(r => r.RequestUri!.AbsolutePath.EndsWith("/candles", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task History_Month_UsesDailyBars_Ascending()
    {
        await using var provider = Create(Key, FakeClockAfterFixtures());

        var points = await provider.GetHistoryAsync(new Instrument("NVDA", InstrumentKind.Stock), ChartRange.Month, CancellationToken.None);

        Assert.Equal([150.49m, 152.55m, 152.69m], points!.Select(p => p.Price));
        Assert.Contains(Handler.Requests, r => r.RequestUri!.Query.Contains("interval=1d", StringComparison.Ordinal));
    }

    [Fact]
    public async Task History_Week_DownsamplesMinuteBarsTo5Minutes()
    {
        await using var provider = Create(Key, FakeClockAfterFixtures());

        var points = await provider.GetHistoryAsync(new Instrument("NVDA", InstrumentKind.Stock), ChartRange.Week, CancellationToken.None);

        // 17:59 → its own bucket; 18:21/18:22/18:23 share one bucket and keep the latest (18:23).
        Assert.Equal([151m, 152.69m], points!.Select(p => p.Price));
    }

    [Fact]
    public async Task History_Week_ReportsNewestPagesBeforeTheFullResult()
    {
        await using var provider = Create(Key, FakeClockAfterFixtures());
        var partials = new List<IReadOnlyList<PricePoint>>();

        var points = await ((IPriceHistorySource)provider).GetHistoryAsync(
            new Instrument("NVDA", InstrumentKind.Stock), ChartRange.Week, partials.Add, CancellationToken.None);

        Assert.NotEmpty(partials); // reported after each page, before the walk is done
        Assert.Equal(152.69m, partials[0][^1].Price); // the newest bars come first
        Assert.Equal(points!.Select(p => p.Price), partials[^1].Select(p => p.Price));
    }

    /// <summary>Shortly after the newest fake candle, so week/month cut-offs keep all fixture bars.</summary>
    private static FakeTimeProvider FakeClockAfterFixtures() => new(DateTimeOffset.Parse("2026-12-01T19:00:00+09:00", System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public async Task History_RateLimited_WaitsAndRetriesInsteadOfGivingUp()
    {
        await using var provider = (TossMarketDataProvider)CreateProvider();
        var limited = 0;
        Handler.Responder = request =>
            request.RequestUri!.AbsolutePath.EndsWith("/candles", StringComparison.Ordinal) && limited++ == 0
                ? TossFakeRest.Error(HttpStatusCode.TooManyRequests, "rate-limit-exceeded")
                : TossFakeRest.Respond(request);

        var points = await provider.GetHistoryAsync(new Instrument("NVDA", InstrumentKind.Stock), ChartRange.All, CancellationToken.None);

        Assert.Equal([150.49m, 152.55m, 152.69m], points!.Select(p => p.Price));
    }

    [Fact]
    public async Task History_Index_IsNotOffered()
    {
        await using var provider = (TossMarketDataProvider)CreateProvider();

        Assert.Null(await provider.GetHistoryAsync(new Instrument("IXIC", InstrumentKind.Index), ChartRange.Year, CancellationToken.None));
    }

    [Fact]
    public async Task MalformedKey_ReportsAuthFailed_WithoutNetwork()
    {
        await using var provider = Create("no-colon-here");
        await provider.StartAsync(CancellationToken.None);

        var failed = await FirstAsync<ConnectionChanged>(provider, c => c.State == ConnectionState.AuthFailed);

        Assert.Contains("CLIENTID:CLIENTSECRET", failed.Reason, StringComparison.Ordinal);
        Assert.Empty(Handler.Requests);
    }

    [Fact]
    public async Task TokenRequest_IsFormEncoded_AndTokenIsReused()
    {
        await using var provider = CreateProvider();
        await provider.GetSnapshotAsync(SampleInstruments[0], CancellationToken.None);
        await provider.GetSnapshotAsync(SampleInstruments[1], CancellationToken.None);

        var tokenCalls = Handler.Requests.Where(r => r.RequestUri!.AbsolutePath.EndsWith("/oauth2/token", StringComparison.Ordinal)).ToList();
        var call = Assert.Single(tokenCalls);
        Assert.Equal("application/x-www-form-urlencoded", call.Content!.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task RevokedToken_IsReissuedOnce_AndCallSucceeds()
    {
        await using var provider = CreateProvider();
        await provider.GetSnapshotAsync(SampleInstruments[0], CancellationToken.None);
        var rejectNext = true;
        Handler.Responder = r =>
        {
            if (rejectNext && r.RequestUri!.AbsolutePath.EndsWith("/prices", StringComparison.Ordinal))
            {
                rejectNext = false;
                return TossFakeRest.Error(HttpStatusCode.Unauthorized, "token-revoked");
            }

            return TossFakeRest.Respond(r);
        };

        var result = await provider.GetSnapshotAsync(SampleInstruments[0], CancellationToken.None);

        Assert.Equal(QuoteResultKind.Success, result.Kind);
        Assert.Equal(2, Handler.Requests.Count(r => r.RequestUri!.AbsolutePath.EndsWith("/oauth2/token", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task IpNotAllowed_ReportsAuthFailed_WithReason()
    {
        await using var provider = CreateProvider();
        Handler.Responder = r => r.RequestUri!.AbsolutePath.EndsWith("/oauth2/token", StringComparison.Ordinal)
            ? FakeHttpHandler.Json("""{"error":"access_denied","error_description":"IP address not allowed"}""", HttpStatusCode.Forbidden)
            : TossFakeRest.Respond(r);
        await provider.StartAsync(CancellationToken.None);

        var failed = await FirstAsync<ConnectionChanged>(provider, c => c.State == ConnectionState.AuthFailed);

        Assert.Equal("IP address not allowed", failed.Reason);
    }

    [Fact]
    public async Task Secrets_AreRegisteredForRedaction()
    {
        await using var provider = CreateProvider();
        await provider.GetSnapshotAsync(SampleInstruments[0], CancellationToken.None);

        var redacted = SecretRedactor.Redact("id tsck_test_client123 secret tssk_test_secretSECRET456 token tok-toss-123");

        Assert.DoesNotContain("tsck_test_client123", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("tssk_test_secretSECRET456", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("tok-toss-123", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void Capabilities_DescribeToss()
    {
        var c = CreateProvider().Capabilities;

        Assert.False(c.IsMock);
        Assert.False(c.SupportsStreaming);
        Assert.Empty(c.SupportedIndexSymbols);
    }
}
