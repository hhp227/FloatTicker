using System.Text.Json.Serialization;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Services;

namespace StockFloat.Domain.Models;

/// <summary>Persisted user settings (contracts/settings-file.md). The API key is never stored here.</summary>
public sealed record UserSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public bool AlwaysOnTop { get; init; } = true;
    public DisplayMode DisplayMode { get; init; } = DisplayMode.Mini;
    public string Theme { get; init; } = "Dark";

    /// <summary>UI language: "auto" (follow Windows), "en" or "ko".</summary>
    public string Language { get; init; } = "auto";
    public CloseBehavior CloseBehavior { get; init; } = CloseBehavior.HideToTray;
    public string MarketTimeZoneId { get; init; } = "America/New_York";
    public string ProviderId { get; init; } = "mock";

    /// <summary>Fetch US indices the data source lacks (e.g. Toss) from Yahoo Finance (unofficial). On by default.</summary>
    [JsonIgnore]
    public bool YahooIndicesEnabled
    {
        get => YahooIndicesSetting ?? true;
        init => YahooIndicesSetting = value;
    }

    /// <summary>Stored form of <see cref="YahooIndicesEnabled"/>: the JSON source generator gives a missing field the
    /// type default, so a nullable keeps "absent" (older files) distinct from an explicit "off".</summary>
    [JsonPropertyName("yahooIndicesEnabled")]
    public bool? YahooIndicesSetting { get; init; }
    public WindowSettings Window { get; init; } = new();

    /// <summary>Detail chart overlays (volume, moving averages, extended-hours shading).</summary>
    public ChartSettings Chart { get; init; } = new();

    /// <summary>Notify when a watchlist price comes within <see cref="CostAlertThresholdPercent"/> of the user's average cost.</summary>
    public bool CostAlertEnabled { get; init; }

    /// <summary>Band around the average cost, in percent (e.g. 1 = within ±1%).</summary>
    public decimal CostAlertThresholdPercent { get; init; } = CostAlertTracker.DefaultThresholdPercent;
    public IReadOnlyList<IndexPreference> Indices { get; init; } = DefaultInstruments.DefaultIndexPreferences;
    public IReadOnlyList<WatchlistItem> Watchlist { get; init; } = DefaultInstruments.CreateDefaultWatchlist();

    public static UserSettings CreateDefault() => new();
}

/// <summary>Detail chart options. All on by default; an older file without this object gets these defaults.</summary>
public sealed record ChartSettings
{
    /// <summary>Volume bars under the price line.</summary>
    public bool ShowVolume { get; init; } = true;

    /// <summary>Simple moving-average lines for <see cref="MovingAveragePeriods"/>.</summary>
    public bool ShowMovingAverages { get; init; } = true;

    /// <summary>Periods in bars of the shown chart (days on 1M and longer), e.g. 5, 20, 60. At most three.</summary>
    public IReadOnlyList<int> MovingAveragePeriods { get; init; } = MovingAverage.DefaultPeriods;

    /// <summary>Shade pre-market and after-hours parts of intraday US charts.</summary>
    public bool ShowExtendedHours { get; init; } = true;

    /// <summary>Candlesticks instead of the price line on the detailed chart.</summary>
    public bool ShowCandles { get; init; }

    /// <summary>Simple view: no axes or overlays, and the 1D line grows left to right across the whole session.</summary>
    public bool SimpleView { get; init; }
}

public sealed record WindowSettings
{
    public WindowPlacement? Mini { get; init; }
    public WindowPlacement? Expanded { get; init; }

    public WindowPlacement? For(DisplayMode mode) => mode == DisplayMode.Mini ? Mini : Expanded;

    public WindowSettings With(DisplayMode mode, WindowPlacement placement) =>
        mode == DisplayMode.Mini ? this with { Mini = placement } : this with { Expanded = placement };
}

/// <summary>Window rectangle in device-independent pixels.</summary>
public sealed record WindowPlacement(double Left, double Top, double Width, double Height)
{
    [JsonIgnore]
    public bool IsFinite =>
        double.IsFinite(Left) && double.IsFinite(Top) && double.IsFinite(Width) && double.IsFinite(Height);
}

/// <param name="ShowChart">Show as a chart card in expanded mode (US8; the first two are shown).</param>
/// <param name="AverageCost">The user's average purchase price per share; null when not set.</param>
public sealed record WatchlistItem(
    Guid Id,
    string Symbol,
    int DisplayOrder,
    bool IsVisible = true,
    bool ShowInMini = true,
    bool ShowChart = false,
    decimal? AverageCost = null);

public sealed record IndexPreference(string Symbol, bool ShowInMini);
