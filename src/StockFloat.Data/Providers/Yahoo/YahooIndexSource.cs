using System.Net;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Providers.Yahoo;

/// <summary>One index as read from Yahoo's chart endpoint: latest value, previous close and the day's minute bars.</summary>
public sealed record YahooIndexDay(
    string Symbol,
    decimal Price,
    decimal? PreviousClose,
    long? Volume,
    DateTimeOffset MarketTime,
    string? Name,
    IReadOnlyList<PricePoint> Intraday);

/// <summary>Result of one Yahoo request: a value, or a failure reason (never an invented price).</summary>
public sealed record YahooResult<T>(T? Value, string? Error, bool RateLimited = false)
    where T : class
{
    public bool Succeeded => Value is not null;
}

/// <summary>
/// US index quotes from Yahoo Finance's public chart endpoint (<c>/v8/finance/chart/^IXIC</c>). This is NOT an official
/// API: it needs no key, may change or be blocked without notice, and is meant for personal use. Only the five
/// standard indices are mapped; stocks always come from the main provider.
/// </summary>
public sealed class YahooIndexSource
{
    public const string SourceName = "Yahoo Finance";

    /// <summary>Internal index symbol → Yahoo symbol.</summary>
    public static readonly IReadOnlyDictionary<string, string> IndexSymbols =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["IXIC"] = "^IXIC",
            ["NDX"] = "^NDX",
            ["SOX"] = "^SOX",
            ["SPX"] = "^GSPC",
            ["DJI"] = "^DJI",
        };

    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) StockFloat";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DefaultRateLimitPause = TimeSpan.FromMinutes(1);

    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Uri _base;
    private readonly TimeSpan _cacheFor;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (DateTimeOffset At, YahooIndexDay Day)> _cache = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;

    public YahooIndexSource(HttpClient http, TimeProvider time, Uri? baseUri = null, TimeSpan? cacheFor = null, ILogger? logger = null)
    {
        _http = http;
        _time = time;
        _base = baseUri ?? new Uri("https://query1.finance.yahoo.com/");
        _cacheFor = cacheFor ?? TimeSpan.FromSeconds(5);
        _logger = logger ?? NullLogger.Instance;
    }

    public static bool Supports(string symbol) => IndexSymbols.ContainsKey(symbol);

    /// <summary>Latest value and today's minute bars. Results are shared for a few seconds so snapshot, poll and chart
    /// requests for the same index cost one HTTP call.</summary>
    public async Task<YahooResult<YahooIndexDay>> GetDayAsync(string symbol, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_cache.TryGetValue(symbol, out var cached) && now - cached.At < _cacheFor)
            {
                return new(cached.Day, null);
            }
        }

        var json = await GetChartAsync(symbol, "1d", "1m", ct).ConfigureAwait(false);
        if (json.Value is null)
        {
            return new(null, json.Error, json.RateLimited);
        }

        var day = ParseDay(symbol, json.Value);
        if (day is null)
        {
            return new(null, "Yahoo Finance returned no value");
        }

        lock (_gate)
        {
            _cache[symbol] = (now, day);
        }

        return new(day, null);
    }

    /// <summary>Multi-day history for the detail chart; null for ranges served from the live intraday series.</summary>
    public async Task<IReadOnlyList<PricePoint>?> GetHistoryAsync(string symbol, ChartRange range, CancellationToken ct)
    {
        (string Range, string Interval)? query = range switch
        {
            ChartRange.Week => ("5d", "5m"),
            ChartRange.Month => ("1mo", "1d"),
            ChartRange.ThreeMonths => ("3mo", "1d"),
            ChartRange.Year => ("1y", "1d"),
            ChartRange.TwoYears => ("2y", "1d"),
            ChartRange.All => ("max", "1wk"),
            _ => null,
        };
        if (query is not { } q)
        {
            return null;
        }

        var json = await GetChartAsync(symbol, q.Range, q.Interval, ct).ConfigureAwait(false);
        return json.Value is { } text && TryGetResult(text, out var result) ? ReadBars(result) : [];
    }

    internal static YahooIndexDay? ParseDay(string symbol, string json)
    {
        if (!TryGetResult(json, out var result) || !result.TryGetProperty("meta", out var meta)
            || Decimal(meta, "regularMarketPrice") is not { } price || price <= 0m
            || Long(meta, "regularMarketTime") is not { } time)
        {
            return null;
        }

        return new YahooIndexDay(
            symbol,
            price,
            Decimal(meta, "previousClose") ?? Decimal(meta, "chartPreviousClose"),
            Long(meta, "regularMarketVolume") is > 0 and var volume ? volume : null, // 0 means "not reported"
            DateTimeOffset.FromUnixTimeSeconds(time),
            String(meta, "longName") ?? String(meta, "shortName"),
            ReadBars(result));
    }

    private async Task<YahooResult<string>> GetChartAsync(string symbol, string range, string interval, CancellationToken ct)
    {
        if (!IndexSymbols.TryGetValue(symbol, out var yahooSymbol))
        {
            return new(null, "Not a Yahoo index");
        }

        if (_time.GetUtcNow() < _pausedUntil)
        {
            return new(null, "Yahoo Finance rate limit", RateLimited: true);
        }

        var url = new Uri(_base, "v8/finance/chart/" + Uri.EscapeDataString(yahooSymbol)
                                 + "?range=" + range + "&interval=" + interval + "&includePrePost=false");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            using var response = await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var wait = response.Headers.RetryAfter?.Delta ?? DefaultRateLimitPause;
                _pausedUntil = _time.GetUtcNow() + wait;
                _logger.LogWarning("Yahoo Finance rate limited; pausing index requests for {Wait}", wait);
                return new(null, "Yahoo Finance rate limit", RateLimited: true);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new(null, $"Yahoo Finance HTTP {(int)response.StatusCode}");
            }

            return new(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false), null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(null, "Yahoo Finance timeout");
        }
        catch (HttpRequestException ex)
        {
            return new(null, "Yahoo Finance: " + ex.Message);
        }
    }

    private static bool TryGetResult(string json, out JsonElement result)
    {
        result = default;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("chart", out var chart)
                && chart.TryGetProperty("result", out var results)
                && results.ValueKind == JsonValueKind.Array && results.GetArrayLength() > 0)
            {
                result = results[0].Clone();
                return true;
            }
        }
        catch (JsonException)
        {
        }

        return false;
    }

    /// <summary>Close prices with their bar times; bars without a close (null) are skipped, never zero-filled.</summary>
    private static List<PricePoint> ReadBars(JsonElement result)
    {
        var points = new List<PricePoint>();
        if (!result.TryGetProperty("timestamp", out var times) || times.ValueKind != JsonValueKind.Array
            || !result.TryGetProperty("indicators", out var indicators)
            || !indicators.TryGetProperty("quote", out var quotes) || quotes.ValueKind != JsonValueKind.Array
            || quotes.GetArrayLength() == 0 || !quotes[0].TryGetProperty("close", out var closes)
            || closes.ValueKind != JsonValueKind.Array)
        {
            return points;
        }

        var volumes = quotes[0].TryGetProperty("volume", out var v) && v.ValueKind == JsonValueKind.Array ? v : default;
        var hasVolumes = volumes.ValueKind == JsonValueKind.Array && volumes.GetArrayLength() >= closes.GetArrayLength();

        var opens = Series(quotes[0], "open", closes.GetArrayLength());
        var highs = Series(quotes[0], "high", closes.GetArrayLength());
        var lows = Series(quotes[0], "low", closes.GetArrayLength());

        var count = Math.Min(times.GetArrayLength(), closes.GetArrayLength());
        for (var i = 0; i < count; i++)
        {
            if (closes[i].ValueKind == JsonValueKind.Number && closes[i].TryGetDecimal(out var close) && close > 0m
                && times[i].TryGetInt64(out var t))
            {
                // Yahoo reports 0 for indices without volume data (e.g. ^SOX): that means "unknown", not "no trades".
                long? volume = hasVolumes && volumes[i].ValueKind == JsonValueKind.Number && volumes[i].TryGetInt64(out var vol) && vol > 0
                    ? vol
                    : null;
                points.Add(new PricePoint(DateTimeOffset.FromUnixTimeSeconds(t), Math.Round(close, 2), volume,
                    Price(opens, i), Price(highs, i), Price(lows, i)));
            }
        }

        return points;

        static JsonElement Series(JsonElement quote, string name, int length) =>
            quote.TryGetProperty(name, out var values) && values.ValueKind == JsonValueKind.Array && values.GetArrayLength() >= length
                ? values
                : default;

        static decimal? Price(JsonElement series, int i) =>
            series.ValueKind == JsonValueKind.Array && series[i].ValueKind == JsonValueKind.Number
            && series[i].TryGetDecimal(out var value) && value > 0m
                ? Math.Round(value, 2)
                : null;
    }

    private static decimal? Decimal(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) ? d : null;

    private static long? Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l) ? l : null;

    private static string? String(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
}
