using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using StockFloat.App.Views;

namespace StockFloat.App.Services;

/// <summary>Creates dialogs on demand and owns show/hide/exit of the main window.</summary>
public sealed class WindowService(IServiceProvider services) : IWindowService
{
    private SettingsWindow? _settings;
    private WatchlistManagerWindow? _watchlist;

    public Func<Task>? ExitHandler { get; set; }

    private MainWindow Main => services.GetRequiredService<MainWindow>();

    public void OpenSettings() => _settings = ShowSingle(_settings, () => services.GetRequiredService<SettingsWindow>(), w => _settings = null);

    public void OpenWatchlistManager() => _watchlist = ShowSingle(_watchlist, () => services.GetRequiredService<WatchlistManagerWindow>(), w => _watchlist = null);

    public void HideMain() => Main.Hide();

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
