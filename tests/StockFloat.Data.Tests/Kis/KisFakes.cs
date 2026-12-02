using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using StockFloat.Data.Networking;
using StockFloat.Data.Tests.Finnhub;

namespace StockFloat.Data.Tests.Kis;

/// <summary>A KIS-like REST server: token/approval, US prices on fixed exchanges, overseas index minute charts.</summary>
internal static class KisFakeRest
{
    public static readonly Dictionary<string, string> Listings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["NVDA"] = "NAS",
        ["AMD"] = "NAS",
        ["SOXL"] = "AMS",
        ["IBM"] = "NYS",
    };

    public static int TokenRequests;

    public static HttpResponseMessage Respond(HttpRequestMessage request)
    {
        var url = request.RequestUri!.ToString();
        if (url.Contains("/oauth2/tokenP", StringComparison.Ordinal))
        {
            Interlocked.Increment(ref TokenRequests);
            return FakeHttpHandler.Json("""{"access_token":"tok-abc-123","access_token_token_expired":"2099-12-31 23:59:59","token_type":"Bearer","expires_in":86400}""");
        }

        if (url.Contains("/oauth2/Approval", StringComparison.Ordinal))
        {
            return FakeHttpHandler.Json("""{"approval_key":"approval-xyz-789"}""");
        }

        if (url.Contains("/quotations/price", StringComparison.Ordinal))
        {
            var exchange = Regex.Match(url, "EXCD=([A-Z]+)").Groups[1].Value;
            var symbol = Regex.Match(url, "SYMB=([^&]+)").Groups[1].Value;
            return Listings.TryGetValue(symbol, out var listed) && listed == exchange
                ? FakeHttpHandler.Json($$$"""{"rt_cd":"0","msg_cd":"MCA00000","msg1":"정상처리 되었습니다.","output":{"rsym":"D{{{exchange}}}{{{symbol}}}","zdiv":"4","base":"179.0000","pvol":"1000","last":"180.5000","sign":"2","diff":"1.5000","rate":"0.84","tvol":"123456","tamt":"0","ordy":"매수가능"}}""")
                : FakeHttpHandler.Json("""{"rt_cd":"0","msg_cd":"MCA00000","msg1":"정상처리 되었습니다.","output":{"rsym":"","zdiv":"","base":"","pvol":"","last":"","sign":"","diff":"","rate":"","tvol":"","tamt":"","ordy":""}}""");
        }

        if (url.Contains("inquire-time-indexchartprice", StringComparison.Ordinal))
        {
            var code = Regex.Match(url, "FID_INPUT_ISCD=([^&]+)").Groups[1].Value;
            return code is "COMP" or "NDX" or "SOX" or "SPX"
                ? FakeHttpHandler.Json("""
                    {"rt_cd":"0","msg_cd":"MCA00000","msg1":"정상처리 되었습니다.",
                     "output1":{"ovrs_nmix_prdy_vrss":"12.5","prdy_vrss_sign":"2","hts_kor_isnm":"필라델피아 반도체지수","prdy_ctrt":"0.20","ovrs_nmix_prdy_clpr":"6000.00","acml_vol":"0","ovrs_nmix_prpr":"6012.50"},
                     "output2":[
                       {"stck_bsop_date":"20261130","stck_cntg_hour":"093200","optn_prpr":"6010.00"},
                       {"stck_bsop_date":"20261130","stck_cntg_hour":"093100","optn_prpr":"6005.00"},
                       {"stck_bsop_date":"20261127","stck_cntg_hour":"155900","optn_prpr":"5999.00"}]}
                    """)
                : FakeHttpHandler.Json("""{"rt_cd":"1","msg_cd":"OPSQ0002","msg1":"없는 종목","output1":{},"output2":[]}""");
        }

        return FakeHttpHandler.Json("{}", HttpStatusCode.NotFound);
    }

    public static HttpResponseMessage Error(HttpStatusCode status, string code, string message) =>
        FakeHttpHandler.Json($$"""{"rt_cd":"1","msg_cd":"{{code}}","msg1":"{{message}}"}""", status);
}

/// <summary>Fake KIS WebSocket endpoint. Each connect creates a new <see cref="KisFakeWebSocket"/>.</summary>
internal sealed class KisFakeWebSocketServer
{
    public List<KisFakeWebSocket> Connections { get; } = [];

    public KisFakeWebSocket? Current => Connections.Count > 0 ? Connections[^1] : null;

    public Exception? ConnectError { get; set; }

    public TimeSpan? AutoTradeInterval { get; set; }

    public IWebSocketConnection Create()
    {
        var ws = new KisFakeWebSocket(this);
        Connections.Add(ws);
        return ws;
    }
}

internal sealed class KisFakeWebSocket(KisFakeWebSocketServer server) : IWebSocketConnection
{
    private readonly Channel<string> _incoming = Channel.CreateUnbounded<string>();
    private readonly CancellationTokenSource _cts = new();

    public List<string> Sent { get; } = [];

    public HashSet<string> Registered { get; } = [];

    public Task ConnectAsync(Uri uri, CancellationToken ct)
    {
        if (server.ConnectError is { } error)
        {
            throw error;
        }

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
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.TryGetProperty("body", out var body) && body.TryGetProperty("input", out var input))
                {
                    var key = input.GetProperty("tr_key").GetString()!;
                    if (doc.RootElement.GetProperty("header").GetProperty("tr_type").GetString() == "1")
                    {
                        Registered.Add(key);
                    }
                    else
                    {
                        Registered.Remove(key);
                    }
                }
            }
            catch (JsonException)
            {
            }
        }

        return Task.CompletedTask;
    }

    public void Push(string text) => _incoming.Writer.TryWrite(text);

    public void PushTrade(string trKey, decimal price) => Push(TradeFrame(trKey, price));

    public static string TradeFrame(string trKey, decimal price, int records = 1)
    {
        var one = new string[26];
        Array.Fill(one, "0");
        one[0] = trKey;
        one[1] = trKey[4..];
        one[4] = "20261130";
        one[5] = "100000";
        one[6] = "20261201";
        one[7] = "000000";
        one[11] = price.ToString(CultureInfo.InvariantCulture);
        one[20] = "5000";
        var body = string.Join('^', Enumerable.Repeat(string.Join('^', one), records));
        return "0|HDFSCNT0|" + records.ToString("000", CultureInfo.InvariantCulture) + "|" + body;
    }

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
                string[] keys;
                lock (Sent)
                {
                    keys = [.. Registered];
                }

                foreach (var k in keys)
                {
                    PushTrade(k, 100.25m);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
