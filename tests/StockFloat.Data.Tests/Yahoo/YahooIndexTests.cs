using System.Net;
using StockFloat.Data.Persistence;
using StockFloat.Data.Providers;
using StockFloat.Data.Providers.Yahoo;
using StockFloat.Data.Tests.Finnhub;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Tests.Yahoo;

/// <summary>Yahoo Finance index source and the overlay that adds it to a provider (fake HTTP, shapes from real responses).</summary>
public sealed class YahooIndexTests : IDisposable
{
    // Trimmed from a real /v8/finance/chart/^SOX?range=1d&interval=1m response (2026-12-08); one bar has a null close.
    private const string SoxDay = """
        {"chart":{"result":[{"meta":{"currency":"USD","symbol":"^SOX","exchangeName":"NIM","instrumentType":"INDEX",
        "regularMarketTime":1796681759,"exchangeTimezoneName":"America/New_York","regularMarketPrice":8991.846,
        "regularMarketVolume":0,"longName":"PHLX Semiconductor","shortName":"PHLX Semiconductor",
        "chartPreviousClose":9362.482,"previousClose":9362.482,"dataGranularity":"1m","range":"1d"},
        "timestamp":[1796653800,1796653860,1796653920],
        "indicators":{"quote":[{"close":[8965.646484375,null,8919.9736328125],"open":[1,2,3]}]}}],"error":null}}
        """;

    private readonly FakeHttpHandler _handler = new();
    private readonly HttpClient _http;

    public YahooIndexTests()
    {
        _handler.Responder = Respond;
        _http = new HttpClient(_handler);
    }

    public void Dispose() => _http.Dispose();

    private static HttpResponseMessage Respond(HttpRequestMessage request) =>
        request.RequestUri!.AbsolutePath.EndsWith("/%5ESOX", StringComparison.Ordinal)
        || request.RequestUri.AbsolutePath.EndsWith("/^SOX", StringComparison.Ordinal)
            ? FakeHttpHandler.Json(SoxDay)
            : FakeHttpHandler.Json("""{"chart":{"result":null,"error":{"code":"Not Found","description":"No data found"}}}""", HttpStatusCode.NotFound);

    private YahooIndexSource Source(TimeSpan? cacheFor = null) =>
        new(_http, TimeProvider.System, cacheFor: cacheFor ?? TimeSpan.Zero);

    [Fact]
    public void ParseDay_ReadsValuePreviousCloseAndBars_SkippingNullCloses()
    {
        var day = YahooIndexSource.ParseDay("SOX", SoxDay)!;

        Assert.Equal(8991.846m, day.Price);
        Assert.Equal(9362.482m, day.PreviousClose);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796681759), day.MarketTime);
        Assert.Equal("PHLX Semiconductor", day.Name);
        Assert.Equal([8965.65m, 8919.97m], day.Intraday.Select(p => p.Price));
    }

    [Fact]
    public void ParseDay_ReadsBarVolume_ZeroMeansUnknown()
    {
        const string json = """
            {"chart":{"result":[{"meta":{"regularMarketPrice":23826.035,"regularMarketTime":1796681759},
            "timestamp":[1796653800,1796653860],
            "indicators":{"quote":[{"close":[23800.5,23810.25],"volume":[0,123456789]}]}}]}}
            """;

        var day = YahooIndexSource.ParseDay("IXIC", json)!;

        Assert.Equal([null, 123456789L], day.Intraday.Select(p => p.Volume));
    }

    [Theory]
    [InlineData("""{"chart":{"result":null,"error":{"code":"Not Found"}}}""")]
    [InlineData("""{"chart":{"result":[{"meta":{"regularMarketPrice":0,"regularMarketTime":1}}]}}""")]
    [InlineData("not json")]
    public void ParseDay_WithoutAValidPrice_ReturnsNull(string json) =>
        Assert.Null(YahooIndexSource.ParseDay("SOX", json));

    [Fact]
    public async Task GetDay_MapsInternalSymbolAndSendsUserAgent()
    {
        var result = await Source().GetDayAsync("SPX", CancellationToken.None);

        Assert.False(result.Succeeded); // the fake only knows ^SOX
        var request = Assert.Single(_handler.Requests);
        Assert.Contains("%5EGSPC", request.RequestUri!.AbsoluteUri, StringComparison.Ordinal);
        Assert.NotEmpty(request.Headers.UserAgent);
    }

    [Fact]
    public async Task GetDay_IsCachedBriefly()
    {
        var source = Source(TimeSpan.FromMinutes(1));

        await source.GetDayAsync("SOX", CancellationToken.None);
        await source.GetDayAsync("SOX", CancellationToken.None);

        Assert.Single(_handler.Requests);
    }

    [Fact]
    public async Task RateLimit_PausesFurtherRequests()
    {
        _handler.Responder = _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        var source = Source();

        var first = await source.GetDayAsync("SOX", CancellationToken.None);
        var second = await source.GetDayAsync("SOX", CancellationToken.None);

        Assert.True(first.RateLimited && second.RateLimited);
        Assert.Single(_handler.Requests);
    }

    [Fact]
    public async Task Overlay_RoutesOnlyIndicesTheProviderLacks()
    {
        var inner = new FakeMarketDataProvider(); // supports IXIC itself
        await using var overlay = new YahooIndexOverlayProvider(inner, Source(), TimeProvider.System);

        await overlay.SetSubscriptionsAsync(
            [new Instrument("NVDA", InstrumentKind.Stock), new Instrument("IXIC", InstrumentKind.Index), new Instrument("SOX", InstrumentKind.Index)],
            CancellationToken.None);

        Assert.Equal(["NVDA", "IXIC"], inner.SubscriptionCalls[^1].Select(i => i.Symbol));
        Assert.Contains("SOX", overlay.Capabilities.SupportedIndexSymbols);
        Assert.True(overlay.Capabilities.IsRealTime); // the main provider's flag is kept
    }

    [Fact]
    public async Task Overlay_Snapshot_IsTaggedAsYahooAndNotRealTime()
    {
        await using var overlay = new YahooIndexOverlayProvider(new FakeMarketDataProvider(), Source(), TimeProvider.System);

        var result = await overlay.GetSnapshotAsync(new Instrument("SOX", InstrumentKind.Index), CancellationToken.None);

        Assert.Equal(QuoteResultKind.Success, result.Kind);
        Assert.Equal((8991.846m, 9362.482m), (result.Value!.Price, result.Value.PreviousClose));
        Assert.False(result.Value.IsRealTime);
        Assert.Equal(YahooIndexSource.SourceName, result.Value.Source);
    }

    [Fact]
    public async Task Overlay_YahooFailure_IsAnErrorNotAPrice()
    {
        _handler.Responder = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        await using var overlay = new YahooIndexOverlayProvider(new FakeMarketDataProvider(), Source(), TimeProvider.System);

        var result = await overlay.GetSnapshotAsync(new Instrument("SOX", InstrumentKind.Index), CancellationToken.None);

        Assert.Equal(QuoteResultKind.Error, result.Kind);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task Overlay_PollEmitsIndexQuotes_AndHidesInnerUnsupportedForRoutedIndices()
    {
        var inner = new FakeMarketDataProvider();
        await using var overlay = new YahooIndexOverlayProvider(inner, Source(), TimeProvider.System, TimeSpan.FromMilliseconds(50));
        await overlay.StartAsync(CancellationToken.None);
        await overlay.SetSubscriptionsAsync([new Instrument("SOX", InstrumentKind.Index)], CancellationToken.None);
        inner.Push(new SymbolUnsupported("SOX", "Not on this provider"));
        inner.Push(new SymbolUnsupported("XYZ", "Not on this provider"));

        var events = new List<MarketDataEvent>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await foreach (var e in overlay.Events.ReadAllAsync(cts.Token))
        {
            events.Add(e);
            if (events.OfType<QuoteUpdated>().Any() && events.OfType<SymbolUnsupported>().Any())
            {
                break;
            }
        }

        Assert.Equal("SOX", events.OfType<QuoteUpdated>().First().Symbol);
        Assert.Equal("XYZ", Assert.Single(events.OfType<SymbolUnsupported>()).Symbol);
    }

    [Fact]
    public void ShouldWrap_SkipsDemoDataAndProvidersWithAllIndices()
    {
        Assert.True(YahooIndexOverlayProvider.ShouldWrap(new FakeMarketDataProvider()));
        Assert.False(YahooIndexOverlayProvider.ShouldWrap(new Providers.Mock.MockMarketDataProvider()));
    }

    [Fact]
    public void Registry_AppliesOverlayOnlyWhenEnabled()
    {
        var registry = new ProviderRegistry(new NullSecretStore());
        registry.Register(new ProviderRegistration(ProviderRegistry.MockId, "Mock", false, _ => new FakeMarketDataProvider()));
        registry.Overlay = p => new YahooIndexOverlayProvider(p, Source(), TimeProvider.System);

        Assert.IsType<FakeMarketDataProvider>(registry.Create(null).Provider);
        registry.OverlayEnabled = true;
        Assert.IsType<YahooIndexOverlayProvider>(registry.Create(null).Provider);
    }

    [Fact]
    public async Task Settings_WithoutChartObject_GetChartDefaults_AndBadPeriodsAreSanitized()
    {
        var dir = Path.Combine(Path.GetTempPath(), "stockfloat-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "settings.json"), """{ "schemaVersion": 1 }""");
            var chart = (await new JsonSettingsStore(dir, TimeProvider.System).LoadAsync(CancellationToken.None)).Settings.Chart;
            Assert.True(chart.ShowVolume && chart.ShowMovingAverages && chart.ShowExtendedHours);
            Assert.Equal([5, 20, 60], chart.MovingAveragePeriods);

            await File.WriteAllTextAsync(Path.Combine(dir, "settings.json"),
                """{ "schemaVersion": 1, "chart": { "showVolume": false, "movingAveragePeriods": [500, 10] } }""");
            chart = (await new JsonSettingsStore(dir, TimeProvider.System).LoadAsync(CancellationToken.None)).Settings.Chart;
            Assert.False(chart.ShowVolume);
            Assert.Equal([10], chart.MovingAveragePeriods);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Settings_WithoutTheField_DefaultToYahooOn()
    {
        var dir = Path.Combine(Path.GetTempPath(), "stockfloat-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "settings.json"), """{ "schemaVersion": 1 }""");
            var result = await new JsonSettingsStore(dir, TimeProvider.System).LoadAsync(CancellationToken.None);
            Assert.True(result.Settings.YahooIndicesEnabled);

            var store = new JsonSettingsStore(dir, TimeProvider.System);
            store.Save(result.Settings with { YahooIndicesEnabled = false });
            await store.FlushAsync(CancellationToken.None);
            Assert.False((await store.LoadAsync(CancellationToken.None)).Settings.YahooIndicesEnabled);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
