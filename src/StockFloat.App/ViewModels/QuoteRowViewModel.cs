using CommunityToolkit.Mvvm.ComponentModel;
using StockFloat.App.Localization;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;
using StockFloat.Domain.Services;

namespace StockFloat.App.ViewModels;

/// <summary>One line in the window. <see cref="Apply"/> only raises PropertyChanged for values that changed (constitution III).</summary>
public sealed partial class QuoteRowViewModel : ObservableObject
{
    private readonly MarketSessionCalculator _clock;

    public QuoteRowViewModel(Instrument instrument, MarketSessionCalculator clock)
    {
        _clock = clock;
        Symbol = instrument.Symbol;
        Kind = instrument.Kind;
        DisplayName = instrument.Kind == InstrumentKind.Index ? instrument.Name ?? instrument.Symbol : instrument.Symbol;
        Quote = Quote.Empty(instrument);
        PriceText = QuoteFormatter.MissingValue(Quote);
        Subtitle = IndexFullName(instrument.Symbol) ?? instrument.Name ?? string.Empty;
        Title = Subtitle.Length > 0 ? Subtitle : Symbol;
        TickerExpanded = Symbol;
    }

    public string Symbol { get; }

    public InstrumentKind Kind { get; }

    /// <summary>Short label: index short name or ticker.</summary>
    public string DisplayName { get; }

    public Quote Quote { get; private set; }

    [ObservableProperty] public partial string? Name { get; private set; }
    [ObservableProperty] public partial string PriceText { get; private set; }
    [ObservableProperty] public partial string ChangeText { get; private set; } = string.Empty;
    [ObservableProperty] public partial string ChangePercentText { get; private set; } = string.Empty;
    [ObservableProperty] public partial string DirectionGlyph { get; private set; } = string.Empty;
    [ObservableProperty] public partial PriceDirection Direction { get; private set; }
    [ObservableProperty] public partial bool HasValue { get; private set; }
    [ObservableProperty] public partial string? StatusBadge { get; private set; }
    [ObservableProperty] public partial bool IsDimmed { get; private set; }
    [ObservableProperty] public partial string UpdatedText { get; private set; } = "—";
    [ObservableProperty] public partial string VolumeText { get; private set; } = "—";
    [ObservableProperty] public partial string ToolTipText { get; private set; } = string.Empty;

    /// <summary>Second line, left (mini): company / index full name.</summary>
    [ObservableProperty] public partial string Subtitle { get; private set; } = string.Empty;

    /// <summary>Widget row/card first line: company or index name; the ticker until the name is known.</summary>
    [ObservableProperty] public partial string Title { get; private set; } = string.Empty;

    /// <summary>Widget row second line, left (expanded): ticker · volume · receive time.</summary>
    [ObservableProperty] public partial string TickerExpanded { get; private set; } = string.Empty;

    /// <summary>Intraday points for the mini chart (US8).</summary>
    [ObservableProperty] public partial IReadOnlyList<PricePoint>? History { get; private set; }

    /// <summary>Previous close, drawn as the dashed chart baseline.</summary>
    [ObservableProperty] public partial decimal? Baseline { get; private set; }

    [ObservableProperty] public partial bool HasChart { get; private set; }

    /// <summary>Chart card footer, e.g. "since 09:31 ET" so observed-only charts are not mistaken for a full day.</summary>
    [ObservableProperty] public partial string ChartCaption { get; private set; } = string.Empty;

    /// <summary>Second line, right: "+3.79  +2.11%".</summary>
    [ObservableProperty] public partial string ChangeSummaryText { get; private set; } = string.Empty;

    /// <summary>The user's average cost for this symbol (watchlist only); null when not set.</summary>
    public decimal? AverageCost { get; private set; }

    /// <summary>"Avg +12.34%" — current price vs. the user's average cost; empty when no cost or no price.</summary>
    [ObservableProperty] public partial string CostReturnText { get; private set; } = string.Empty;

    [ObservableProperty] public partial PriceDirection CostDirection { get; private set; }

    public void SetAverageCost(decimal? averageCost)
    {
        AverageCost = averageCost is > 0m ? averageCost : null;
        UpdateCostReturn();
    }

    public void Apply(Quote quote)
    {
        Quote = quote;
        Baseline = quote.PreviousClose;
        Name = Kind == InstrumentKind.Index ? null : quote.Name; // index label already is the name
        PriceText = QuoteFormatter.Price(quote);
        ChangeText = quote.HasValue ? QuoteFormatter.Change(quote.Change, quote.Currency) : string.Empty;
        ChangePercentText = quote.HasValue ? QuoteFormatter.Percent(quote.ChangePercent) : string.Empty;
        DirectionGlyph = QuoteFormatter.Glyph(quote);
        Direction = quote.Direction;
        HasValue = quote.HasValue;
        StatusBadge = QuoteFormatter.Badge(quote);
        IsDimmed = quote.DataStatus is QuoteDataStatus.Stale or QuoteDataStatus.Unavailable or QuoteDataStatus.Error;
        UpdatedText = QuoteFormatter.Time(quote.UpdatedAt is { } u ? _clock.ToMarketTime(u) : null);
        VolumeText = QuoteFormatter.Volume(quote.Volume);
        ToolTipText = BuildToolTip(quote);

        var name = Kind == InstrumentKind.Index ? IndexFullName(Symbol) ?? DisplayName : quote.Name ?? string.Empty;
        Subtitle = name;
        Title = name.Length > 0 ? name : Symbol;
        var details = new List<string> { Symbol };

        if (quote.Volume is not null)
        {
            details.Add(L.Format("Quote.Volume", VolumeText));
        }

        if (quote.UpdatedAt is not null)
        {
            details.Add(UpdatedText + " ET");
        }

        TickerExpanded = string.Join(" · ", details);
        ChangeSummaryText = quote.HasValue && quote.Change is not null
            ? ChangeText + "  " + ChangePercentText
            : quote.HasValue ? string.Empty : QuoteFormatter.StatusName(quote);
        UpdateCostReturn();
    }

    private void UpdateCostReturn()
    {
        if (AverageCost is { } cost && Quote.Price is { } price)
        {
            var diff = price - cost;
            CostDirection = diff switch { > 0m => PriceDirection.Up, < 0m => PriceDirection.Down, _ => PriceDirection.Flat };
            CostReturnText = L.Get("Detail.AvgShort") + " " + QuoteFormatter.Percent(Math.Round(diff / cost * 100m, 2));
        }
        else
        {
            CostDirection = PriceDirection.Flat;
            CostReturnText = string.Empty;
        }
    }

    /// <summary>Re-renders all text after a language change.</summary>
    public void Relocalize()
    {
        Apply(Quote);
        UpdateChartCaption();
    }

    public void SetHistory(IReadOnlyList<PricePoint> history)
    {
        if (History is { } current && current.Count == history.Count
            && (history.Count == 0 || (current[^1] == history[^1] && current[0] == history[0])))
        {
            return; // unchanged — skip re-render
        }

        History = history;
        HasChart = history.Count >= 2;
        UpdateChartCaption();
    }

    private static Localizer L => Localizer.Current;

    private static string? IndexFullName(string symbol)
    {
        var name = L.Get("Index." + symbol.ToUpperInvariant());
        return name.StartsWith("Index.", StringComparison.Ordinal) ? null : name;
    }

    private void UpdateChartCaption() =>
        ChartCaption = History is { Count: >= 2 } h
            ? L.Format("Chart.Since", _clock.ToMarketTime(h[0].Time).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture))
            : L.Get("Chart.Collecting");

    private string BuildToolTip(Quote q)
    {
        var title = Kind == InstrumentKind.Index ? IndexFullName(Symbol) : q.Name;
        var lines = new List<string> { title is { Length: > 0 } n ? $"{Symbol} · {n}" : Symbol, L.Format("Quote.Status", QuoteFormatter.StatusName(q)) };
        if (q.UpdatedAt is { } u)
        {
            lines.Add(L.Format("Quote.Received", QuoteFormatter.Time(_clock.ToMarketTime(u))));
        }

        if (q.MarketTime is { } m)
        {
            lines.Add(L.Format("Quote.ExchangeTime", QuoteFormatter.Time(_clock.ToMarketTime(m))));
        }

        if (q.PreviousClose is { } pc)
        {
            lines.Add(L.Format("Quote.PrevClose", QuoteFormatter.Number(pc, q.Currency)));
        }

        if (q.Source is { Length: > 0 } source)
        {
            lines.Add(L.Format("Quote.Source", source));
        }

        if (q.ErrorReason is { Length: > 0 } reason)
        {
            lines.Add(reason);
        }

        return string.Join(Environment.NewLine, lines);
    }
}
