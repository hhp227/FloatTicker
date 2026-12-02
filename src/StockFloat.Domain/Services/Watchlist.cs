using StockFloat.Domain.Models;

namespace StockFloat.Domain.Services;

public enum WatchlistError
{
    None = 0,
    InvalidSymbol,
    DuplicateSymbol,
    LimitReached,
    NotFound,
    InvalidAverageCost,
}

public sealed record WatchlistChange(IReadOnlyList<WatchlistItem> Items, WatchlistError Error = WatchlistError.None)
{
    public bool Succeeded => Error == WatchlistError.None;
}

/// <summary>Pure watchlist operations (FR-029–FR-031). Every operation returns a new, renumbered list.</summary>
public static class Watchlist
{
    /// <summary>Protects provider subscription and request limits (data-model.md).</summary>
    public const int MaxItems = 30;

    public static async Task<WatchlistChange> AddAsync(
        IReadOnlyList<WatchlistItem> items,
        string? rawSymbol,
        Func<string, CancellationToken, Task<bool>> existsAsync,
        CancellationToken ct)
    {
        if (!Instrument.TryNormalizeSymbol(rawSymbol, out var symbol))
        {
            return new(items, WatchlistError.InvalidSymbol);
        }

        if (items.Any(i => string.Equals(i.Symbol, symbol, StringComparison.OrdinalIgnoreCase)))
        {
            return new(items, WatchlistError.DuplicateSymbol);
        }

        if (items.Count >= MaxItems)
        {
            return new(items, WatchlistError.LimitReached);
        }

        if (!await existsAsync(symbol, ct).ConfigureAwait(false))
        {
            return new(items, WatchlistError.InvalidSymbol);
        }

        var added = new WatchlistItem(Guid.NewGuid(), symbol, items.Count, IsVisible: true, ShowInMini: false);
        return new(Renumber([.. items, added]));
    }

    public static WatchlistChange Remove(IReadOnlyList<WatchlistItem> items, Guid id) =>
        items.Any(i => i.Id == id)
            ? new(Renumber(items.Where(i => i.Id != id)))
            : new(items, WatchlistError.NotFound);

    public static WatchlistChange Move(IReadOnlyList<WatchlistItem> items, Guid id, int newIndex)
    {
        var list = items.ToList();
        var index = list.FindIndex(i => i.Id == id);
        if (index < 0)
        {
            return new(items, WatchlistError.NotFound);
        }

        var item = list[index];
        list.RemoveAt(index);
        list.Insert(Math.Clamp(newIndex, 0, list.Count), item);
        return new(Renumber(list));
    }

    public static WatchlistChange SetVisible(IReadOnlyList<WatchlistItem> items, Guid id, bool visible) =>
        Update(items, id, i => i with { IsVisible = visible });

    public static WatchlistChange SetShowInMini(IReadOnlyList<WatchlistItem> items, Guid id, bool showInMini) =>
        Update(items, id, i => i with { ShowInMini = showInMini });

    public static WatchlistChange SetShowChart(IReadOnlyList<WatchlistItem> items, Guid id, bool showChart) =>
        Update(items, id, i => i with { ShowChart = showChart });

    /// <summary>Sets (or clears with null) the user's average cost; non-positive values are rejected.</summary>
    public static WatchlistChange SetAverageCost(IReadOnlyList<WatchlistItem> items, Guid id, decimal? averageCost) =>
        averageCost is <= 0m
            ? new(items, WatchlistError.InvalidAverageCost)
            : Update(items, id, i => i with { AverageCost = averageCost });

    public static IReadOnlyList<WatchlistItem> RestoreDefaults() => DefaultInstruments.CreateDefaultWatchlist();

    private static WatchlistChange Update(IReadOnlyList<WatchlistItem> items, Guid id, Func<WatchlistItem, WatchlistItem> change) =>
        items.Any(i => i.Id == id)
            ? new(items.Select(i => i.Id == id ? change(i) : i).ToList())
            : new(items, WatchlistError.NotFound);

    private static List<WatchlistItem> Renumber(IEnumerable<WatchlistItem> items) =>
        items.Select((item, i) => item with { DisplayOrder = i }).ToList();
}
