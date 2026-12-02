using System.Text.Json.Serialization;

namespace StockFloat.Data.Providers.Toss.Dtos;

// Toss Securities Open API (https://developers.tossinvest.com/). Decimals arrive as JSON strings ("152.69"); the
// context below reads them as numbers. Success bodies are {"result": ...}; errors are {"error": {...}} except on the
// OAuth endpoint, which uses the RFC 6749 {"error": "...", "error_description": "..."} shape.

/// <summary>POST /oauth2/token (client_credentials). Single active token per client: a new one revokes the old.</summary>
public sealed record TossTokenResponse(
    [property: JsonPropertyName("access_token")] string? AccessToken,
    [property: JsonPropertyName("token_type")] string? TokenType,
    [property: JsonPropertyName("expires_in")] long? ExpiresInSeconds);

public sealed record TossApiError(
    [property: JsonPropertyName("requestId")] string? RequestId,
    [property: JsonPropertyName("code")] string? Code,
    [property: JsonPropertyName("message")] string? Message);

public sealed record TossErrorResponse([property: JsonPropertyName("error")] TossApiError? Error);

public sealed record TossResponse<T>(
    [property: JsonPropertyName("result")] T? Result)
    where T : class;

/// <summary>GET /api/v1/prices — unknown symbols are silently omitted from the result.</summary>
public sealed record TossPrice(
    [property: JsonPropertyName("symbol")] string? Symbol,
    [property: JsonPropertyName("timestamp")] DateTimeOffset? Timestamp,
    [property: JsonPropertyName("lastPrice")] decimal? LastPrice,
    [property: JsonPropertyName("currency")] string? Currency);

/// <summary>GET /api/v1/stocks.</summary>
public sealed record TossStockInfo(
    [property: JsonPropertyName("symbol")] string? Symbol,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("englishName")] string? EnglishName,
    [property: JsonPropertyName("market")] string? Market,
    [property: JsonPropertyName("securityType")] string? SecurityType,
    [property: JsonPropertyName("status")] string? Status,
    [property: JsonPropertyName("currency")] string? Currency);

/// <summary>
/// One bar of GET /api/v1/candles. <c>1m</c>: timestamp is the bar END ([t-1m, t)). <c>1d</c>: local midnight of the
/// trading day (e.g. 14:00+09:00 for a New York day).
/// </summary>
public sealed record TossCandle(
    [property: JsonPropertyName("timestamp")] DateTimeOffset? Timestamp,
    [property: JsonPropertyName("openPrice")] decimal? Open,
    [property: JsonPropertyName("highPrice")] decimal? High,
    [property: JsonPropertyName("lowPrice")] decimal? Low,
    [property: JsonPropertyName("closePrice")] decimal? Close,
    [property: JsonPropertyName("volume")] decimal? Volume,
    [property: JsonPropertyName("currency")] string? Currency);

/// <summary>Candles newest first; <see cref="NextBefore"/> is the cursor for the next (older) page, null at the end.</summary>
public sealed record TossCandlePage(
    [property: JsonPropertyName("candles")] IReadOnlyList<TossCandle>? Candles,
    [property: JsonPropertyName("nextBefore")] DateTimeOffset? NextBefore);

[JsonSourceGenerationOptions(NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(TossTokenResponse))]
[JsonSerializable(typeof(TossErrorResponse))]
[JsonSerializable(typeof(TossResponse<List<TossPrice>>))]
[JsonSerializable(typeof(TossResponse<List<TossStockInfo>>))]
[JsonSerializable(typeof(TossResponse<TossCandlePage>))]
internal sealed partial class TossJsonContext : JsonSerializerContext;
