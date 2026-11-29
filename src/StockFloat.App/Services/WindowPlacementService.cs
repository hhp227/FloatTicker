using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;
using StockFloat.Domain.Services;

namespace StockFloat.App.Services;

/// <summary>Restores/saves the window rectangle per display mode (FR-004, FR-005) using <see cref="WindowPlacementPolicy"/>.</summary>
public sealed class WindowPlacementService(SettingsService settings)
{
    private bool _applying;
    private DisplayMode _mode;

    public void Attach(Window window, DisplayMode mode)
    {
        _mode = mode;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        new WindowInteropHelper(window).EnsureHandle();
        Apply(window, mode);
        window.LocationChanged += (_, _) => Save(window);
        window.SizeChanged += (_, _) => Save(window);
    }

    /// <summary>Saves the rectangle of <paramref name="from"/> and applies the stored one for <paramref name="to"/>.</summary>
    public void SwitchMode(Window window, DisplayMode from, DisplayMode to)
    {
        Save(window);
        _mode = to;
        Apply(window, to);
    }

    /// <summary>Re-applies the stored placement, e.g. when the window is shown again after a monitor change.</summary>
    public void EnsureVisible(Window window) => Apply(window, _mode);

    public void Save(Window window)
    {
        if (_applying || window.WindowState != WindowState.Normal || !double.IsFinite(window.Left))
        {
            return;
        }

        var placement = new WindowPlacement(window.Left, window.Top, window.ActualWidth > 0 ? window.ActualWidth : window.Width,
            window.ActualHeight > 0 ? window.ActualHeight : window.Height);
        settings.Update(s => s with { Window = s.Window.With(_mode, placement) });
    }

    private void Apply(Window window, DisplayMode mode)
    {
        var (minW, minH) = WindowPlacementPolicy.MinimumSize(mode);
        var placement = WindowPlacementPolicy.Resolve(settings.Current.Window.For(mode), GetScreens(window), mode);
        _applying = true;
        try
        {
            window.MinWidth = minW;
            window.MinHeight = minH;
            window.Left = placement.Left;
            window.Top = placement.Top;
            window.Width = placement.Width;
            window.Height = placement.Height;
        }
        finally
        {
            _applying = false;
        }
    }

    /// <summary>Monitor work areas converted from device pixels to DIP using the window's DPI.</summary>
    private static List<ScreenArea> GetScreens(Window window)
    {
        var transform = PresentationSource.FromVisual(window)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var result = new List<ScreenArea>();
        foreach (var screen in System.Windows.Forms.Screen.AllScreens)
        {
            var wa = screen.WorkingArea;
            var topLeft = transform.Transform(new Point(wa.Left, wa.Top));
            var bottomRight = transform.Transform(new Point(wa.Right, wa.Bottom));
            result.Add(new ScreenArea(topLeft.X, topLeft.Y, bottomRight.X - topLeft.X, bottomRight.Y - topLeft.Y, screen.Primary));
        }

        return result;
    }
}
