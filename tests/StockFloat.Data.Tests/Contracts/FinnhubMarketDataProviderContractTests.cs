using System.Net;
using StockFloat.Data.Providers.Finnhub;
using StockFloat.Data.Tests.Finnhub;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Tests.Contracts;

/// <summary>The same provider contract suite as the mock, run against Finnhub with fake HTTP + WebSocket.</summary>
public sealed class FinnhubMarketDataProviderContractTests : MarketDataProviderContractTests, IDisposable
{
    private readonly List<(FakeHttpHandler Handler, FakeWebSocketServer Server, HttpClient Http)> _fakes = [];

    public void Dispose()
    {
        foreach (var f in _fakes)
        {
            f.Http.Dispose();
        }
    }

    protected override IMarketDataProvider CreateProvider()
    {
        var handler = new FakeHttpHandler { Responder = FakeHttpHandler.Default };
        var server = new FakeWebSocketServer { AutoTradeInterval = TimeSpan.FromMilliseconds(50) };
        var http = new HttpClient(handler);
        _fakes.Add((handler, server, http));
        return new FinnhubMarketDataProvider("sk_contract_key", http, TimeProvider.System,
            new FinnhubOptions { Stream = new FinnhubStreamOptions { ReconnectTimeScale = 0.05 } }, server.Create);
    }

    protected override (IMarketDataProvider Provider, Instrument Index)? CreateWithUnsupportedIndex() =>
        (CreateProvider(), new Instrument("SOX", InstrumentKind.Index));

    private (FakeHttpHandler Handler, FakeWebSocketServer Server) FakesFor(IMarketDataProvider _) =>
        (_fakes[^1].Handler, _fakes[^1].Server);

    protected override bool TrySimulateDisconnect(IMarketDataProvider provider)
    {
        FakesFor(provider).Server.Current!.Close();
        return true;
    }

    protected override bool TrySimulateRateLimit(IMarketDataProvider provider, TimeSpan duration)
    {
        FakesFor(provider).Handler.Responder = _ =>
        {
            var r = FakeHttpHandler.Json("{}", HttpStatusCode.TooManyRequests);
            r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(duration);
            return r;
        };
        _ = provider.GetSnapshotAsync(SampleInstruments[0], CancellationToken.None); // a REST call surfaces the 429
        return true;
    }

    protected override bool TrySimulateAuthFailure(IMarketDataProvider provider)
    {
        var (handler, server) = FakesFor(provider);
        handler.Responder = _ => FakeHttpHandler.Json("""{"error":"Invalid API key"}""", HttpStatusCode.Unauthorized);
        server.ConnectError = WebSocketErrors.Unauthorized();
        _ = provider.GetSnapshotAsync(SampleInstruments[0], CancellationToken.None);
        return true;
    }

    [Fact]
    public async Task Snapshot_MapsQuoteWithPreviousClose()
    {
        await using var provider = CreateProvider();

        var result = await provider.GetSnapshotAsync(new Instrument("NVDA", InstrumentKind.Stock), CancellationToken.None);

        Assert.Equal(QuoteResultKind.Success, result.Kind);
        Assert.Equal((180.5m, 179m), (result.Value!.Price, result.Value.PreviousClose));
    }

    [Fact]
    public async Task Snapshot_UnknownSymbol_IsUnsupported_NotZero()
    {
        await using var provider = CreateProvider();

        var result = await provider.GetSnapshotAsync(new Instrument("ZZZZZZ", InstrumentKind.Stock), CancellationToken.None);

        Assert.Equal(QuoteResultKind.Unsupported, result.Kind);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task Search_KeepsUsStocksOnly()
    {
        await using var provider = CreateProvider();

        var result = await provider.SearchAsync("nvidia", CancellationToken.None);

        Assert.Equal(["NVDA"], result.Hits.Select(h => h.Symbol));
    }

    [Fact]
    public async Task MarketSession_IsMapped()
    {
        await using var provider = CreateProvider();

        Assert.Equal(MarketSession.Regular, await provider.GetMarketSessionAsync(CancellationToken.None));
    }

    [Fact]
    public void Capabilities_DescribeFinnhub()
    {
        var c = CreateProvider().Capabilities;

        Assert.False(c.IsMock);
        Assert.False(c.SupportsVolume);
        Assert.Empty(c.SupportedIndexSymbols);
    }
}
