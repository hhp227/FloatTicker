using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockFloat.App.Localization;
using StockFloat.App.Services;
using StockFloat.Data.Services;
using StockFloat.Domain.Models;
using StockFloat.Domain.Services;

namespace StockFloat.App.ViewModels;

public sealed partial class WatchlistItemViewModel(WatchlistItem item, Action<WatchlistItemViewModel> changed) : ObservableObject
{
    public Guid Id { get; } = item.Id;

    public string Symbol { get; } = item.Symbol;

    [ObservableProperty] public partial bool IsVisible { get; set; } = item.IsVisible;

    [ObservableProperty] public partial bool ShowInMini { get; set; } = item.ShowInMini;

    [ObservableProperty] public partial bool ShowChart { get; set; } = item.ShowChart;

    partial void OnIsVisibleChanged(bool value) => changed(this);

    partial void OnShowChartChanged(bool value) => changed(this);

    partial void OnShowInMiniChanged(bool value) => changed(this);
}

/// <summary>Search, add (validated, no duplicates), remove, reorder, show/hide, restore defaults (US6, FR-029–FR-031).</summary>
public sealed partial class WatchlistManagerViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan SearchDebounce = TimeSpan.FromMilliseconds(300);
    private readonly MarketDataService _market;
    private readonly SettingsService _settings;
    private readonly MainViewModel _main;
    private CancellationTokenSource? _searchCts;
    private bool _rebuilding;

    public WatchlistManagerViewModel(MarketDataService market, SettingsService settings, MainViewModel main)
    {
        _market = market;
        _settings = settings;
        _main = main;
        RebuildItems();
    }

    public ObservableCollection<WatchlistItemViewModel> Items { get; } = [];

    public void Dispose()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
    }

    public ObservableCollection<SearchHit> Results { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial string Query { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial SearchHit? SelectedResult { get; set; }

    [ObservableProperty] public partial string? Message { get; private set; }

    [ObservableProperty] public partial bool IsError { get; private set; }

    [ObservableProperty] public partial bool IsBusy { get; private set; }

    /// <summary>Asks the user to confirm (provided by the view; defaults to "no").</summary>
    public Func<string, bool> Confirm { get; set; } = _ => false;

    partial void OnQueryChanged(string value) => _ = SearchAsync(value);

    private bool CanAdd() => !IsBusy && (SelectedResult is not null || !string.IsNullOrWhiteSpace(Query));

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private async Task AddAsync()
    {
        var raw = SelectedResult?.Symbol ?? Query;
        IsBusy = true;
        try
        {
            var change = await Watchlist.AddAsync(_settings.Current.Watchlist, raw, _market.SymbolExistsAsync, CancellationToken.None).ConfigureAwait(true);
            Instrument.TryNormalizeSymbol(raw, out var symbol);
            if (!change.Succeeded)
            {
                ShowMessage(change.Error switch
                {
                    WatchlistError.DuplicateSymbol => L.Format("Wl.Duplicate", symbol),
                    WatchlistError.LimitReached => L.Format("Wl.Limit", Watchlist.MaxItems),
                    _ => L.Format("Wl.Invalid", raw.Trim()),
                }, error: true);
                return;
            }

            await CommitAsync(change.Items).ConfigureAwait(true);
            ShowMessage(L.Format("Wl.Added", symbol), error: false);
            Query = string.Empty;
            SelectedResult = null;
            Results.Clear();
        }
        finally
        {
            IsBusy = false;
            AddCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand]
    private Task RemoveAsync(WatchlistItemViewModel? item) =>
        item is null ? Task.CompletedTask : CommitAsync(Watchlist.Remove(_settings.Current.Watchlist, item.Id).Items);

    [RelayCommand]
    private Task MoveUpAsync(WatchlistItemViewModel? item) => MoveAsync(item, -1);

    [RelayCommand]
    private Task MoveDownAsync(WatchlistItemViewModel? item) => MoveAsync(item, +1);

    [RelayCommand]
    private async Task RestoreDefaultsAsync()
    {
        if (!Confirm(L.Get("Wl.RestoreConfirm")))
        {
            return;
        }

        await CommitAsync(Watchlist.RestoreDefaults()).ConfigureAwait(true);
        ShowMessage(L.Get("Wl.Restored"), error: false);
    }

    private Task MoveAsync(WatchlistItemViewModel? item, int delta)
    {
        if (item is null)
        {
            return Task.CompletedTask;
        }

        var index = Items.IndexOf(item);
        return CommitAsync(Watchlist.Move(_settings.Current.Watchlist, item.Id, index + delta).Items);
    }

    private void OnItemChanged(WatchlistItemViewModel item)
    {
        if (_rebuilding)
        {
            return;
        }

        var items = Watchlist.SetVisible(_settings.Current.Watchlist, item.Id, item.IsVisible).Items;
        items = Watchlist.SetShowInMini(items, item.Id, item.ShowInMini).Items;
        items = Watchlist.SetShowChart(items, item.Id, item.ShowChart).Items;
        if (item.ShowChart && items.Count(i => i.ShowChart && i.IsVisible) > MainViewModel.MaxChartCards)
        {
            ShowMessage(L.Format("Wl.ChartLimit", MainViewModel.MaxChartCards), error: false);
        }

        _ = CommitAsync(items);
    }

    private async Task CommitAsync(IReadOnlyList<WatchlistItem> items)
    {
        _settings.Update(s => s with { Watchlist = items });
        RebuildItems();
        await _main.ReloadWatchlistAsync().ConfigureAwait(true);
    }

    private void RebuildItems()
    {
        _rebuilding = true;
        try
        {
            Items.Clear();
            foreach (var item in _settings.Current.Watchlist.OrderBy(i => i.DisplayOrder))
            {
                Items.Add(new WatchlistItemViewModel(item, OnItemChanged));
            }
        }
        finally
        {
            _rebuilding = false;
        }
    }

    private async Task SearchAsync(string query)
    {
        if (_searchCts is not null)
        {
            await _searchCts.CancelAsync().ConfigureAwait(true);
            _searchCts.Dispose();
        }

        var cts = _searchCts = new CancellationTokenSource();
        try
        {
            await Task.Delay(SearchDebounce, cts.Token).ConfigureAwait(true);
            var result = string.IsNullOrWhiteSpace(query)
                ? SearchResult.Empty
                : await _market.SearchAsync(query, cts.Token).ConfigureAwait(true);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            Results.Clear();
            foreach (var hit in result.Hits)
            {
                Results.Add(hit);
            }

            if (result.Error is { } error)
            {
                ShowMessage(L.Format("Wl.SearchFailed", error), error: true);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static Localizer L => Localizer.Current;

    private void ShowMessage(string text, bool error)
    {
        Message = text;
        IsError = error;
    }
}
