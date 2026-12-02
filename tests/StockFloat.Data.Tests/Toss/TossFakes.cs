using System.Net;
using System.Text.RegularExpressions;
using StockFloat.Data.Tests.Finnhub;

namespace StockFloat.Data.Tests.Toss;

/// <summary>A Toss-like REST server (shapes copied from real responses, 2026-12-01).</summary>
internal static partial class TossFakeRest
{
    public static int TokenRequests;

    /// <summary>symbol → (last price, timestamp, currency, name, market, type).</summary>
    public static readonly Dictionary<string, (string Price, string Time, string Currency, string Name, string Market, string Type)> Listings =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["NVDA"] = ("152.69", "2026-12-01T18:23:43.000+09:00", "USD", "엔비디아", "NASDAQ", "STOCK"),
            ["AMD"] = ("210.10", "2026-12-01T18:23:40.000+09:00", "USD", "AMD", "NASDAQ", "STOCK"),
            ["SOXL"] = ("40.75", "2026-12-01T18:24:45.000+09:00", "USD", "SOXL", "NYSE", "ETF"),
            ["005930"] = ("193300", "2026-12-01T15:59:30.000+09:00", "KRW", "삼성전자", "KOSPI", "STOCK"),
        };

    [GeneratedRegex("symbols?=([^&]+)")]
    private static partial Regex SymbolsParam();

    public static HttpResponseMessage Respond(HttpRequestMessage request)
    {
        var url = request.RequestUri!;
        var path = url.AbsolutePath;
        if (path.EndsWith("/oauth2/token", StringComparison.Ordinal))
        {
            Interlocked.Increment(ref TokenRequests);
            return FakeHttpHandler.Json("""{"access_token":"tok-toss-123","token_type":"Bearer","expires_in":86399}""");
        }

        if (request.Headers.Authorization?.Parameter != "tok-toss-123")
        {
            return Error(HttpStatusCode.Unauthorized, "invalid-token");
        }

        var symbols = Uri.UnescapeDataString(SymbolsParam().Match(url.Query).Groups[1].Value)
            .Split(',', StringSplitOptions.RemoveEmptyEntries);

        if (path.EndsWith("/api/v1/prices", StringComparison.Ordinal))
        {
            var items = symbols.Where(Listings.ContainsKey).Select(s =>
            {
                var l = Listings[s];
                return $$"""{"symbol":"{{s.ToUpperInvariant()}}","timestamp":"{{l.Time}}","lastPrice":"{{l.Price}}","currency":"{{l.Currency}}"}""";
            });
            return FakeHttpHandler.Json("""{"result":[""" + string.Join(',', items) + "]}");
        }

        if (path.EndsWith("/api/v1/stocks", StringComparison.Ordinal))
        {
            var items = symbols.Where(Listings.ContainsKey).Select(s =>
            {
                var l = Listings[s];
                return $$"""{"symbol":"{{s.ToUpperInvariant()}}","name":"{{l.Name}}","englishName":"X","market":"{{l.Market}}","securityType":"{{l.Type}}","status":"ACTIVE","currency":"{{l.Currency}}"}""";
            });
            return FakeHttpHandler.Json("""{"result":[""" + string.Join(',', items) + "]}");
        }

        if (path.EndsWith("/api/v1/candles", StringComparison.Ordinal))
        {
            var symbol = symbols.FirstOrDefault() ?? string.Empty;
            if (!Listings.TryGetValue(symbol, out var listing))
            {
                return Error(HttpStatusCode.NotFound, "stock-not-found");
            }

            return url.Query.Contains("interval=1d", StringComparison.Ordinal)
                ? DailyCandles(listing.Currency)
                : MinuteCandles(url.Query.Contains("before=", StringComparison.Ordinal));
        }

        return Error(HttpStatusCode.NotFound, "edge-blocked");
    }

    /// <summary>US: bars stamped at New York midnight (14:00 KST); KR: at KST midnight.</summary>
    private static HttpResponseMessage DailyCandles(string currency) => currency == "KRW"
        ? FakeHttpHandler.Json("""
            {"result":{"candles":[
              {"timestamp":"2026-12-01T00:00:00.000+09:00","openPrice":"192300","highPrice":"198700","lowPrice":"189200","closePrice":"193300","volume":"28594492","currency":"KRW"},
              {"timestamp":"2026-11-30T00:00:00.000+09:00","openPrice":"182600","highPrice":"191700","lowPrice":"181000","closePrice":"191100","volume":"35827592","currency":"KRW"}
            ],"nextBefore":"2026-11-27T00:00:00.000+09:00"}}
            """)
        : FakeHttpHandler.Json("""
            {"result":{"candles":[
              {"timestamp":"2026-12-01T14:00:00.000+09:00","openPrice":"152.7","highPrice":"153.09","lowPrice":"152.29","closePrice":"152.69","volume":"1043180","currency":"USD"},
              {"timestamp":"2026-11-30T14:00:00.000+09:00","openPrice":"147.32","highPrice":"153.467","lowPrice":"146.875","closePrice":"152.55","volume":"282858205","currency":"USD"},
              {"timestamp":"2026-11-27T14:00:00.000+09:00","openPrice":"151.895","highPrice":"151.98","lowPrice":"145.39","closePrice":"150.49","volume":"185759641","currency":"USD"}
            ],"nextBefore":"2026-11-26T14:00:00.000+09:00"}}
            """);

    /// <summary>
    /// Page 1: two bars of the current trading day (New York 2026-12-01 04:22/04:23). Page 2: one more bar of that day,
    /// then a bar from before 04:00 New York — the previous trading day — which must stop paging.
    /// </summary>
    private static HttpResponseMessage MinuteCandles(bool secondPage) => secondPage
        ? FakeHttpHandler.Json("""
            {"result":{"candles":[
              {"timestamp":"2026-12-01T18:21:00.000+09:00","openPrice":"152.9","highPrice":"152.9","lowPrice":"152.8","closePrice":"152.85","volume":"100","currency":"USD"},
              {"timestamp":"2026-12-01T17:59:00.000+09:00","openPrice":"151","highPrice":"151","lowPrice":"151","closePrice":"151","volume":"100","currency":"USD"}
            ],"nextBefore":"2026-12-01T17:58:00.000+09:00"}}
            """)
        : FakeHttpHandler.Json("""
            {"result":{"candles":[
              {"timestamp":"2026-12-01T18:23:00.000+09:00","openPrice":"152.8","highPrice":"152.81","lowPrice":"152.69","closePrice":"152.69","volume":"4731","currency":"USD"},
              {"timestamp":"2026-12-01T18:22:00.000+09:00","openPrice":"152.86","highPrice":"152.86","lowPrice":"152.75","closePrice":"152.8","volume":"2664","currency":"USD"}
            ],"nextBefore":"2026-12-01T18:21:00.000+09:00"}}
            """);

    public static HttpResponseMessage Error(HttpStatusCode status, string code) =>
        FakeHttpHandler.Json($$$"""{"error":{"requestId":"req-1","code":"{{{code}}}","message":"m"}}""", status);
}
