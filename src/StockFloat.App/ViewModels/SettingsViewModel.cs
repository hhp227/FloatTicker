using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockFloat.App.Localization;
using StockFloat.App.Services;
using StockFloat.Data.Logging;
using StockFloat.Data.Persistence;
using StockFloat.Data.Providers;
using StockFloat.Data.Services;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Services;

namespace StockFloat.App.ViewModels;

public sealed record ProviderOption(string Id, string DisplayName, bool RequiresApiKey)
{
    public override string ToString() => Localizer.Current.ProviderName(Id, DisplayName);
}

/// <summary>Language choice; the "auto" label is localized, language names are shown in their own language.</summary>
public sealed record LanguageOption(string Code)
{
    public override string ToString() => Code switch
    {
        AppLanguages.English => "English",
        AppLanguages.Korean => "한국어",
        _ => Localizer.Current.Get("Settings.LanguageAuto"),
    };
}

/// <summary>Settings dialog. Changes apply and persist immediately. The API key is never shown or stored in settings.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settings;
    private readonly MainViewModel _main;
    private readonly ProviderRegistry _registry;
    private readonly ISecretStore _secrets;
    private readonly MarketDataService _market;

    public SettingsViewModel(SettingsService settings, MainViewModel main, ProviderRegistry registry, ISecretStore secrets, MarketDataService market)
    {
        _settings = settings;
        _main = main;
        _registry = registry;
        _secrets = secrets;
        _market = market;
        AlwaysOnTop = main.AlwaysOnTop;
        HideToTrayOnClose = settings.Current.CloseBehavior == CloseBehavior.HideToTray;
        IsLightTheme = AppThemes.Normalize(settings.Current.Theme) == AppThemes.Light;
        Languages = [new(AppLanguages.Auto), new(AppLanguages.English), new(AppLanguages.Korean)];
        SelectedLanguage = Languages.First(l => l.Code == AppLanguages.Normalize(settings.Current.Language));
        Providers = registry.Registrations.Select(r => new ProviderOption(r.Id, r.DisplayName, r.RequiresApiKey)).ToList();
        SelectedProvider = Providers.FirstOrDefault(p => string.Equals(p.Id, settings.Current.ProviderId, StringComparison.OrdinalIgnoreCase))
                           ?? Providers.First(p => p.Id == ProviderRegistry.MockId);
        CostAlertEnabled = settings.Current.CostAlertEnabled;
        YahooIndicesEnabled = settings.Current.YahooIndicesEnabled;
        CostAlertThresholdText = settings.Current.CostAlertThresholdPercent.ToString("0.##", CultureInfo.InvariantCulture);
        UpdateKeyStatus();
    }

    public IReadOnlyList<ProviderOption> Providers { get; }

    /// <summary>Indices from Yahoo Finance when the data source has none; applied by restarting the current provider.</summary>
    [ObservableProperty] public partial bool YahooIndicesEnabled { get; set; }

    partial void OnYahooIndicesEnabledChanged(bool value)
    {
        _settings.Update(s => s with { YahooIndicesEnabled = value });
        _registry.OverlayEnabled = value;
        _ = _market.SwitchProviderAsync(_market.ProviderId ?? _settings.Current.ProviderId, CancellationToken.None);
    }

    [ObservableProperty] public partial bool CostAlertEnabled { get; set; }

    partial void OnCostAlertEnabledChanged(bool value) => _settings.Update(s => s with { CostAlertEnabled = value });

    /// <summary>The ± band in percent as typed; saved when it is a valid number.</summary>
    [ObservableProperty] public partial string CostAlertThresholdText { get; set; } = string.Empty;

    [ObservableProperty] public partial string? CostAlertError { get; private set; }

    partial void OnCostAlertThresholdTextChanged(string value)
    {
        var text = value.Trim().TrimEnd('%').Trim();
        if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var percent)
            && CostAlertTracker.IsValidThreshold(percent))
        {
            CostAlertError = null;
            if (percent != _settings.Current.CostAlertThresholdPercent)
            {
                _settings.Update(s => s with { CostAlertThresholdPercent = percent });
            }
        }
        else
        {
            CostAlertError = L.Get("Settings.CostAlertInvalid");
        }
    }

    public IReadOnlyList<LanguageOption> Languages { get; }

    [ObservableProperty] public partial LanguageOption SelectedLanguage { get; set; }

    partial void OnSelectedLanguageChanged(LanguageOption value)
    {
        _settings.Update(s => s with { Language = value.Code });
        Localizer.Current.Apply(value.Code);
        UpdateKeyStatus();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDarkTheme))]
    public partial bool IsLightTheme { get; set; }

    public bool IsDarkTheme
    {
        get => !IsLightTheme;
        set => IsLightTheme = !value;
    }

    partial void OnIsLightThemeChanged(bool value)
    {
        var theme = value ? AppThemes.Light : AppThemes.Dark;
        _settings.Update(s => s with { Theme = theme });
        ThemeManager.Apply(theme);
    }

    [ObservableProperty] public partial bool AlwaysOnTop { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExitOnClose))]
    public partial bool HideToTrayOnClose { get; set; }

    public bool ExitOnClose
    {
        get => !HideToTrayOnClose;
        set => HideToTrayOnClose = !value;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedRequiresKey))]
    public partial ProviderOption SelectedProvider { get; set; }

    public bool SelectedRequiresKey => SelectedProvider.RequiresApiKey;

    [ObservableProperty] public partial string KeyStatus { get; private set; } = string.Empty;

    [ObservableProperty] public partial bool HasStoredKey { get; private set; }

    [ObservableProperty] public partial string? DataSourceMessage { get; private set; }

    /// <summary>Saves the key (if given) and switches to the selected provider.</summary>
    [RelayCommand]
    private async Task ApplyDataSourceAsync(string? apiKey)
    {
        var provider = SelectedProvider;
        if (provider.RequiresApiKey)
        {
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                SecretRedactor.RegisterSecret(apiKey.Trim());
                _secrets.SetApiKey(provider.Id, apiKey);
            }
            else if (!_registry.HasApiKey(provider.Id))
            {
                DataSourceMessage = L.Format("Settings.EnterKey", provider);
                return;
            }
        }

        _settings.Update(s => s with { ProviderId = provider.Id });
        await _market.SwitchProviderAsync(provider.Id, CancellationToken.None).ConfigureAwait(true);
        UpdateKeyStatus();
        DataSourceMessage = _market.ProviderId == provider.Id && provider.Id != ProviderRegistry.MockId
            ? L.Format("Settings.UsingProvider", provider)
            : L.Get("Settings.UsingDemo");
    }

    [RelayCommand]
    private async Task RemoveKeyAsync()
    {
        var provider = SelectedProvider;
        _secrets.DeleteApiKey(provider.Id);
        if (string.Equals(_market.ProviderId, provider.Id, StringComparison.OrdinalIgnoreCase))
        {
            _settings.Update(s => s with { ProviderId = ProviderRegistry.MockId });
            await _market.SwitchProviderAsync(ProviderRegistry.MockId, CancellationToken.None).ConfigureAwait(true);
        }

        UpdateKeyStatus();
        DataSourceMessage = L.Get(HasStoredKey ? "Settings.KeyFromEnvCannotRemove" : "Settings.KeyRemoved");
    }

    partial void OnSelectedProviderChanged(ProviderOption value)
    {
        DataSourceMessage = null;
        UpdateKeyStatus();
    }

    partial void OnAlwaysOnTopChanged(bool value) => _main.AlwaysOnTop = value;

    partial void OnHideToTrayOnCloseChanged(bool value) =>
        _settings.Update(s => s with { CloseBehavior = value ? CloseBehavior.HideToTray : CloseBehavior.Exit });

    private void UpdateKeyStatus()
    {
        // SelectedProvider can be null while the constructor initializes properties.
        if (SelectedProvider is not { RequiresApiKey: true } provider)
        {
            KeyStatus = string.Empty;
            HasStoredKey = false;
            return;
        }

        var fromEnv = new EnvironmentSecretStore().GetApiKey(provider.Id) is not null;
        HasStoredKey = _registry.HasApiKey(provider.Id);
        KeyStatus = fromEnv
            ? L.Format("Settings.KeyFromEnv", EnvironmentSecretStore.VariableName(provider.Id))
            : L.Get(HasStoredKey ? "Settings.KeySaved" : "Settings.NoKey");
    }

    private static Localizer L => Localizer.Current;
}
