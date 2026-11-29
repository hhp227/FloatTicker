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
    public WindowSettings Window { get; init; } = new();
    public IReadOnlyList<IndexPreference> Indices { get; init; } = DefaultInstruments.DefaultIndexPreferences;
    public IReadOnlyList<WatchlistItem> Watchlist { get; init; } = DefaultInstruments.CreateDefaultWatchlist();

    public static UserSettings CreateDefault() => new();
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
public sealed record WatchlistItem(Guid Id, string Symbol, int DisplayOrder, bool IsVisible = true, bool ShowInMini = true, bool ShowChart = false);

public sealed record IndexPreference(string Symbol, bool ShowInMini);
