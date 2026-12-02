using Microsoft.Extensions.Time.Testing;
using StockFloat.Data.Persistence;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Tests;

public sealed class JsonSettingsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "stockfloat-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));

    private string SettingsPath => Path.Combine(_dir, "settings.json");

    private JsonSettingsStore CreateStore() => new(_dir, _time);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public async Task Load_NoFile_ReturnsDefaultsWithoutReset()
    {
        var result = await CreateStore().LoadAsync(CancellationToken.None);

        Assert.False(result.WasReset);
        Assert.True(result.Settings.AlwaysOnTop);
        Assert.Equal(["SOXL", "SOXS", "NVDA", "AMD"], result.Settings.Watchlist.Select(w => w.Symbol));
    }

    [Fact]
    public async Task SaveFlushLoad_RoundTripsAllFields()
    {
        var store = CreateStore();
        var settings = UserSettings.CreateDefault() with
        {
            AlwaysOnTop = false,
            DisplayMode = DisplayMode.Expanded,
            CloseBehavior = CloseBehavior.Exit,
            ProviderId = "finnhub",
            Window = new WindowSettings { Mini = new WindowPlacement(10, 20, 240, 200), Expanded = new WindowPlacement(30, 40, 320, 400) },
            Indices = [new IndexPreference("IXIC", true), new IndexPreference("SPX", true)],
            Watchlist = [new WatchlistItem(Guid.NewGuid(), "MU", 0, IsVisible: false, ShowInMini: false, AverageCost: 123.4567m)],
        };

        store.Save(settings);
        await store.FlushAsync(CancellationToken.None);
        var loaded = (await CreateStore().LoadAsync(CancellationToken.None)).Settings;

        Assert.Equal(settings.AlwaysOnTop, loaded.AlwaysOnTop);
        Assert.Equal(settings.DisplayMode, loaded.DisplayMode);
        Assert.Equal(settings.CloseBehavior, loaded.CloseBehavior);
        Assert.Equal(settings.ProviderId, loaded.ProviderId);
        Assert.Equal(settings.Window, loaded.Window);
        Assert.Equal(settings.Indices, loaded.Indices);
        Assert.Equal(settings.Watchlist, loaded.Watchlist);
        Assert.Contains("\"displayMode\": \"Expanded\"", await File.ReadAllTextAsync(SettingsPath));
    }

    [Fact]
    public async Task Save_IsDebounced_UntilTimeElapses()
    {
        var store = CreateStore();
        store.Save(UserSettings.CreateDefault() with { AlwaysOnTop = false });

        Assert.False(File.Exists(SettingsPath));
        _time.Advance(TimeSpan.FromMilliseconds(600));
        await WaitUntilAsync(() => File.Exists(SettingsPath));

        Assert.True(File.Exists(SettingsPath));
    }

    [Fact]
    public async Task Load_MissingFields_UseDefaults_UnknownFieldsIgnored()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(SettingsPath, """{ "schemaVersion": 1, "alwaysOnTop": false, "someFutureField": 42 }""");

        var result = await CreateStore().LoadAsync(CancellationToken.None);

        Assert.False(result.WasReset);
        Assert.False(result.Settings.AlwaysOnTop);
        Assert.Equal(DisplayMode.Mini, result.Settings.DisplayMode);
        Assert.Equal(CloseBehavior.HideToTray, result.Settings.CloseBehavior);
        Assert.Equal(4, result.Settings.Watchlist.Count);
    }

    [Fact]
    public async Task Load_CorruptFile_BacksUpAndResets()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(SettingsPath, "{ this is not json");

        var result = await CreateStore().LoadAsync(CancellationToken.None);

        Assert.True(result.WasReset);
        Assert.True(result.Settings.AlwaysOnTop);
        Assert.Single(Directory.GetFiles(_dir, "settings.corrupt-*.json"));
        Assert.False(File.Exists(SettingsPath));
    }

    [Fact]
    public async Task Load_DuplicateSymbols_AreRemovedAndRenumbered()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(SettingsPath, $$"""
            { "watchlist": [
                { "id": "{{Guid.NewGuid()}}", "symbol": "nvda", "displayOrder": 5 },
                { "id": "{{Guid.NewGuid()}}", "symbol": "NVDA", "displayOrder": 1 },
                { "id": "{{Guid.NewGuid()}}", "symbol": "AMD", "displayOrder": 9 } ] }
            """);

        var settings = (await CreateStore().LoadAsync(CancellationToken.None)).Settings;

        Assert.Equal(["NVDA", "AMD"], settings.Watchlist.Select(w => w.Symbol));
        Assert.Equal([0, 1], settings.Watchlist.Select(w => w.DisplayOrder));
    }

    [Fact]
    public async Task Load_InvalidSymbol_IsDropped()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(SettingsPath, $$"""
            { "watchlist": [ { "id": "{{Guid.NewGuid()}}", "symbol": "bad symbol!" }, { "id": "{{Guid.NewGuid()}}", "symbol": "MU" } ] }
            """);

        var settings = (await CreateStore().LoadAsync(CancellationToken.None)).Settings;

        Assert.Equal(["MU"], settings.Watchlist.Select(w => w.Symbol));
    }

    [Fact]
    public async Task Load_NewerSchema_IsNotOverwritten()
    {
        Directory.CreateDirectory(_dir);
        const string json = """{ "schemaVersion": 99, "alwaysOnTop": false }""";
        await File.WriteAllTextAsync(SettingsPath, json);
        var store = CreateStore();

        var result = await store.LoadAsync(CancellationToken.None);
        store.Save(result.Settings with { AlwaysOnTop = true });
        await store.FlushAsync(CancellationToken.None);

        Assert.False(result.Settings.AlwaysOnTop);
        Assert.Equal(json, await File.ReadAllTextAsync(SettingsPath));
    }

    [Fact]
    public async Task Flush_LeavesNoTempFile()
    {
        var store = CreateStore();
        store.Save(UserSettings.CreateDefault());
        await store.FlushAsync(CancellationToken.None);
        store.Save(UserSettings.CreateDefault() with { AlwaysOnTop = false });
        await store.FlushAsync(CancellationToken.None);

        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        Assert.False((await CreateStore().LoadAsync(CancellationToken.None)).Settings.AlwaysOnTop);
    }

    [Fact]
    public async Task Reset_BacksUpAndReturnsDefaults()
    {
        var store = CreateStore();
        store.Save(UserSettings.CreateDefault() with { AlwaysOnTop = false });
        await store.FlushAsync(CancellationToken.None);

        var settings = await store.ResetAsync(CancellationToken.None);

        Assert.True(settings.AlwaysOnTop);
        Assert.Single(Directory.GetFiles(_dir, "settings.backup-*.json"));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(20);
        }
    }
}
