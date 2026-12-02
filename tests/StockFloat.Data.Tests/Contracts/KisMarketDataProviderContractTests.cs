using System.Net;
using StockFloat.Data.Logging;
using StockFloat.Data.Providers.Kis;
using StockFloat.Data.Tests.Finnhub;
using StockFloat.Data.Tests.Kis;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Tests.Contracts;

/// <summary>The shared provider contract suite run against KIS with fake HTTP + WebSocket, plus KIS specifics.</summary>
public sealed class KisMarketDataProviderContractTests : MarketDataProviderContractTests, IDisposable
{
    private const string Key = "PSappkey1234567890:secretSECRETsecret+/=";

    private readonly List<(FakeHttpHandler Handler, KisFakeWebSocketServer Server, HttpClient Http)> _fakes = [];

    public void Dispose()
    {
        foreach (var f in _fakes)
        {
            f.Http.Dispose();
        }
    }

    protected override IMarketDataProvider CreateProvider() => Create(Key);

    private KisMarketDataProvider Create(string key, IKisTokenCache? cache = null)
    {
        var handler = new FakeHttpHandler { Responder = KisFakeRest.Respond };
        var server = new KisFakeWebSocketServer { AutoTradeInterval = TimeSpan.FromMilliseconds(50) };
        var http = new HttpClient(handler);
        _fakes.Add((handler, server, http));
        return new KisMarketDataProvider(key, http, TimeProvider.System,
            new KisOptions
            {
                MinRequestSpacing = TimeSpan.Zero,
                LoopTick = TimeSpan.FromMilliseconds(50),
                IndexPollInterval = TimeSpan.FromMilliseconds(100),
                ClosedIndexPollInterval = TimeSpan.FromMilliseconds(100),
                Stream = new KisStreamOptions { ReconnectTimeScale = 0.05 },
            },
            cache, server.Create);
    }

    protected override (IMarketDataProvider Provider, Instrument Index)? CreateWithUnsupportedIndex() =>
        (CreateProvider(), new Instrument("DJI", InstrumentKind.Index));

    private (FakeHttpHandler Handler, KisFakeWebSocketServer Server) Fakes => (_fakes[^1].Handler, _fakes[^1].Server);

    protected override bool TrySimulateDisconnect(IMarketDataProvider provider)
    {
        Fakes.Server.Current!.Close();
        return true;
    }

    protected override bool TrySimulateRateLimit(IMarketDataProvider provider, TimeSpan duration)
    {
        Fakes.Handler.Responder = _ => KisFakeRest.Error(HttpStatusCode.InternalServerError, "EGW00201", "초당 거래건수를 초과하였습니다.");
        _ = provider.GetSnapshotAsync(SampleInstruments[0], CancellationToken.None);
        return true;
    }

    protected override bool TrySimulateAuthFailure(IMarketDataProvider provider)
    {
        var (handler, server) = Fakes;
        handler.Responder = r => r.RequestUri!.AbsolutePath.Contains("oauth2", StringComparison.Ordinal)
            ? FakeHttpHandler.Json("""{"error_description":"유효하지 않은 AppKey입니다.","error_code":"EGW00103"}""", HttpStatusCode.Forbidden)
            : KisFakeRest.Error(HttpStatusCode.InternalServerError, "EGW00123", "기간이 만료된 token 입니다.");
        server.ConnectError = new System.Net.WebSockets.WebSocketException("closed");
        _ = provider.GetSnapshotAsync(new Instrument("SOXL", InstrumentKind.Etf), CancellationToken.None);
        return true;
    }

    [Fact]
    public async Task StockSnapshot_ResolvesExchange_AndMapsPrices()
    {
        await using var provider = CreateProvider();

        var result = await provider.GetSnapshotAsync(new Instrument("SOXL", InstrumentKind.Etf), CancellationToken.None);

        Assert.Equal(QuoteResultKind.Success, result.Kind);
        Assert.Equal((180.5m, 179m, 123456L), (result.Value!.Price, result.Value.PreviousClose, result.Value.Volume));
        // NAS and NYS were tried before AMS; afterwards the exchange is cached.
        var priceCalls = Fakes.Handler.Requests.Count(r => r.RequestUri!.AbsolutePath.EndsWith("/price", StringComparison.Ordinal));
        await provider.GetSnapshotAsync(new Instrument("SOXL", InstrumentKind.Etf), CancellationToken.None);
        Assert.Equal(3, priceCalls);
        Assert.Equal(4, Fakes.Handler.Requests.Count(r => r.RequestUri!.AbsolutePath.EndsWith("/price", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task IndexSnapshot_MapsIxicToComp()
    {
        await using var provider = CreateProvider();

        var result = await provider.GetSnapshotAsync(new Instrument("IXIC", InstrumentKind.Index), CancellationToken.None);

        Assert.Equal(QuoteResultKind.Success, result.Kind);
        Assert.Equal((6012.50m, 6000m), (result.Value!.Price, result.Value.PreviousClose));
        Assert.Contains(Fakes.Handler.Requests, r => r.RequestUri!.Query.Contains("FID_INPUT_ISCD=COMP", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Intraday_ReturnsLatestDayOnly_Ascending()
    {
        await using var provider = (KisMarketDataProvider)CreateProvider();

        var points = await provider.GetIntradayAsync(new Instrument("SOX", InstrumentKind.Index), CancellationToken.None);

        Assert.Equal([6005m, 6010m], points.Select(p => p.Price));
        Assert.True(points[0].Time < points[1].Time);
    }

    [Fact]
    public async Task Indices_ArePolled_WhileStreamingStocks()
    {
        await using var provider = CreateProvider();
        await provider.StartAsync(CancellationToken.None);
        await provider.SetSubscriptionsAsync([new Instrument("SOX", InstrumentKind.Index), new Instrument("NVDA", InstrumentKind.Stock)],
            CancellationToken.None);

        var symbols = new HashSet<string>();
        foreach (var q in await CollectAsync<QuoteUpdated>(provider, count: 20))
        {
            symbols.Add(q.Symbol);
            if (symbols.Count == 2)
            {
                break;
            }
        }

        Assert.Equal(["NVDA", "SOX"], symbols.Order());
        Assert.Contains("DNASNVDA", Fakes.Server.Current!.Registered);
    }

    [Fact]
    public async Task UnknownStock_IsReportedUnsupported()
    {
        await using var provider = CreateProvider();
        await provider.StartAsync(CancellationToken.None);
        await provider.SetSubscriptionsAsync([new Instrument("ZZZZ", InstrumentKind.Stock)], CancellationToken.None);

        var unsupported = await FirstAsync<SymbolUnsupported>(provider, e => e.Symbol == "ZZZZ");

        Assert.Contains("NASDAQ", unsupported.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_ValidatesExactSymbol()
    {
        await using var provider = CreateProvider();

        var hit = await provider.SearchAsync("ibm", CancellationToken.None);
        var miss = await provider.SearchAsync("ZZZZ", CancellationToken.None);
        var index = await provider.SearchAsync("sox", CancellationToken.None);

        Assert.Equal("IBM", Assert.Single(hit.Hits).Symbol);
        Assert.Contains("NYSE", hit.Hits[0].Description, StringComparison.Ordinal);
        Assert.Empty(miss.Hits);
        Assert.Equal(InstrumentKind.Index, Assert.Single(index.Hits).Kind);
    }

    [Fact]
    public async Task MalformedKey_ReportsAuthFailed_WithoutNetwork()
    {
        await using var provider = Create("no-colon-here");
        await provider.StartAsync(CancellationToken.None);

        var failed = await FirstAsync<ConnectionChanged>(provider, c => c.State == ConnectionState.AuthFailed);

        Assert.Contains("APPKEY:APPSECRET", failed.Reason, StringComparison.Ordinal);
        Assert.Empty(Fakes.Handler.Requests);
    }

    [Fact]
    public async Task Token_IsReusedFromCache_AcrossProviderInstances()
    {
        var cache = new InMemoryKisTokenCache();
        var before = KisFakeRest.TokenRequests;
        await using (var first = Create("cacheTestKey:secret", cache))
        {
            await first.GetSnapshotAsync(new Instrument("NVDA", InstrumentKind.Stock), CancellationToken.None);
        }

        await using (var second = Create("cacheTestKey:secret", cache))
        {
            await second.GetSnapshotAsync(new Instrument("NVDA", InstrumentKind.Stock), CancellationToken.None);
            var auth = Fakes.Handler.Requests.First(r => r.RequestUri!.AbsolutePath.EndsWith("/price", StringComparison.Ordinal));
            Assert.Equal("Bearer tok-abc-123", auth.Headers.GetValues("authorization").Single());
        }

        Assert.Equal(1, KisFakeRest.TokenRequests - before);
    }

    [Fact]
    public async Task ExpiredToken_IsReissuedOnce_AndCallSucceeds()
    {
        await using var provider = CreateProvider();
        await provider.GetSnapshotAsync(new Instrument("NVDA", InstrumentKind.Stock), CancellationToken.None);
        var rejectNext = true;
        Fakes.Handler.Responder = r =>
        {
            if (rejectNext && r.RequestUri!.AbsolutePath.EndsWith("/price", StringComparison.Ordinal))
            {
                rejectNext = false;
                return KisFakeRest.Error(HttpStatusCode.InternalServerError, "EGW00123", "기간이 만료된 token 입니다.");
            }

            return KisFakeRest.Respond(r);
        };

        var result = await provider.GetSnapshotAsync(new Instrument("NVDA", InstrumentKind.Stock), CancellationToken.None);

        Assert.Equal(QuoteResultKind.Success, result.Kind);
        Assert.Equal(2, Fakes.Handler.Requests.Count(r => r.RequestUri!.AbsolutePath.EndsWith("/tokenP", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Secrets_AreRegisteredForRedaction()
    {
        await using var provider = CreateProvider();
        await provider.GetSnapshotAsync(new Instrument("NVDA", InstrumentKind.Stock), CancellationToken.None);

        var redacted = SecretRedactor.Redact("key PSappkey1234567890 secret secretSECRETsecret+/= token tok-abc-123");

        Assert.DoesNotContain("PSappkey1234567890", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("secretSECRETsecret", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("tok-abc-123", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void Capabilities_DescribeKis()
    {
        var c = CreateProvider().Capabilities;

        Assert.False(c.IsMock);
        Assert.True(c.SupportsStreaming);
        Assert.Equal(["IXIC", "NDX", "SOX", "SPX"], c.SupportedIndexSymbols.Order());
    }
}
