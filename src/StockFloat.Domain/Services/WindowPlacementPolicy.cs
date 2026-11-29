using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;

namespace StockFloat.Domain.Services;

/// <summary>A monitor work area in DIP.</summary>
public sealed record ScreenArea(double Left, double Top, double Width, double Height, bool IsPrimary)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
}

/// <summary>
/// Decides where the floating window opens (FR-001, FR-005, research R10). Pure, so it is unit-tested without WPF.
/// </summary>
public static class WindowPlacementPolicy
{
    public const double Margin = 16;

    /// <summary>A saved window must overlap a screen by at least this much (both axes) to be kept.</summary>
    public const double MinimumVisible = 48;

    public static (double Width, double Height) MinimumSize(DisplayMode mode) =>
        mode == DisplayMode.Mini ? (240, 220) : (300, 320);

    public static (double Width, double Height) DefaultSize(DisplayMode mode) =>
        mode == DisplayMode.Mini ? (330, 440) : (420, 820);

    public static WindowPlacement Resolve(WindowPlacement? saved, IReadOnlyList<ScreenArea> screens, DisplayMode mode)
    {
        var (minW, minH) = MinimumSize(mode);
        var usable = saved is { IsFinite: true } ? saved : null;
        var (w, h) = usable is null
            ? DefaultSize(mode)
            : (Math.Max(usable.Width, minW), Math.Max(usable.Height, minH));

        if (screens.Count == 0)
        {
            return usable is null ? new WindowPlacement(0, 0, w, h) : usable with { Width = w, Height = h };
        }

        if (usable is not null)
        {
            var candidate = usable with { Width = w, Height = h };
            if (screens.Any(s => IsVisibleOn(candidate, s)))
            {
                return candidate;
            }
        }

        var primary = screens.FirstOrDefault(s => s.IsPrimary) ?? screens[0];
        return new WindowPlacement(primary.Right - w - Margin, primary.Top + Margin, w, h);
    }

    private static bool IsVisibleOn(WindowPlacement p, ScreenArea s)
    {
        var overlapW = Math.Min(p.Left + p.Width, s.Right) - Math.Max(p.Left, s.Left);
        var overlapH = Math.Min(p.Top + p.Height, s.Bottom) - Math.Max(p.Top, s.Top);
        return overlapW >= MinimumVisible && overlapH >= MinimumVisible;
    }
}
