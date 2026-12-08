using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using StockFloat.App.Controls;

namespace StockFloat.App.Services;

/// <summary>UI theme ids stored in <c>UserSettings.Theme</c>.</summary>
public static class AppThemes
{
    public const string Dark = "Dark";
    public const string Light = "Light";

    /// <summary>Unknown or missing values fall back to dark (the original look).</summary>
    public static string Normalize(string? theme) =>
        string.Equals(theme, Light, StringComparison.OrdinalIgnoreCase) ? Light : Dark;
}

/// <summary>
/// Swaps the color palette (merged dictionary 0 in App.xaml) between Themes/Dark.xaml and Themes/Light.xaml.
/// XAML uses DynamicResource for palette brushes, so most of the UI follows automatically; bindings whose
/// converters look brushes up in code, and controls that draw with resources in OnRender, are refreshed here.
/// </summary>
public static class ThemeManager
{
    public static string Current { get; private set; } = AppThemes.Dark;

    public static void Apply(string? theme, Application? app = null)
    {
        app ??= Application.Current;
        if (app is null)
        {
            return;
        }

        var normalized = AppThemes.Normalize(theme);
        var merged = app.Resources.MergedDictionaries;
        var palette = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/StockFloat;component/Resources/Themes/{normalized}.xaml", UriKind.Absolute),
        };

        if (merged.Count > 0 && merged[0].Source is { } source && source.OriginalString.Contains("/Themes/", StringComparison.Ordinal))
        {
            if (normalized == Current)
            {
                return;
            }

            merged[0] = palette;
        }
        else
        {
            merged.Insert(0, palette);
        }

        Current = normalized;
        foreach (Window window in app.Windows)
        {
            Refresh(window);
        }
    }

    /// <summary>Re-runs bindings (converter-chosen brushes) and redraws custom-rendered controls.</summary>
    private static void Refresh(DependencyObject node)
    {
        var values = node.GetLocalValueEnumerator();
        while (values.MoveNext())
        {
            BindingOperations.GetBindingExpressionBase(node, values.Current.Property)?.UpdateTarget();
        }

        if (node is DetailChart or Sparkline)
        {
            ((UIElement)node).InvalidateVisual();
        }

        if (node is not (Visual or System.Windows.Media.Media3D.Visual3D))
        {
            return;
        }

        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            Refresh(VisualTreeHelper.GetChild(node, i));
        }
    }
}
