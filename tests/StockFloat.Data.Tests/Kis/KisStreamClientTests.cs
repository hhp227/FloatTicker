using StockFloat.Data.Providers.Kis;
using StockFloat.Data.Tests.Finnhub;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Tests.Kis;

public sealed class KisStreamClientTests : IDisposable
{
    private readonly HttpClient _http = new(new FakeHttpHandler { Responder = KisFakeRest.Respond });
    private readonly List<MarketDataEvent> _events = [];
    private readonly KisStreamClient _client;

    public KisStreamClientTests()
    {
        var rest = new KisRestClient(_http, new KisCredentials("k", "s"), new InMemoryKisTokenCache(), TimeProvider.System,
            new Uri("https://kis.test/"), TimeSpan.Zero);
        _client = new KisStreamClient(rest, () => throw new InvalidOperationException("not connected in these tests"),
            TimeProvider.System, e => _events.Add(e), () => false);
    }

    public void Dispose() => _http.Dispose();

    [Fact]
    public async Task DataFrame_WithSeveralRecords_EmitsEachRegisteredSymbol()
    {
        await _client.SetKeysAsync(new Dictionary<string, string> { ["DNASNVDA"] = "NVDA" }, CancellationToken.None);

        _client.Handle(KisFakeWebSocket.TradeFrame("DNASNVDA", 181.25m, records: 2));

        Assert.Equal(2, _events.Count);
        var q = Assert.IsType<QuoteUpdated>(_events[0]);
        Assert.Equal(("NVDA", 181.25m, 5000L), (q.Symbol, q.Price, q.Volume));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.FromHours(9)), q.MarketTime);
    }

    [Fact]
    public async Task ZeroOrUnknownPrice_IsDropped()
    {
        await _client.SetKeysAsync(new Dictionary<string, string> { ["DNASNVDA"] = "NVDA" }, CancellationToken.None);

        _client.Handle(KisFakeWebSocket.TradeFrame("DNASNVDA", 0m));
        _client.Handle(KisFakeWebSocket.TradeFrame("DNASAMD", 150m)); // not registered

        Assert.Empty(_events);
    }

    [Fact]
    public void PingPong_IsEchoed()
    {
        const string ping = """{"header":{"tr_id":"PINGPONG","datetime":"20261201101010"}}""";

        Assert.Equal(ping, _client.Handle(ping));
    }

    [Fact]
    public async Task RegistrationError_ReportsSymbolError()
    {
        await _client.SetKeysAsync(new Dictionary<string, string> { ["DNASNVDA"] = "NVDA" }, CancellationToken.None);

        _client.Handle("""{"header":{"tr_id":"HDFSCNT0","tr_key":"DNASNVDA","encrypt":"N"},"body":{"rt_cd":"1","msg_cd":"OPSP0008","msg1":"MAX SUBSCRIBE OVER"}}""");

        Assert.Equal("NVDA", Assert.IsType<SymbolError>(Assert.Single(_events)).Symbol);
    }

    [Theory]
    [InlineData("abc:def", true)]
    [InlineData(" abc : def ", true)]
    [InlineData("abcdef", false)]
    [InlineData(":def", false)]
    [InlineData("abc:", false)]
    [InlineData(null, false)]
    public void Credentials_Parse(string? text, bool ok)
    {
        Assert.Equal(ok, KisCredentials.TryParse(text, out var c));
        if (ok)
        {
            Assert.Equal(("abc", "def"), (c.AppKey, c.AppSecret));
            Assert.DoesNotContain("def", c.ToString(), StringComparison.Ordinal);
        }
    }
}
