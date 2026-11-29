using System.Globalization;
using StockFloat.App.Localization;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;

namespace StockFloat.App.ViewModels;

/// <summary>Number formatting for rows (ui-contract): thousands separators, 2 dp, explicit sign, N/A / ERR for missing values.</summary>
public static class QuoteFormatter
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Price(Quote q)
    {
        if (q.Price is not { } p)
        {
            return MissingValue(q);
        }

        return q.Kind == InstrumentKind.Index ? p.ToString("N2", Inv) : "$" + p.ToString("N2", Inv);
    }

    public static string MissingValue(Quote q) => q.IsUnsupported ? "N/A" : q.DataStatus == QuoteDataStatus.Error ? "ERR" : "—";

    public static string Change(decimal? change) => change switch
    {
        null => string.Empty,
        > 0m => "+" + change.Value.ToString("N2", Inv),
        _ => change.Value.ToString("N2", Inv),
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
