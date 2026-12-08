using System.Globalization;
using StockFloat.App.Localization;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;

namespace StockFloat.App.ViewModels;

/// <summary>
/// Number formatting for rows (ui-contract): thousands separators, explicit sign, N/A / ERR for missing values.
/// US dollars: "$" and 2 dp. Korean won: "₩" and no decimals. Indices: 2 dp, no symbol.
/// </summary>
public static class QuoteFormatter
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Price(Quote q)
    {
        if (q.Price is not { } p)
        {
            return MissingValue(q);
        }

        return q.Kind == InstrumentKind.Index ? p.ToString("N2", Inv) : Money(p, q.Currency);
    }

    public static bool IsWon(string? currency) => string.Equals(currency, "KRW", StringComparison.OrdinalIgnoreCase);

    /// <summary>Number without currency symbol: 0 dp for won, 2 dp otherwise.</summary>
    public static string Number(decimal value, string? currency) =>
        IsWon(currency) ? Math.Round(value, 0, MidpointRounding.AwayFromZero).ToString("N0", Inv) : value.ToString("N2", Inv);

    /// <summary>"$183.38" / "₩193,300".</summary>
    public static string Money(decimal value, string? currency) => (IsWon(currency) ? "₩" : "$") + Number(value, currency);

    public static string MissingValue(Quote q) => q.IsUnsupported ? "N/A" : q.DataStatus == QuoteDataStatus.Error ? "ERR" : "—";

    public static string Change(decimal? change, string? currency = null) => change switch
    {
        null => string.Empty,
        > 0m => "+" + Number(change.Value, currency),
        _ => Number(change.Value, currency),
    };

    public static string Percent(decimal? percent) => percent switch
    {
        null => string.Empty,
        > 0m => "+" + percent.Value.ToString("0.00", Inv) + "%",
        _ => percent.Value.ToString("0.00", Inv) + "%",
    };

    public static string Glyph(Quote q) => !q.HasValue || q.Change is null
        ? string.Empty
        : q.Direction switch
        {
            PriceDirection.Up => "▲",
            PriceDirection.Down => "▼",
            _ => "■",
        };

    public static string Volume(long? volume) => volume switch
    {
        null => "—",
        >= 1_000_000_000 => (volume.Value / 1_000_000_000d).ToString("0.0", Inv) + "B",
        >= 1_000_000 => (volume.Value / 1_000_000d).ToString("0.0", Inv) + "M",
        >= 1_000 => (volume.Value / 1_000d).ToString("0.0", Inv) + "K",
        _ => volume.Value.ToString(Inv),
    };

    /// <summary>
    /// Per-row badge. Live/Delayed is a property of the data source and is shown once in the header
    /// (see MainViewModel.FeedLabel); rows only flag exceptions (Stale).
    /// </summary>
    public static string? Badge(Quote q) => q.DataStatus == QuoteDataStatus.Stale ? L.Get("Badge.Stale") : null;

    public static string StatusName(Quote q) => L.Get(q.IsUnsupported ? "Quote.NotSupported" : q.DataStatus switch
    {
        QuoteDataStatus.Live => "Quote.Live",
        QuoteDataStatus.Delayed => "Quote.Delayed",
        QuoteDataStatus.Stale => "Quote.Stale",
        QuoteDataStatus.Error => "Quote.Error",
        _ => q.HasValue ? "Quote.Unavailable" : "Quote.Waiting",
    });

    private static Localizer L => Localizer.Current;

    public static string Time(DateTimeOffset? marketTime) =>
        marketTime is { } t ? t.ToString("HH:mm:ss", Inv) : "—";
}
