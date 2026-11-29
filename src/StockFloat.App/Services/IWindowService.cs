namespace StockFloat.App.Services;

/// <summary>Opens secondary windows and controls the main window lifetime (keeps view types out of view models).</summary>
public interface IWindowService
{
    void OpenSettings();

    void OpenWatchlistManager();

    void HideMain();

    void ShowMain();

    Task ExitAsync();
}
