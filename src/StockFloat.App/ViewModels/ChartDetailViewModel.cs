using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockFloat.App.Controls;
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

    /// <summary>About two years of daily bars, used only to start moving averages at the left edge of 1M/3M/1Y charts.</summary>
    private IReadOnlyList<PricePoint>? _warmup;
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
        ApplyChartSettings(settings.Current.Chart);
        row.PropertyChanged += OnRowChanged;
        settings.Changed += OnSettingsChanged;
        _ = PrefetchWeekAsync();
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

    /// <summary>Chart toggles (also in Settings); changes are saved and apply to every open chart.</summary>
    [ObservableProperty] public partial bool ShowVolume { get; set; }

    [ObservableProperty] public partial bool ShowMovingAverages { get; set; }

    [ObservableProperty] public partial bool ShowExtendedHours { get; set; }

    /// <summary>Candlesticks instead of the price line (detailed chart only).</summary>
    [ObservableProperty] public partial bool ShowCandles { get; set; }

    /// <summary>"Simple view": a clean line without axes or overlays; on 1D it grows left to right across the session.</summary>
    [ObservableProperty] public partial bool SimpleView { get; set; }

    /// <summary>Time span the chart's x axis covers (1D: the whole trading session); null fits the axis to the points.</summary>
    [ObservableProperty] public partial DateTimeOffset? ChartDomainStart { get; private set; }

    [ObservableProperty] public partial DateTimeOffset? ChartDomainEnd { get; private set; }

    /// <summary>Moving-average lines for the shown points (empty when off).</summary>
    [ObservableProperty] public partial IReadOnlyList<ChartLine>? ChartLines { get; private set; }

    /// <summary>Per point: outside US regular hours (intraday ranges only); null when shading is off or not applicable.</summary>
    [ObservableProperty] public partial IReadOnlyList<bool>? ChartExtendedHours { get; private set; }

    /// <summary>"5, 20, 60" as typed in the indicators panel; saved when valid.</summary>
    [ObservableProperty] public partial string MovingAveragePeriodsText { get; set; } = string.Empty;

    [ObservableProperty] public partial string? MovingAveragePeriodsError { get; private set; }

    partial void OnMovingAveragePeriodsTextChanged(string value)
    {
        if (!MovingAverage.TryParsePeriods(value, out var periods))
        {
            MovingAveragePeriodsError = Localizer.Current.Get("Detail.IndicatorPeriodsInvalid");
            return;
        }

        MovingAveragePeriodsError = null;
        if (!periods.SequenceEqual(_settings.Current.Chart.MovingAveragePeriods))
        {
            SaveChart(c => c with { MovingAveragePeriods = periods });
        }
    }

    partial void OnShowVolumeChanged(bool value) => SaveChart(c => c with { ShowVolume = value });

    partial void OnShowMovingAveragesChanged(bool value)
    {
        SaveChart(c => c with { ShowMovingAverages = value });
        _ = EnsureWarmupAsync();
        UpdateOverlays();
    }

    partial void OnShowCandlesChanged(bool value) => SaveChart(c => c with { ShowCandles = value });

    partial void OnSimpleViewChanged(bool value)
    {
        SaveChart(c => c with { SimpleView = value });
        if (SelectedRange is ChartRange.Hour or ChartRange.Day)
        {
            UpdateChart(); // the simple 1H/1D views pick their own points (current clock hour, session up to its close)
        }
    }

    partial void OnShowExtendedHoursChanged(bool value)
    {
        SaveChart(c => c with { ShowExtendedHours = value });
        UpdateOverlays();
    }

    private bool _applyingSettings;

    private void SaveChart(Func<ChartSettings, ChartSettings> change)
    {
        if (!_applyingSettings)
        {
            _settings.Update(s => s with { Chart = change(s.Chart) });
        }
    }

    private void ApplyChartSettings(ChartSettings chart)
    {
        _applyingSettings = true;
        try
        {
            ShowVolume = chart.ShowVolume;
            ShowMovingAverages = chart.ShowMovingAverages;
            ShowExtendedHours = chart.ShowExtendedHours;
            SimpleView = chart.SimpleView;
            ShowCandles = chart.ShowCandles;

            // Keep what the user is typing (even if not yet valid) unless it means something else than the saved periods.
            if (!MovingAverage.TryParsePeriods(MovingAveragePeriodsText, out var typed) || !typed.SequenceEqual(chart.MovingAveragePeriods))
            {
                if (MovingAveragePeriodsError is null)
                {
                    MovingAveragePeriodsText = string.Join(", ", chart.MovingAveragePeriods);
                }
            }
        }
        finally
        {
            _applyingSettings = false;
        }
    }

    private void OnSettingsChanged(object? sender, UserSettings settings)
    {
        ApplyChartSettings(settings.Chart);
        UpdateOverlays(); // periods may have changed
    }

    public void Dispose()
    {
        _settings.Changed -= OnSettingsChanged;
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
        _partial = false;
        _warmup = null;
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
        var ui = SynchronizationContext.Current;
        try
        {
            // Paged ranges (1W) arrive newest first: draw what we have after every page instead of waiting for all.
            points = await _market.GetRangeHistoryAsync(new Instrument(Row.Symbol, Row.Kind), option.Range, cts.Token,
                partial => Post(ui, () => ShowPartial(cts, partial))).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return;
        }
        catch (OperationCanceledException)
        {
            points = []; // the data source changed underneath us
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
        _partial = false;
        UpdateChart();
        await EnsureWarmupAsync().ConfigureAwait(true);
    }

    /// <summary>True while the chart shows a range that is still loading (older days still to come).</summary>
    private bool _partial;

    private void ShowPartial(CancellationTokenSource cts, IReadOnlyList<PricePoint> partial)
    {
        if (cts.IsCancellationRequested || !ReferenceEquals(_loadCts, cts) || (_loaded is not null && !_partial) || partial.Count < 2)
        {
            return; // another range was picked, or the full result is already shown
        }

        _loaded = partial;
        _partial = true;
        UpdateChart();
    }

    private static void Post(SynchronizationContext? ui, Action action)
    {
        if (ui is null)
        {
            action();
        }
        else
        {
            ui.Post(_ => action(), null);
        }
    }

    /// <summary>
    /// The week view is the slow one (~25 pages of minute bars), so it starts loading in the background as soon as the
    /// detail opens; by the time the user picks 1W it is done or well under way (the service shares the fetch).
    /// </summary>
    private async Task PrefetchWeekAsync()
    {
        try
        {
            await _market.GetRangeHistoryAsync(new Instrument(Row.Symbol, Row.Kind), ChartRange.Week, CancellationToken.None)
                .ConfigureAwait(false);
        }
#pragma warning disable CA1031 // best effort: the user's own click reports any problem
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>
    /// A 1M/3M/1Y chart alone has too few daily bars for long averages (a 200-day line needs 200 earlier days), so about
    /// two years of daily bars are loaded once (then cached) to seed them. "All" starts at the listing and needs none.
    /// </summary>
    private async Task EnsureWarmupAsync()
    {
        if (!ShowMovingAverages || _warmup is not null
            || SelectedRange is not (ChartRange.Month or ChartRange.ThreeMonths or ChartRange.Year)
            || _loadCts is not { } cts)
        {
            return;
        }

        try
        {
            var history = await _market.GetRangeHistoryAsync(new Instrument(Row.Symbol, Row.Kind), ChartRange.TwoYears, cts.Token)
                .ConfigureAwait(true);
            if (!cts.IsCancellationRequested && history is { Count: > 0 })
            {
                _warmup = history;
                UpdateOverlays();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (System.Net.Http.HttpRequestException)
        {
        }
    }

    private void UpdateChart()
    {
        var l = Localizer.Current;
        switch (SelectedRange)
        {
            case ChartRange.Day:
                if (SimpleView && SimpleDay(Row.History) is { } simple)
                {
                    SetChart(simple.Points, simple.Baseline);
                    (ChartDomainStart, ChartDomainEnd) = (simple.Points[0].Time, simple.End);
                }
                else
                {
                    SetChart(Row.History, Row.Baseline);
                }

                ChartDirection = Row.Direction;
                RangeChangeText = Row.ChangePercentText;
                ChartCaption = Row.ChartCaption;
                ChartMessage = Row.HasChart ? null : Row.ChartCaption;
                return;

            case ChartRange.Hour:
                var history = Row.History ?? [];
                if (SimpleView && history.Count > 0)
                {
                    // Simple view: the current clock hour (e.g. 11:00–12:00) on a fixed axis, so the line grows from the
                    // left like the 1D view; the change is measured from the last price before the hour began.
                    var last = history[^1].Time.ToUniversalTime();
                    var hourStart = new DateTimeOffset(last.Year, last.Month, last.Day, last.Hour, 0, 0, TimeSpan.Zero);
                    var current = history.Where(p => p.Time >= hourStart).ToList();
                    var before = history.LastOrDefault(p => p.Time < hourStart);
                    SetChart(current, before?.Price ?? current[0].Price);
                    (ChartDomainStart, ChartDomainEnd) = (current[0].Time, hourStart.AddHours(1));
                    ChartMessage = null;
                    break;
                }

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

        // Change over the range: last point vs. the baseline (the first point, or the price before the simple 1H hour).
        if (ChartPoints is { Count: >= 2 } p && (ChartBaseline ?? p[0].Price) is var basis && basis > 0m)
        {
            var change = (p[^1].Price - basis) / basis * 100m;
            ChartDirection = change switch { > 0m => PriceDirection.Up, < 0m => PriceDirection.Down, _ => PriceDirection.Flat };
            RangeChangeText = QuoteFormatter.Percent(Math.Round(change, 2));
            var format = SelectedRange <= ChartRange.Week ? "MM/dd HH:mm" : "yyyy-MM-dd";
            ChartCaption = _clock.ToMarketTime(p[0].Time).ToString(format, Inv) + " ~ " + _clock.ToMarketTime(p[^1].Time).ToString(format, Inv)
                           + (SelectedRange <= ChartRange.Week ? " ET" : string.Empty)
                           + (_partial ? " · " + l.Get("Detail.LoadingMore") : string.Empty);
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
        (ChartDomainStart, ChartDomainEnd) = ((DateTimeOffset?)null, (DateTimeOffset?)null);
        ChartPoints = points;
        ChartBaseline = baseline;
        UpdateOverlays();
    }

    private void UpdateOverlays()
    {
        var points = ChartPoints;
        if (points is not { Count: >= 2 })
        {
            ChartLines = null;
            ChartExtendedHours = null;
            return;
        }

        ChartLines = ShowMovingAverages ? BuildMovingAverages(points) : null;

        // Shading follows the US session calendar, so only US-dollar listings and indices on intraday ranges get it.
        ChartExtendedHours = ShowExtendedHours && SelectedRange <= ChartRange.Week && !QuoteFormatter.IsWon(Row.Quote.Currency)
            ? points.Select(p => _clock.GetSession(p.Time) is MarketSession.PreMarket or MarketSession.AfterHours).ToList()
            : null;
    }

    private List<ChartLine> BuildMovingAverages(IReadOnlyList<PricePoint> points)
    {
        // 1H shows only the last 60 minutes: the rest of today's minute bars seed its averages (a 50- or 200-bar line
        // would otherwise barely start). 1M/3M/1Y use the two-year daily warm-up.
        var history = SelectedRange == ChartRange.Hour ? Row.History : _warmup;
        var lines = new List<ChartLine>();
        var periods = _settings.Current.Chart.MovingAveragePeriods;
        for (var i = 0; i < periods.Count; i++)
        {
            var values = MovingAverage.ComputeWithHistory(points, history, periods[i]);
            lines.Add(new ChartLine("MA" + periods[i].ToString(Inv), values, i));
        }

        return lines;
    }

    /// <summary>
    /// Points and axis end of the simple 1D chart. The axis runs from the first point to the session's close, so the line
    /// starts at the left edge and grows to the right as the day goes on (as in the toss / kakaopay apps).
    /// <list type="bullet">
    /// <item>US stocks/ETFs: the day closes with the after-hours session at 20:00 ET (17:00 on early-close days). Trades
    /// after that (overnight "day market") start the next day, as in toss: only they are shown, on an axis up to the next
    /// 20:00 ET, measured against the regular close.</item>
    /// <item>US indices: the regular 09:30–16:00 they report.</item>
    /// <item>Korean won listings: closes at 15:30 KST, stretched to the last point when there is later (NXT) trading.</item>
    /// </list>
    /// </summary>
    private (IReadOnlyList<PricePoint> Points, decimal? Baseline, DateTimeOffset End)? SimpleDay(IReadOnlyList<PricePoint>? points)
    {
        if (points is not { Count: >= 1 })
        {
            return null;
        }

        if (QuoteFormatter.IsWon(Row.Quote.Currency))
        {
            if (KoreaZone is not { } kst)
            {
                return null;
            }

            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(points[^1].Time, kst).DateTime);
            var close = At(date, new TimeOnly(15, 30), kst);
            return (points, Row.Baseline, points[^1].Time > close ? points[^1].Time : close);
        }

        if (Zone is not { } et)
        {
            return null;
        }

        // Trading days run 04:00 ET → 04:00 ET (same rule as PriceHistory).
        var day = DateOnly.FromDateTime((TimeZoneInfo.ConvertTime(points[^1].Time, et) - TimeSpan.FromHours(4)).DateTime);
        var early = UsMarketHolidayCalendar.GetEarlyClose(day);
        var regularClose = At(day, early ?? MarketSessionCalculator.RegularClose, et);
        if (Row.Kind == InstrumentKind.Index)
        {
            var shown = points.Where(p => p.Time <= regularClose).ToList();
            return shown.Count > 0 ? (shown, Row.Baseline, regularClose) : null;
        }

        var dayClose = At(day, early is null ? MarketSessionCalculator.AfterHoursClose : MarketSessionCalculator.EarlyCloseAfterHoursEnd, et);
        if (points[^1].Time > dayClose)
        {
            // Overnight trading: a new day has begun at the after-hours close.
            var overnight = points.Where(p => p.Time > dayClose).ToList();
            var regular = points.LastOrDefault(p => p.Time <= regularClose)?.Price ?? Row.Baseline;
            return (overnight, regular, dayClose.AddDays(1));
        }

        return (points, Row.Baseline, dayClose);

        static DateTimeOffset At(DateOnly date, TimeOnly time, TimeZoneInfo zone) =>
            new(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(time, DateTimeKind.Unspecified), zone), TimeSpan.Zero);
    }

    private static readonly TimeZoneInfo? KoreaZone = FindZone("Asia/Seoul", "Korea Standard Time");

    private static TimeZoneInfo? FindZone(params string[] ids)
    {
        foreach (var id in ids)
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }

        return null;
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
            var high = history.Max(p => p.High is { } h && h > p.Price ? h : p.Price);
            var low = history.Min(p => p.Low is { } l && l > 0m && l < p.Price ? l : p.Price);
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

    /// <summary>Currency sign for the simple chart's captions (none for index points).</summary>
    public string PricePrefix => Row.Kind == InstrumentKind.Index ? string.Empty : QuoteFormatter.IsWon(Row.Quote.Currency) ? "₩" : "$";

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
