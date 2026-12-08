using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockFloat.App.Localization;
using StockFloat.App.Services;
using StockFloat.Data.Services;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;
using StockFloat.Domain.Services;

namespace StockFloat.App.ViewModels;

/// <summary>
/// Detail chart popup for one row. Wraps the live <see cref="QuoteRowViewModel"/> (so price and chart update with
/// the main window), derives the intraday open/high/low from the observed history and manages the user's average
/// cost (stored on the watchlist item) with the current return against it.
/// </summary>
public sealed partial class ChartDetailViewModel : ObservableObject, IDisposable
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly SettingsService _settings;
    private readonly MarketDataService _market;
    private readonly MarketSessionCalculator _clock;
    private IReadOnlyList<PricePoint>? _loaded;
    private CancellationTokenSource? _loadCts;

    public ChartDetailViewModel(QuoteRowViewModel row, MarketSessionCalculator clock, SettingsService settings, MarketDataService market)
    {
        Row = row;
        Zone = clock.Zone;
        _clock = clock;
        _settings = settings;
        _market = market;
        Ranges =
        [
            new(ChartRange.Hour, "Range.Hour"),
            new(ChartRange.Day, "Range.Day"),
            new(ChartRange.Week, "Range.Week"),
            new(ChartRange.Month, "Range.Month"),
            new(ChartRange.ThreeMonths, "Range.ThreeMonths"),
            new(ChartRange.Year, "Range.Year"),
            new(ChartRange.All, "Range.All"),
        ];
        Ranges[1].IsSelected = true;
        var item = FindItem();
        SupportsAverageCost = item is not null;
        AverageCost = item?.AverageCost;
        row.PropertyChanged += OnRowChanged;
        Recompute();
        UpdateChart();
    }

    public QuoteRowViewModel Row { get; }

    /// <summary>Market time zone for the chart's time axis.</summary>
    public TimeZoneInfo? Zone { get; }

    /// <summary>Only watchlist stocks/ETFs can hold an average cost (not indices).</summary>
    public bool SupportsAverageCost { get; }

    [ObservableProperty] public partial string OpenText { get; private set; } = "—";
    [ObservableProperty] public partial string HighText { get; private set; } = "—";
    [ObservableProperty] public partial string LowText { get; private set; } = "—";
    [ObservableProperty] public partial string PrevCloseText { get; private set; } = "—";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAverageCost))]
    [NotifyPropertyChangedFor(nameof(AverageCostText))]
    [NotifyPropertyChangedFor(nameof(ShowCostSummary))]
    [NotifyPropertyChangedFor(nameof(ShowCostPrompt))]
    public partial decimal? AverageCost { get; private set; }

    public bool HasAverageCost => AverageCost is not null;

    public string AverageCostText => AverageCost is { } c ? FormatPrice(c) : string.Empty;

    /// <summary>"+12.34%" — current price vs. average cost.</summary>
    [ObservableProperty] public partial string CostReturnText { get; private set; } = string.Empty;

    /// <summary>"+$15.20" (or "+₩1,200") per share vs. average cost.</summary>
    [ObservableProperty] public partial string CostDiffText { get; private set; } = string.Empty;

    [ObservableProperty] public partial PriceDirection CostDirection { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCostSummary))]
    [NotifyPropertyChangedFor(nameof(ShowCostPrompt))]
    public partial bool IsEditingCost { get; private set; }

    [ObservableProperty] public partial string CostInput { get; set; } = string.Empty;

    [ObservableProperty] public partial string? CostError { get; private set; }

    public bool ShowCostSummary => SupportsAverageCost && HasAverageCost && !IsEditingCost;

    public bool ShowCostPrompt => SupportsAverageCost && !HasAverageCost && !IsEditingCost;

    /// <summary>Range buttons above the chart (1H · 1D · 1W · 1M · 3M · 1Y · All).</summary>
    public IReadOnlyList<ChartRangeOption> Ranges { get; }

    [ObservableProperty] public partial ChartRange SelectedRange { get; private set; } = ChartRange.Day;

    /// <summary>Points drawn by the chart for the selected range.</summary>
    [ObservableProperty] public partial IReadOnlyList<PricePoint>? ChartPoints { get; private set; }

    /// <summary>Dashed reference line: previous close (1D) or the first price of the range.</summary>
    [ObservableProperty] public partial decimal? ChartBaseline { get; private set; }

    [ObservableProperty] public partial PriceDirection ChartDirection { get; private set; }

    /// <summary>Change over the selected range, e.g. "+5.23%".</summary>
    [ObservableProperty] public partial string RangeChangeText { get; private set; } = string.Empty;

    [ObservableProperty] public partial bool EvenSpacing { get; private set; }

    [ObservableProperty] public partial string HoverTimeFormat { get; private set; } = "HH:mm";

    /// <summary>Shown over the chart instead of a line: loading / unsupported / collecting.</summary>
    [ObservableProperty] public partial string? ChartMessage { get; private set; }

    /// <summary>Footer: which period the chart covers.</summary>
    [ObservableProperty] public partial string ChartCaption { get; private set; } = string.Empty;

    public void Dispose()
    {
        Row.PropertyChanged -= OnRowChanged;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
    }

    [RelayCommand]
    private async Task SelectRange(ChartRangeOption? option)
    {
        if (option is null || option.Range == SelectedRange)
        {
            return;
        }

        foreach (var r in Ranges)
        {
            r.IsSelected = r == option;
        }

        SelectedRange = option.Range;
        EvenSpacing = option.Range >= ChartRange.Week;
        HoverTimeFormat = option.Range switch
        {
            ChartRange.Hour or ChartRange.Day => "HH:mm",
            ChartRange.Week => "MM/dd HH:mm",
            _ => "yyyy-MM-dd",
        };

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        _loaded = null;
        if (option.Range < ChartRange.Week)
        {
            UpdateChart();
            return;
        }

        var cts = new CancellationTokenSource();
        _loadCts = cts;
        ChartPoints = null;
        ChartMessage = Localizer.Current.Get("Detail.Loading");
        ChartCaption = string.Empty;
        RangeChangeText = string.Empty;
        IReadOnlyList<PricePoint>? points;
        try
        {
            points = await _market.GetRangeHistoryAsync(new Instrument(Row.Symbol, Row.Kind), option.Range, cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (System.Net.Http.HttpRequestException)
        {
            points = [];
        }

        if (cts.IsCancellationRequested)
        {
            return; // another range was picked meanwhile
        }

        if (points is null)
        {
            ChartMessage = Localizer.Current.Get("Detail.RangeUnsupported");
            return;
        }

        _loaded = points;
        UpdateChart();
    }

    private void UpdateChart()
    {
        var l = Localizer.Current;
        switch (SelectedRange)
        {
            case ChartRange.Day:
                SetChart(Row.History, Row.Baseline);
                ChartDirection = Row.Direction;
                RangeChangeText = Row.ChangePercentText;
                ChartCaption = Row.ChartCaption;
                ChartMessage = Row.HasChart ? null : Row.ChartCaption;
                return;

            case ChartRange.Hour:
                var history = Row.History ?? [];
                var from = history.Count > 0 ? history[^1].Time.AddHours(-1) : DateTimeOffset.MinValue;
                var hour = history.Where(p => p.Time >= from).ToList();
                SetChart(hour, hour.Count > 0 ? hour[0].Price : null);
                ChartMessage = hour.Count >= 2 ? null : l.Get("Chart.Collecting");
                break;

            default:
                if (_loaded is null)
                {
                    return; // still loading
                }

                var points = WithLivePrice(_loaded);
                SetChart(points, points.Count > 0 ? points[0].Price : null);
                ChartMessage = points.Count >= 2 ? null : l.Get("Detail.NoData");
                break;
        }

        // Change over the range: last vs. first point.
        if (ChartPoints is { Count: >= 2 } p && p[0].Price > 0m)
        {
            var change = (p[^1].Price - p[0].Price) / p[0].Price * 100m;
            ChartDirection = change switch { > 0m => PriceDirection.Up, < 0m => PriceDirection.Down, _ => PriceDirection.Flat };
            RangeChangeText = QuoteFormatter.Percent(Math.Round(change, 2));
            var format = SelectedRange <= ChartRange.Week ? "MM/dd HH:mm" : "yyyy-MM-dd";
            ChartCaption = _clock.ToMarketTime(p[0].Time).ToString(format, Inv) + " ~ " + _clock.ToMarketTime(p[^1].Time).ToString(format, Inv)
                           + (SelectedRange <= ChartRange.Week ? " ET" : string.Empty);
        }
        else
        {
            ChartDirection = PriceDirection.Flat;
            RangeChangeText = string.Empty;
            ChartCaption = string.Empty;
        }
    }

    private void SetChart(IReadOnlyList<PricePoint>? points, decimal? baseline)
    {
        ChartPoints = points;
        ChartBaseline = baseline;
    }

    /// <summary>Appends the latest live price so long-range charts end at the current price.</summary>
    private List<PricePoint> WithLivePrice(IReadOnlyList<PricePoint> points)
    {
        var list = points.ToList();
        if (Row.Quote.Price is { } price && Row.Quote.UpdatedAt is { } at && (list.Count == 0 || at > list[^1].Time))
        {
            list.Add(new PricePoint(at, price));
        }

        return list;
    }

    [RelayCommand]
    private void EditCost()
    {
        CostInput = AverageCost is { } c ? c.ToString("0.####", Inv) : string.Empty;
        CostError = null;
        IsEditingCost = true;
    }

    [RelayCommand]
    private void SaveCost()
    {
        var text = CostInput.Replace("$", string.Empty, StringComparison.Ordinal).Replace("₩", string.Empty, StringComparison.Ordinal).Trim();
        if (text.Length == 0)
        {
            ClearCost();
            return;
        }

        if (!decimal.TryParse(text, NumberStyles.Number, Inv, out var value) || value <= 0m)
        {
            CostError = Localizer.Current.Get("Detail.AvgCostInvalid");
            return;
        }

        if (Store(value))
        {
            IsEditingCost = false;
        }
    }

    [RelayCommand]
    private void ClearCost()
    {
        if (Store(null))
        {
            IsEditingCost = false;
        }
    }

    [RelayCommand]
    private void CancelEditCost()
    {
        CostError = null;
        IsEditingCost = false;
    }

    private bool Store(decimal? value)
    {
        if (FindItem() is not { } item)
        {
            return false;
        }

        var change = Watchlist.SetAverageCost(_settings.Current.Watchlist, item.Id, value);
        if (!change.Succeeded)
        {
            CostError = Localizer.Current.Get("Detail.AvgCostInvalid");
            return false;
        }

        _settings.Update(s => s with { Watchlist = change.Items });
        AverageCost = value;
        CostError = null;
        Recompute();
        return true;
    }

    private Domain.Models.WatchlistItem? FindItem() =>
        Row.Kind == InstrumentKind.Index
            ? null
            : _settings.Current.Watchlist.FirstOrDefault(w => string.Equals(w.Symbol, Row.Symbol, StringComparison.OrdinalIgnoreCase));

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(QuoteRowViewModel.History) or nameof(QuoteRowViewModel.PriceText) or nameof(QuoteRowViewModel.Baseline))
        {
            Recompute();
            UpdateChart();
        }
    }

    private void Recompute()
    {
        var history = Row.History;
        var price = Row.Quote.Price;
        if (history is { Count: > 0 })
        {
            var high = history.Max(p => p.Price);
            var low = history.Min(p => p.Price);
            if (price is { } p)
            {
                high = Math.Max(high, p);
                low = Math.Min(low, p);
            }

            OpenText = Format(history[0].Price);
            HighText = Format(high);
            LowText = Format(low);
        }
        else
        {
            OpenText = HighText = LowText = "—";
        }

        PrevCloseText = Row.Baseline is { } pc ? Format(pc) : "—";

        if (AverageCost is { } cost && price is { } now)
        {
            var diff = now - cost;
            CostDirection = diff switch { > 0m => PriceDirection.Up, < 0m => PriceDirection.Down, _ => PriceDirection.Flat };
            CostReturnText = QuoteFormatter.Percent(Math.Round(diff / cost * 100m, 2));
            CostDiffText = (diff > 0m ? "+" : diff < 0m ? "-" : string.Empty) + FormatPrice(Math.Abs(diff));
        }
        else
        {
            CostDirection = PriceDirection.Flat;
            CostReturnText = AverageCost is null ? string.Empty : "—";
            CostDiffText = string.Empty;
        }
    }

    /// <summary>Decimals for prices on the chart: none for Korean won, 2 otherwise.</summary>
    public int PriceDecimals => QuoteFormatter.IsWon(Row.Quote.Currency) ? 0 : 2;

    private string Format(decimal value) => QuoteFormatter.Number(value, Row.Quote.Currency);

    private string FormatPrice(decimal value) => QuoteFormatter.Money(value, Row.Quote.Currency);
}

/// <summary>One range button.</summary>
public sealed partial class ChartRangeOption(ChartRange range, string labelKey) : ObservableObject
{
    public ChartRange Range { get; } = range;

    /// <summary>Localization key of the button text.</summary>
    public string LabelKey { get; } = labelKey;

    public string Label => Localizer.Current.Get(LabelKey);

    [ObservableProperty] public partial bool IsSelected { get; set; }
}
