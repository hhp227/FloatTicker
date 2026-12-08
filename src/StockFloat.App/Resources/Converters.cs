using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using StockFloat.App.ViewModels;
using StockFloat.Domain.Enums;

namespace StockFloat.App.Resources;

/// <summary>Maps a price direction to the single set of direction brushes defined in DarkTheme.xaml.</summary>
public sealed class DirectionToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Lookup(value switch
        {
            PriceDirection.Up => "UpBrush",
            PriceDirection.Down => "DownBrush",
            _ => "FlatBrush",
        });

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    internal static Brush Lookup(string key) =>
        Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;
}

public sealed class StatusToneToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        DirectionToBrushConverter.Lookup(value switch
        {
            StatusTone.Ok => "SuccessBrush",
            StatusTone.Warning => "WarningBrush",
            StatusTone.Error => "ErrorBrush",
            _ => "MutedForegroundBrush",
        });

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>true → Visible; false/null → Collapsed. Parameter "invert" flips it. Non-empty strings count as true.</summary>
public sealed class VisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var flag = value switch
        {
            bool b => b,
            string s => s.Length > 0,
            null => false,
            _ => true,
        };
        if (parameter is string p && p.Equals("invert", StringComparison.OrdinalIgnoreCase))
        {
            flag = !flag;
        }

        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
