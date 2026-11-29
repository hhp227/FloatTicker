using System.Globalization;
using System.Windows;

namespace StockFloat.App.Localization;

/// <summary>Supported UI languages. Stored in settings as "auto" | "en" | "ko".</summary>
public static class AppLanguages
{
    public const string Auto = "auto";
    public const string English = "en";
    public const string Korean = "ko";

    public static string Normalize(string? value) => value?.ToLowerInvariant() switch
    {
        English => English,
        Korean => Korean,
        _ => Auto,
    };
}

/// <summary>
/// Runtime language switch. XAML uses <c>{DynamicResource L.Key}</c> (updated in place); code calls
/// <see cref="Get"/>/<see cref="Format"/> and re-renders on <see cref="LanguageChanged"/>.
/// </summary>
public sealed class Localizer
{
    private readonly ResourceDictionary _resources = [];
    private IReadOnlyDictionary<string, string> _table = StringTable.English;

    private Localizer()
    {
        var missing = StringTable.English.Keys.Except(StringTable.Korean.Keys)
            .Concat(StringTable.Korean.Keys.Except(StringTable.English.Keys)).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException("String tables differ: " + string.Join(", ", missing));
        }
    }

    public static Localizer Current { get; } = new();

    /// <summary>The effective language ("en" or "ko").</summary>
    public string Language { get; private set; } = AppLanguages.English;

    public bool IsKorean => Language == AppLanguages.Korean;

    public event EventHandler? LanguageChanged;

    public static string Resolve(string setting)
    {
        var normalized = AppLanguages.Normalize(setting);
        if (normalized != AppLanguages.Auto)
        {
            return normalized;
        }

        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == AppLanguages.Korean ? AppLanguages.Korean : AppLanguages.English;
    }

    /// <summary>Applies a language setting ("auto" | "en" | "ko") to the app resources and raises <see cref="LanguageChanged"/>.</summary>
    public void Apply(string setting, Application? app = null)
    {
        Language = Resolve(setting);
        _table = IsKorean ? StringTable.Korean : StringTable.English;

        app ??= Application.Current;
        if (app is not null)
        {
            if (!app.Resources.MergedDictionaries.Contains(_resources))
            {
                app.Resources.MergedDictionaries.Add(_resources);
            }

            foreach (var (key, value) in _table)
            {
                _resources["L." + key] = value;
            }
        }

        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    public string Get(string key) => _table.TryGetValue(key, out var value) ? value : key;

    public string Format(string key, params object?[] args) =>
        string.Format(CultureInfo.InvariantCulture, Get(key), args);

    /// <summary>Localized provider name, falling back to the provider's own display name.</summary>
    public string ProviderName(string? providerId, string fallback) =>
        providerId is not null && _table.TryGetValue("Provider." + providerId, out var name) ? name : fallback;
}
