using System.Globalization;
using System.Text.Json.Serialization;

namespace StockFloat.Data.Providers.Kis.Dtos;

// KIS returns every number as a string ("" when unknown). Parse with KisNumber.

/// <summary>Fields present on every KIS response (success or error).</summary>
public record KisResponseBase
{
    [JsonPropertyName("rt_cd")] public string? ReturnCode { get; init; }
    [JsonPropertyName("msg_cd")] public string? MessageCode { get; init; }
    [JsonPropertyName("msg1")] public string? Message { get; init; }

    // OAuth endpoints report errors with these instead.
    [JsonPropertyName("error_code")] public string? ErrorCode { get; init; }
    [JsonPropertyName("error_description")] public string? ErrorDescription { get; init; }

    [JsonIgnore] public string? Code => MessageCode ?? ErrorCode;

    [JsonIgnore] public bool IsOk => ReturnCode is null or "0";
}

/// <summary>POST /oauth2/tokenP.</summary>
public sealed record KisTokenResponse : KisResponseBase
{
    [JsonPropertyName("access_token")] public string? AccessToken { get; init; }

    /// <summary>"yyyy-MM-dd HH:mm:ss" in Korea time.</summary>
    [JsonPropertyName("access_token_token_expired")] public string? ExpiresAtKst { get; init; }

    [JsonPropertyName("expires_in")] public long? ExpiresInSeconds { get; init; }
}

/// <summary>POST /oauth2/Approval (WebSocket approval key).</summary>
public sealed record KisApprovalResponse : KisResponseBase
{
    [JsonPropertyName("approval_key")] public string? ApprovalKey { get; init; }
}

/// <summary>[해외주식] 현재체결가 HHDFS00000300 — output.</summary>
public sealed record KisPriceOutput(
    [property: JsonPropertyName("rsym")] string? RealtimeSymbol,
    [property: JsonPropertyName("base")] string? PreviousClose,
    [property: JsonPropertyName("last")] string? Last,
    [property: JsonPropertyName("tvol")] string? Volume,
    [property: JsonPropertyName("ordy")] string? Orderable);

public sealed record KisPriceResponse : KisResponseBase
{
    [JsonPropertyName("output")] public KisPriceOutput? Output { get; init; }
}

/// <summary>[해외주식] 해외지수분봉조회 FHKST03030200 — output1 (current state).</summary>
public sealed record KisIndexSummary(
    [property: JsonPropertyName("ovrs_nmix_prpr")] string? Price,
    [property: JsonPropertyName("ovrs_nmix_prdy_clpr")] string? PreviousClose,
    [property: JsonPropertyName("acml_vol")] string? Volume,
    [property: JsonPropertyName("hts_kor_isnm")] string? Name);

/// <summary>output2 — one minute bar.</summary>
public sealed record KisIndexBar(
    [property: JsonPropertyName("stck_bsop_date")] string? Date,
    [property: JsonPropertyName("stck_cntg_hour")] string? Time,
    [property: JsonPropertyName("optn_prpr")] string? Price);

public sealed record KisIndexChartResponse : KisResponseBase
{
    [JsonPropertyName("output1")] public KisIndexSummary? Summary { get; init; }
    [JsonPropertyName("output2")] public IReadOnlyList<KisIndexBar>? Bars { get; init; }
}

/// <summary>WebSocket control message (subscribe ack, PINGPONG, errors).</summary>
public sealed record KisStreamControl(
    [property: JsonPropertyName("header")] KisStreamControlHeader? Header,
    [property: JsonPropertyName("body")] KisStreamControlBody? Body);

public sealed record KisStreamControlHeader(
    [property: JsonPropertyName("tr_id")] string? TrId,
    [property: JsonPropertyName("tr_key")] string? TrKey);

public sealed record KisStreamControlBody(
    [property: JsonPropertyName("rt_cd")] string? ReturnCode,
    [property: JsonPropertyName("msg_cd")] string? MessageCode,
    [property: JsonPropertyName("msg1")] string? Message);

public sealed record KisStreamRequest(
    [property: JsonPropertyName("header")] KisStreamRequestHeader Header,
    [property: JsonPropertyName("body")] KisStreamRequestBody Body);

public sealed record KisStreamRequestHeader(
    [property: JsonPropertyName("approval_key")] string ApprovalKey,
    [property: JsonPropertyName("custtype")] string CustomerType,
    [property: JsonPropertyName("tr_type")] string TrType,
    [property: JsonPropertyName("content-type")] string ContentType);

public sealed record KisStreamRequestBody([property: JsonPropertyName("input")] KisStreamRequestInput Input);

public sealed record KisStreamRequestInput(
    [property: JsonPropertyName("tr_id")] string TrId,
    [property: JsonPropertyName("tr_key")] string TrKey);

public sealed record KisTokenRequest(
    [property: JsonPropertyName("grant_type")] string GrantType,
    [property: JsonPropertyName("appkey")] string AppKey,
    [property: JsonPropertyName("appsecret")] string AppSecret);

/// <summary>The approval endpoint names the secret "secretkey" (unlike tokenP).</summary>
public sealed record KisApprovalRequest(
    [property: JsonPropertyName("grant_type")] string GrantType,
    [property: JsonPropertyName("appkey")] string AppKey,
    [property: JsonPropertyName("secretkey")] string SecretKey);

[JsonSerializable(typeof(KisResponseBase))]
[JsonSerializable(typeof(KisTokenResponse))]
[JsonSerializable(typeof(KisApprovalResponse))]
[JsonSerializable(typeof(KisPriceResponse))]
[JsonSerializable(typeof(KisIndexChartResponse))]
[JsonSerializable(typeof(KisStreamControl))]
[JsonSerializable(typeof(KisStreamRequest))]
[JsonSerializable(typeof(KisTokenRequest))]
[JsonSerializable(typeof(KisApprovalRequest))]
internal sealed partial class KisJsonContext : JsonSerializerContext;

public static class KisNumber
{
    /// <summary>Parses a KIS numeric string; empty, malformed, zero or negative → null (FR-017: unknown is never 0).</summary>
    public static decimal? PositiveOrNull(string? text) =>
        decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0m ? value : null;

    public static long? LongOrNull(string? text) =>
        decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value >= 0m && value <= long.MaxValue
            ? (long)value
            : null;
}
