using System.Collections.ObjectModel;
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
/// Main floating window. Talks only to <see cref="MarketDataService"/> and <see cref="SettingsService"/> — never to a
/// provider implementation (constitution II).
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly MarketDataService _market;
    private readonly SettingsService _settings;
    private readonly MarketSessionCalculator _clock;
    private readonly IUiDispatcher _ui;
    private readonly IWindowService _windows;
    private readonly TimeProvider _time;
    private readonly TimeZoneInfo? _koreaZone;
    private readonly Dictionary<string, QuoteRowViewModel> _rows = new(StringComparer.OrdinalIgnoreCase);
    private bool _isWindowVisible = true;

    public MainViewModel(
        MarketDataService market,
        SettingsService settings,
        MarketSessionCalculator clock,
        IUiDispatcher ui,
        IWindowService windows,
        TimeProvider time)
    {
        _market = market;
        _settings = settings;
        _clock = clock;
        _ui = ui;
        _windows = windows;
        _time = time;
        _koreaZone = FindZone("Asia/Seoul", "Korea Standard Time");
        Status = new StatusBarViewModel(clock);

        foreach (var index in DefaultInstruments.Indices)
        {
            _rows[index.Symbol] = new QuoteRowViewModel(index, clock);
        }

        RebuildWatchlistRows();

        // Rows must exist before these setters run their change handlers.
        AlwaysOnTop = settings.Current.AlwaysOnTop;
        DisplayMode = settings.Current.DisplayMode;
        RebuildVisibleRows();

        _market.QuotesChanged += OnQuotesChanged;
        _market.StatusChanged += OnStatusChanged;
        _settings.Changed += OnSettingsChanged;
        if (settings.WasReset)
        {
            Status.ShowNotice("Status.SettingsReset", time.GetUtcNow());
        }

        Localizer.Current.LanguageChanged += OnLanguageChanged;
        Tick();
    }

    public StatusBarViewModel Status { get; }

    /// <summary>Index rows shown in the current mode.</summary>
    public ObservableCollection<QuoteRowViewModel> VisibleIndices { get; } = [];

    /// <summary>Chart cards (expanded mode): first two visible watchlist items marked "Chart" (US8).</summary>
    public ObservableCollection<QuoteRowViewModel> ChartCards { get; } = [];

    public const int MaxChartCards = 2;

    [ObservableProperty] public partial bool HasChartCards { get; private set; }

    /// <summary>Watchlist rows shown in the current mode.</summary>
    public ObservableCollection<QuoteRowViewModel> VisibleWatchlist { get; } = [];

    [ObservableProperty] public partial bool AlwaysOnTop { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExpanded))]
    [NotifyPropertyChangedFor(nameof(ModeToggleToolTip))]
    [NotifyPropertyChangedFor(nameof(ModeGlyph))]
    public partial DisplayMode DisplayMode { get; set; }

    public bool IsExpanded => DisplayMode == DisplayMode.Expanded;

    /// <summary>Segoe Fluent Icons chevron: down = expand, up = collapse.</summary>
    public string ModeGlyph => IsExpanded ? "\uE70E" : "\uE70D";

    public string ModeToggleToolTip => Localizer.Current.Get(IsExpanded ? "Tip.ModeCollapse" : "Tip.ModeExpand");

    [ObservableProperty] public partial bool IsDemo { get; private set; }

    /// <summary>Header pill for the data source: LIVE or DELAYED (constitution I: real-time vs delayed is always visible).</summary>
    [ObservableProperty] public partial string FeedLabel { get; private set; } = string.Empty;
    [ObservableProperty] public partial StatusTone FeedTone { get; private set; } = StatusTone.Muted;
    [ObservableProperty] public partial string MarketSessionText { get; private set; } = "UNKNOWN";
    [ObservableProperty] public partial StatusTone MarketSessionTone { get; private set; } = StatusTone.Muted;
    [ObservableProperty] public partial string ClockText { get; private set; } = string.Empty;
    [ObservableProperty] public partial bool IsWatchlistEmpty { get; private set; }

    /// <summary>Raised before the display mode changes so the view can save/restore per-mode placement.</summary>
    public event EventHandler<DisplayMode>? DisplayModeChanging;

    /// <summary>Instruments to subscribe: all indices + visible watchlist items.</summary>
    public IReadOnlyList<Instrument> CurrentInstruments =>
    [
        .. DefaultInstruments.Indices,
        .. _settings.Current.Watchlist
            .Where(w => w.IsVisible)
            .OrderBy(w => w.DisplayOrder)
            .Select(w => new Instrument(w.Symbol, InstrumentKind.Stock)),
    ];

    /// <summary>The view reports visibility; hidden windows skip UI work and catch up on show (FR-006b).</summary>
    public void SetWindowVisible(bool visible)
    {
        _isWindowVisible = visible;
        if (visible)
        {
            ApplyQuotes(_market.GetQuotes());
            RefreshStatus();
        }
    }

    /// <summary>Called once per second by the view's timer: clock, countdowns and notice expiry.</summary>
    public void Tick()
    {
        var now = _time.GetUtcNow();
        var et = _clock.ToMarketTime(now);
        var text = et.ToString("HH:mm", CultureInfo.InvariantCulture) + " ET";
        if (_koreaZone is not null)
        {
            text += " / " + TimeZoneInfo.ConvertTime(now, _koreaZone).ToString("HH:mm", CultureInfo.InvariantCulture) + " KST";
        }

        ClockText = text;
        if (_market.ConnectionState is ConnectionState.Reconnecting or ConnectionState.RateLimited || Status.NoticeText is not null)
        {
            RefreshStatus();
        }
    }

    /// <summary>Rebuilds rows after the watchlist changed and re-subscribes.</summary>
    public async Task ReloadWatchlistAsync()
    {
        RebuildWatchlistRows();
        RebuildVisibleRows();
        await _market.SetInstrumentsAsync(CurrentInstruments, CancellationToken.None).ConfigureAwait(true);
        ApplyQuotes(_market.GetQuotes());
    }

    public void Dispose()
    {
        _market.QuotesChanged -= OnQuotesChanged;
        _market.StatusChanged -= OnStatusChanged;
        _settings.Changed -= OnSettingsChanged;
        Localizer.Current.LanguageChanged -= OnLanguageChanged;
    }

    [RelayCommand]
    private void ToggleMode()
    {
        var next = IsExpanded ? DisplayMode.Mini : DisplayMode.Expanded;
        DisplayModeChanging?.Invoke(this, next);
        DisplayMode = next;
    }

    [RelayCommand]
    private void ToggleAlwaysOnTop() => AlwaysOnTop = !AlwaysOnTop;

    [RelayCommand]
    private void OpenSettings() => _windows.OpenSettings();

    [RelayCommand]
    private void OpenWatchlistManager() => _windows.OpenWatchlistManager();

    [RelayCommand]
    private void OpenChart(QuoteRowViewModel? row)
    {
        if (row is not null)
        {
            _windows.OpenChart(row);
        }
    }

    [RelayCommand]
    private void Hide() => _windows.HideMain();

    [RelayCommand]
    private Task Exit() => _windows.ExitAsync();

    partial void OnAlwaysOnTopChanged(bool value) => _settings.Update(s => s with { AlwaysOnTop = value });

    partial void OnDisplayModeChanged(DisplayMode value)
    {
        _settings.Update(s => s with { DisplayMode = value });
        RebuildVisibleRows();
        RefreshStatus();
    }

    private void OnQuotesChanged(object? sender, IReadOnlyList<Quote> quotes)
    {
        if (!_isWindowVisible)
        {
            return; // caught up in SetWindowVisible(true)
        }

        _ui.Post(() =>
        {
            ApplyQuotes(quotes);
            RefreshStatus();
        });
    }

    /// <summary>Picks up average-cost edits made in the detail chart popup.</summary>
    private void OnSettingsChanged(object? sender, UserSettings settings) => _ui.Post(ApplyAverageCosts);

    private void ApplyAverageCosts()
    {
        foreach (var item in _settings.Current.Watchlist)
        {
            if (_rows.TryGetValue(item.Symbol, out var row))
            {
                row.SetAverageCost(item.AverageCost);
            }
        }
    }

    private void OnStatusChanged(object? sender, EventArgs e) => _ui.Post(RefreshStatus);

    private void OnLanguageChanged(object? sender, EventArgs e) => _ui.Post(() =>
    {
        foreach (var row in _rows.Values)
        {
            row.Relocalize();
        }

        OnPropertyChanged(nameof(ModeToggleToolTip));
        RefreshStatus();
    });

    private void ApplyQuotes(IEnumerable<Quote> quotes)
    {
        foreach (var quote in quotes)
        {
            if (_rows.TryGetValue(quote.Symbol, out var row))
            {
                row.Apply(quote);
                row.SetHistory(_market.GetHistory(quote.Symbol));
            }
        }
    }

    private void RefreshStatus()
    {
        IsDemo = _market.Capabilities?.IsMock ?? true;
        var realTime = _market.Capabilities?.IsRealTime ?? false;
        var l = Localizer.Current;
        FeedLabel = _market.Capabilities is null ? string.Empty : l.Get(realTime ? "Badge.Live" : "Badge.Delayed");
        FeedTone = realTime ? StatusTone.Ok : StatusTone.Warning;
        MarketSessionText = Localizer.Current.Get(_market.Session switch
        {
            MarketSession.PreMarket => "Session.PreMarket",
            MarketSession.Regular => "Session.Regular",
            MarketSession.AfterHours => "Session.AfterHours",
            MarketSession.Closed => "Session.Closed",
            _ => "Session.Unknown",
        });
        MarketSessionTone = _market.Session switch
        {
            MarketSession.Regular => StatusTone.Ok,
            MarketSession.PreMarket or MarketSession.AfterHours => StatusTone.Warning,
            _ => StatusTone.Muted,
        };
        var visible = VisibleIndices.Concat(VisibleWatchlist).Select(r => r.Quote);
        Status.Update(_market.ConnectionState, _market.RetryAt, _market.Session, _market.Capabilities, visible, _time.GetUtcNow());
    }

    private void RebuildWatchlistRows()
    {
        var wanted = _settings.Current.Watchlist.Select(w => w.Symbol).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var symbol in _rows.Keys.Where(k => !DefaultInstruments.IsIndex(k) && !wanted.Contains(k)).ToList())
        {
            _rows.Remove(symbol);
        }

        foreach (var item in _settings.Current.Watchlist)
        {
            if (!_rows.ContainsKey(item.Symbol))
            {
                _rows[item.Symbol] = new QuoteRowViewModel(new Instrument(item.Symbol, InstrumentKind.Stock), _clock);
            }
        }

        ApplyAverageCosts();
    }

    private void RebuildVisibleRows()
    {
        var settings = _settings.Current;
        var miniIndices = settings.Indices.Where(i => i.ShowInMini).Select(i => i.Symbol).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var indices = DefaultInstruments.Indices
            .Where(i => IsExpanded ? true : miniIndices.Contains(i.Symbol) && !DefaultInstruments.ExpandedOnlyIndices.Contains(i.Symbol))
            .Select(i => _rows[i.Symbol]);
        Replace(VisibleIndices, indices);

        var watch = settings.Watchlist
            .Where(w => w.IsVisible && (IsExpanded || w.ShowInMini))
            .OrderBy(w => w.DisplayOrder)
            .Select(w => _rows[w.Symbol]);
        Replace(VisibleWatchlist, watch);
        IsWatchlistEmpty = VisibleWatchlist.Count == 0;

        var charts = IsExpanded
            ? settings.Watchlist.Where(w => w.IsVisible && w.ShowChart).OrderBy(w => w.DisplayOrder).Take(MaxChartCards).Select(w => _rows[w.Symbol])
            : [];
        Replace(ChartCards, charts);
        HasChartCards = ChartCards.Count > 0;
    }

    private static void Replace(ObservableCollection<QuoteRowViewModel> target, IEnumerable<QuoteRowViewModel> items)
    {
        var list = items.ToList();
        if (target.SequenceEqual(list))
        {
            return;
        }

        target.Clear();
        foreach (var item in list)
        {
            target.Add(item);
        }
    }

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
}
