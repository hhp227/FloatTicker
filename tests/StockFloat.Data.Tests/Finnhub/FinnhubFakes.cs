using System.Globalization;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using StockFloat.Data.Networking;

namespace StockFloat.Data.Tests.Finnhub;

internal sealed class FakeHttpHandler : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    public Func<HttpRequestMessage, HttpResponseMessage> Responder { get; set; } = _ => Json("{}");

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    /// <summary>A Finnhub-like server: quotes for known tickers, zeros for unknown, a small search index.</summary>
    public static HttpResponseMessage Default(HttpRequestMessage request)
    {
        var url = request.RequestUri!.ToString();
        var symbol = Regex.Match(url, "symbol=([^&]+)").Groups[1].Value;
        if (url.Contains("/quote", StringComparison.Ordinal))
        {
            return symbol is "NVDA" or "AMD" or "SOXL"
                ? Json("""{"c":180.5,"d":1.5,"dp":0.84,"h":181,"l":178,"o":179,"pc":179,"t":1764514800}""")
                : Json("""{"c":0,"d":null,"dp":null,"h":0,"l":0,"o":0,"pc":0,"t":0}""");
        }

        if (url.Contains("/search", StringComparison.Ordinal))
        {
            return Json("""{"count":3,"result":[{"description":"NVIDIA CORP","displaySymbol":"NVDA","symbol":"NVDA","type":"Common Stock"},{"description":"NVIDIA CORP","displaySymbol":"NVDA.MX","symbol":"NVDA.MX","type":"Common Stock"},{"description":"Some Warrant","displaySymbol":"NVDW","symbol":"NVDW","type":"Warrant"}]}""");
        }

        if (url.Contains("market-status", StringComparison.Ordinal))
        {
            return Json("""{"exchange":"US","holiday":null,"isOpen":true,"session":"regular","t":1764514800,"timezone":"America/New_York"}""");
        }

        return Json("{}", HttpStatusCode.NotFound);
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(Responder(request));
    }
}

/// <summary>Fake Finnhub WebSocket endpoint. Each connect creates a new <see cref="FakeWebSocket"/>.</summary>
internal sealed class FakeWebSocketServer
{
    public List<FakeWebSocket> Connections { get; } = [];

    public FakeWebSocket? Current => Connections.Count > 0 ? Connections[^1] : null;

    /// <summary>When set, the next connect attempts throw this.</summary>
    public Exception? ConnectError { get; set; }

    /// <summary>Push a trade for every subscribed symbol at this interval (null = off).</summary>
    public TimeSpan? AutoTradeInterval { get; set; }

    public IWebSocketConnection Create()
    {
        var ws = new FakeWebSocket(this);
        Connections.Add(ws);
        return ws;
    }
}

internal sealed class FakeWebSocket(FakeWebSocketServer server) : IWebSocketConnection
{
    private readonly Channel<string> _incoming = Channel.CreateUnbounded<string>();
    private readonly CancellationTokenSource _cts = new();

    public Uri? ConnectedUri { get; private set; }
    public List<string> Sent { get; } = [];
    public HashSet<string> Subscribed { get; } = [];

    public Task ConnectAsync(Uri uri, CancellationToken ct)
    {
        if (server.ConnectError is { } error)
        {
            throw error;
        }

        ConnectedUri = uri;
        if (server.AutoTradeInterval is { } interval)
        {
            _ = PumpAsync(interval, _cts.Token);
        }

        return Task.CompletedTask;
    }

    public Task SendAsync(string text, CancellationToken ct)
    {
        lock (Sent)
        {
            Sent.Add(text);
            var m = Regex.Match(text, "\"type\":\"(subscribe|unsubscribe)\",\"symbol\":\"([^\"]+)\"");
            if (m.Success)
            {
                if (m.Groups[1].Value == "subscribe")
                {
                    Subscribed.Add(m.Groups[2].Value);
                }
                else
                {
                    Subscribed.Remove(m.Groups[2].Value);
                }
            }
        }

        return Task.CompletedTask;
    }

    public void Push(string text) => _incoming.Writer.TryWrite(text);

    public void PushTrade(string symbol, decimal price, long ms = 1764514800000) =>
        Push($$"""{"type":"trade","data":[{"p":{{price.ToString(CultureInfo.InvariantCulture)}},"s":"{{symbol}}","t":{{ms}},"v":10}]}""");

    /// <summary>Server-side close (connection drop).</summary>
    public void Close() => _incoming.Writer.TryComplete();

    public async IAsyncEnumerable<string> ReceiveAsync([EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var m in _incoming.Reader.ReadAllAsync(ct))
        {
            yield return m;
        }
    }

    public ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _incoming.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }

    private async Task PumpAsync(TimeSpan interval, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(interval, ct);
                string[] symbols;
                lock (Sent)
                {
                    symbols = [.. Subscribed];
                }

                foreach (var s in symbols)
                {
                    PushTrade(s, 100.25m);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}

internal static class WebSocketErrors
{
    public static WebSocketException Unauthorized() =>
        new(WebSocketError.NotAWebSocket, "The server returned status code '401' when status code '101' was expected.");
}
