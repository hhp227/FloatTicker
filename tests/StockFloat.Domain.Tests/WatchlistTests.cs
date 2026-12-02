using StockFloat.Domain.Models;
using StockFloat.Domain.Services;

namespace StockFloat.Domain.Tests;

public class WatchlistTests
{
    private static readonly Func<string, CancellationToken, Task<bool>> AlwaysValid = (_, _) => Task.FromResult(true);

    private static IReadOnlyList<WatchlistItem> Defaults() => DefaultInstruments.CreateDefaultWatchlist();

    [Fact]
    public async Task Add_NormalizesAndAppends()
    {
        var change = await Watchlist.AddAsync(Defaults(), "  mu ", AlwaysValid, CancellationToken.None);

        Assert.True(change.Succeeded);
        var added = change.Items[^1];
        Assert.Equal("MU", added.Symbol);
        Assert.Equal(4, added.DisplayOrder);
        Assert.True(added.IsVisible);
        Assert.False(added.ShowInMini);
    }

    [Theory]
    [InlineData("amd")]
    [InlineData("AMD")]
    [InlineData(" Amd ")]
    public async Task Add_Duplicate_IsRejected(string symbol)
    {
        var items = Defaults();
        var change = await Watchlist.AddAsync(items, symbol, AlwaysValid, CancellationToken.None);

        Assert.Equal(WatchlistError.DuplicateSymbol, change.Error);
        Assert.Same(items, change.Items);
    }

    [Theory]
    [InlineData("")]
    [InlineData("bad symbol")]
    [InlineData("TOOLONGSYMBOL")]
    [InlineData("$$$")]
    public async Task Add_InvalidFormat_IsRejected(string symbol)
    {
        var change = await Watchlist.AddAsync(Defaults(), symbol, AlwaysValid, CancellationToken.None);

        Assert.Equal(WatchlistError.InvalidSymbol, change.Error);
    }

    [Fact]
    public async Task Add_ValidatorRejects_IsInvalid()
    {
        var change = await Watchlist.AddAsync(Defaults(), "ZZZZZZ", (_, _) => Task.FromResult(false), CancellationToken.None);

        Assert.Equal(WatchlistError.InvalidSymbol, change.Error);
    }

    [Fact]
    public async Task Add_AtLimit_IsRejected()
    {
        var items = Enumerable.Range(0, Watchlist.MaxItems)
            .Select(i => new WatchlistItem(Guid.NewGuid(), "S" + i, i))
            .ToList();

        var change = await Watchlist.AddAsync(items, "MU", AlwaysValid, CancellationToken.None);

        Assert.Equal(WatchlistError.LimitReached, change.Error);
    }

    [Fact]
    public void Remove_RenumbersDisplayOrder()
    {
        var items = Defaults();
        var change = Watchlist.Remove(items, items[1].Id);

        Assert.Equal(["SOXL", "NVDA", "AMD"], change.Items.Select(i => i.Symbol));
        Assert.Equal([0, 1, 2], change.Items.Select(i => i.DisplayOrder));
    }

    [Fact]
    public void Remove_Unknown_IsNotFound()
    {
        Assert.Equal(WatchlistError.NotFound, Watchlist.Remove(Defaults(), Guid.NewGuid()).Error);
    }

    [Theory]
    [InlineData(3, 0, new[] { "AMD", "SOXL", "SOXS", "NVDA" })]
    [InlineData(0, 3, new[] { "SOXS", "NVDA", "AMD", "SOXL" })]
    [InlineData(0, 99, new[] { "SOXS", "NVDA", "AMD", "SOXL" })]
    [InlineData(2, -5, new[] { "NVDA", "SOXL", "SOXS", "AMD" })]
    public void Move_ReordersAndRenumbers(int from, int to, string[] expected)
    {
        var items = Defaults();
        var change = Watchlist.Move(items, items[from].Id, to);

        Assert.Equal(expected, change.Items.Select(i => i.Symbol));
        Assert.Equal([0, 1, 2, 3], change.Items.Select(i => i.DisplayOrder));
    }

    [Fact]
    public void SetVisible_And_SetShowInMini_UpdateOnlyTarget()
    {
        var items = Defaults();
        var hidden = Watchlist.SetVisible(items, items[0].Id, false).Items;
        var notMini = Watchlist.SetShowInMini(hidden, items[1].Id, false).Items;

        Assert.False(notMini[0].IsVisible);
        Assert.True(notMini[0].ShowInMini);
        Assert.True(notMini[1].IsVisible);
        Assert.False(notMini[1].ShowInMini);
        Assert.True(notMini[2].IsVisible && notMini[2].ShowInMini);
    }

    [Fact]
    public void SetShowChart_UpdatesOnlyTarget()
    {
        var items = Defaults();
        var changed = Watchlist.SetShowChart(items, items[2].Id, false).Items;

        Assert.False(changed[2].ShowChart);
        Assert.Equal(items[0].ShowChart, changed[0].ShowChart);
    }

    [Fact]
    public void SetAverageCost_SetsAndClears()
    {
        var items = Defaults();
        var set = Watchlist.SetAverageCost(items, items[1].Id, 12.34m);
        var cleared = Watchlist.SetAverageCost(set.Items, items[1].Id, null);

        Assert.True(set.Succeeded);
        Assert.Equal(12.34m, set.Items[1].AverageCost);
        Assert.Null(set.Items[0].AverageCost);
        Assert.Null(cleared.Items[1].AverageCost);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void SetAverageCost_RejectsNonPositive(int value)
    {
        var items = Defaults();
        var change = Watchlist.SetAverageCost(items, items[0].Id, value);

        Assert.Equal(WatchlistError.InvalidAverageCost, change.Error);
        Assert.Same(items, change.Items);
    }

    [Fact]
    public void Defaults_ChartSoxlAndNvda()
    {
        Assert.Equal(["SOXL", "NVDA"], Watchlist.RestoreDefaults().Where(i => i.ShowChart).Select(i => i.Symbol));
    }

    [Fact]
    public void RestoreDefaults_ReturnsFourDefaultSymbols()
    {
        var restored = Watchlist.RestoreDefaults();

        Assert.Equal(["SOXL", "SOXS", "NVDA", "AMD"], restored.Select(i => i.Symbol));
        Assert.All(restored, i => Assert.True(i.IsVisible && i.ShowInMini));
    }
}
