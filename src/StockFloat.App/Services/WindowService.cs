using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using StockFloat.App.ViewModels;
using StockFloat.App.Views;
using StockFloat.Domain.Services;

namespace StockFloat.App.Services;

/// <summary>Creates dialogs on demand and owns show/hide/exit of the main window.</summary>
public sealed class WindowService(IServiceProvider services) : IWindowService
{
    private SettingsWindow? _settings;
    private WatchlistManagerWindow? _watchlist;
    private ChartWindow? _chart;
    private AlertToastWindow? _toast;

    public Func<Task>? ExitHandler { get; set; }

    private MainWindow Main => services.GetRequiredService<MainWindow>();

    public void OpenSettings() => _settings = ShowSingle(_settings, () => services.GetRequiredService<SettingsWindow>(), w => _settings = null);

    public void OpenWatchlistManager() => _watchlist = ShowSingle(_watchlist, () => services.GetRequiredService<WatchlistManagerWindow>(), w => _watchlist = null);

    public void OpenChart(QuoteRowViewModel row)
    {
        var vm = new ChartDetailViewModel(
            row,
            services.GetRequiredService<MarketSessionCalculator>(),
            services.GetRequiredService<SettingsService>(),
            services.GetRequiredService<StockFloat.Data.Services.MarketDataService>());
        if (_chart is not null)
        {
            _chart.SetDetail(vm);
            _chart.Activate();
            return;
        }

        _chart = ShowSingle<ChartWindow>(null, () =>
        {
            var window = new ChartWindow();
            window.SetDetail(vm);
            return window;
        }, _ => _chart = null);
    }

    public void ShowAlert(string title, string body)
    {
        if (_toast is null)
        {
            _toast = new AlertToastWindow();
            _toast.Clicked += (_, _) => ShowMain();
        }

        _toast.ShowAlert(title, body);
    }

    public void HideMain()
    {
        _chart?.Close(); // its live updates stop while the main window is hidden
        Main.Hide();
    }

    public void ShowMain()
    {
        var main = Main;
        services.GetRequiredService<WindowPlacementService>().EnsureVisible(main);
        main.Show();
        main.Activate();
    }

    public Task ExitAsync() => ExitHandler?.Invoke() ?? Task.CompletedTask;

    private T ShowSingle<T>(T? existing, Func<T> create, Action<T> closed)
        where T : Window
    {
        if (existing is not null)
        {
            existing.Activate();
            return existing;
        }

        var main = Main;
        if (!main.IsVisible)
        {
            ShowMain();
        }

        var window = create();
        window.Owner = main;
        window.Topmost = main.Topmost;
        window.Closed += (_, _) => closed(window);
        window.Show();
        return window;
    }
}
