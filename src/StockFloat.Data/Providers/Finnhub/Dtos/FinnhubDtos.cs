using System.Text.Json.Serialization;

namespace StockFloat.Data.Providers.Finnhub.Dtos;

/// <summary>GET /quote. Unknown symbols come back as all zeros.</summary>
public sealed record QuoteDto(
    [property: JsonPropertyName("c")] decimal? Current,
    [property: JsonPropertyName("d")] decimal? Change,
    [property: JsonPropertyName("dp")] decimal? ChangePercent,
    [property: JsonPropertyName("pc")] decimal? PreviousClose,
    [property: JsonPropertyName("t")] long? Timestamp);

public sealed record SearchItemDto(
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("displaySymbol")] string? DisplaySymbol,
    [property: JsonPropertyName("symbol")] string? Symbol,
    [property: JsonPropertyName("type")] string? Type);

/// <summary>GET /search.</summary>
public sealed record SearchDto(
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("result")] IReadOnlyList<SearchItemDto>? Result);

/// <summary>GET /stock/market-status?exchange=US. Session: pre-market | regular | post-market | null.</summary>
public sealed record MarketStatusDto(
    [property: JsonPropertyName("isOpen")] bool IsOpen,
    [property: JsonPropertyName("session")] string? Session,
    [property: JsonPropertyName("holiday")] string? Holiday);

public sealed record TradeDto(
    [property: JsonPropertyName("p")] decimal Price,
    [property: JsonPropertyName("s")] string Symbol,
    [property: JsonPropertyName("t")] long Timestamp,
    [property: JsonPropertyName("v")] decimal? Volume);

/// <summary>WebSocket message: {"type":"trade","data":[…]} | {"type":"ping"} | {"type":"error","msg":"…"}.</summary>
public sealed record StreamMessageDto(
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("data")] IReadOnlyList<TradeDto>? Data,
    [property: JsonPropertyName("msg")] string? Message);

[JsonSerializable(typeof(QuoteDto))]
[JsonSerializable(typeof(SearchDto))]
[JsonSerializable(typeof(MarketStatusDto))]
[JsonSerializable(typeof(StreamMessageDto))]
[JsonSerializable(typeof(string))]
internal sealed partial class FinnhubJsonContext : JsonSerializerContext;
