using System.Collections.Concurrent;
using StockFloat.Data.Providers.Finnhub;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Tests.Finnhub;

public sealed class FinnhubStreamClientTests : IAsyncDisposable
{
    private readonly FakeWebSocketServer _server = new();
    private readonly ConcurrentQueue<MarketDataEvent> _events = new();
    private bool _marketOpen;
    private readonly FinnhubStreamClient _client;

    public FinnhubStreamClientTests()
    {
        _client = new FinnhubStreamClient("sk_test_key", _server.Create, TimeProvider.System, new FinnhubSymbolMapper(),
            _events.Enqueue, () => _marketOpen,
            new FinnhubStreamOptions { IdleTimeout = TimeSpan.FromMilliseconds(300), ReconnectTimeScale = 0.02 });
    }

    public async ValueTask DisposeAsync() => await _client.DisposeAsync();

    private static async Task WaitFor(Func<bool> condition, int timeoutMs = 5000)
    {
        for (var waited = 0; waited < timeoutMs && !condition(); waited += 20)
        {
            await Task.Delay(20);
        }

        Assert.True(condition(), "condition not met in time");
    }

    private int Count(ConnectionState state) => _events.Count(e => e is ConnectionChanged c && c.State == state);

    [Fact]
    public async Task Connect_SubscribesAllSymbols_TokenInUriOnly()
    {
        await _client.SetSymbolsAsync(["NVDA", "AMD"], CancellationToken.None);
        _client.Start();

        await WaitFor(() => Count(ConnectionState.Connected) == 1 && _server.Current!.Subscribed.Count == 2);

        Assert.Equal(["AMD", "NVDA"], _server.Current!.Subscribed.Order());
        Assert.Contains("token=sk_test_key", _server.Current.ConnectedUri!.Query, StringComparison.Ordinal);
        Assert.Equal("wss", _server.Current.ConnectedUri.Scheme);
    }

    [Fact]
    public async Task SetSymbols_WhileConnected_SendsSubscribeAndUnsubscribe()
    {
        await _client.SetSymbolsAsync(["NVDA", "AMD"], CancellationToken.None);
        _client.Start();
        await WaitFor(() => Count(ConnectionState.Connected) == 1);

        await _client.SetSymbolsAsync(["AMD", "MU"], CancellationToken.None);

        Assert.Equal(["AMD", "MU"], _server.Current!.Subscribed.Order());
    }

    [Fact]
    public async Task Trades_LatestPerSymbol_WithExchangeTime()
    {
        _client.Start();
        await WaitFor(() => _server.Current is not null);
        _server.Current!.Push("""{"type":"trade","data":[{"p":10.5,"s":"NVDA","t":1764514800000,"v":1},{"p":10.7,"s":"NVDA","t":1764514801000,"v":2},{"p":0,"s":"AMD","t":1764514801000,"v":2}]}""");
        _server.Current.Push("""{"type":"ping"}""");

        await WaitFor(() => _events.OfType<QuoteUpdated>().Any());

        var q = Assert.Single(_events.OfType<QuoteUpdated>());
        Assert.Equal(("NVDA", 10.7m), (q.Symbol, q.Price));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1764514801000), q.MarketTime);
    }

    [Fact]
    public async Task ServerDrop_ReconnectsWithBackoff_AndRestoresSubscriptions()
    {
        await _client.SetSymbolsAsync(["NVDA", "AMD"], CancellationToken.None);
        _client.Start();
        await WaitFor(() => Count(ConnectionState.Connected) == 1 && _server.Current!.Subscribed.Count == 2);

        _server.Current!.Close();

        await WaitFor(() => Count(ConnectionState.Connected) == 2);
        Assert.Equal(1, Count(ConnectionState.Reconnecting));
        Assert.Equal(2, _server.Connections.Count);
        Assert.Equal(["AMD", "NVDA"], _server.Current!.Subscribed.Order());
        Assert.NotNull(_events.OfType<ConnectionChanged>().First(c => c.State == ConnectionState.Reconnecting).RetryAt);
    }

    [Fact]
    public async Task IdleDuringOpenMarket_ForcesReconnect()
    {
        _marketOpen = true;
        _client.Start();

        await WaitFor(() => _server.Connections.Count >= 2);

        Assert.True(Count(ConnectionState.Reconnecting) >= 1);
    }

    [Fact]
    public async Task IdleWhileMarketClosed_KeepsConnection()
    {
        _client.Start();
        await WaitFor(() => Count(ConnectionState.Connected) == 1);

        await Task.Delay(800);

        Assert.Single(_server.Connections);
    }

    [Fact]
    public async Task Unauthorized_StopsWithoutRetry()
    {
        _server.ConnectError = WebSocketErrors.Unauthorized();
        _client.Start();

        await WaitFor(() => Count(ConnectionState.AuthFailed) == 1);
        await Task.Delay(300);

        Assert.Single(_server.Connections);
        Assert.Equal(0, Count(ConnectionState.Reconnecting));
        Assert.True(_client.IsStopped);
    }

    [Fact]
    public async Task ConnectFailure_RetriesUntilServerReturns()
    {
        _server.ConnectError = new System.Net.WebSockets.WebSocketException("connection refused");
        _client.Start();
        await WaitFor(() => _server.Connections.Count >= 2);

        _server.ConnectError = null;

        await WaitFor(() => Count(ConnectionState.Connected) == 1);
    }
}
