namespace StockFloat.App.Services;

/// <summary>Opens secondary windows and controls the main window lifetime (keeps view types out of view models).</summary>
public interface IWindowService
{
    void OpenSettings();

    void OpenWatchlistManager();

    /// <summary>Opens (or retargets) the detail chart popup for a row.</summary>
    void OpenChart(ViewModels.QuoteRowViewModel row);

    /// <summary>Shows an in-app notification at the bottom-right of the screen; clicking it shows the main window.</summary>
    void ShowAlert(string title, string body);

    void HideMain();

    void ShowMain();

    Task ExitAsync();
}
