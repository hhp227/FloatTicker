using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;
using StockFloat.Domain.Services;

namespace StockFloat.Domain.Tests;

public class WindowPlacementPolicyTests
{
    private static readonly ScreenArea Primary = new(0, 0, 1920, 1040, IsPrimary: true);
    private static readonly ScreenArea Secondary = new(1920, 0, 1280, 1000, IsPrimary: false);

    [Fact]
    public void NoSavedPlacement_GoesToPrimaryTopRight()
    {
        var p = WindowPlacementPolicy.Resolve(null, [Secondary, Primary], DisplayMode.Mini);

        var (w, h) = WindowPlacementPolicy.DefaultSize(DisplayMode.Mini);
        Assert.Equal(new WindowPlacement(1920 - w - WindowPlacementPolicy.Margin, WindowPlacementPolicy.Margin, w, h), p);
    }

    [Fact]
    public void VisibleSavedPlacement_IsKept()
    {
        var saved = new WindowPlacement(2000, 100, 260, 240);

        Assert.Equal(saved, WindowPlacementPolicy.Resolve(saved, [Primary, Secondary], DisplayMode.Mini));
    }

    [Fact]
    public void PlacementOnDisconnectedMonitor_MovesToPrimaryTopRight()
    {
        var saved = new WindowPlacement(2000, 100, 260, 240);

        var p = WindowPlacementPolicy.Resolve(saved, [Primary], DisplayMode.Mini);

        Assert.Equal(1920 - 260 - WindowPlacementPolicy.Margin, p.Left);
        Assert.Equal(WindowPlacementPolicy.Margin, p.Top);
        Assert.Equal(260, p.Width);
    }

    [Fact]
    public void SlightlyVisiblePlacement_LessThanMinimumOverlap_IsMoved()
    {
        var saved = new WindowPlacement(1920 - 30, 100, 260, 240); // only 30 px visible

        var p = WindowPlacementPolicy.Resolve(saved, [Primary], DisplayMode.Mini);

        Assert.NotEqual(saved.Left, p.Left);
    }

    [Fact]
    public void PartiallyVisiblePlacement_WithEnoughOverlap_IsKept()
    {
        var saved = new WindowPlacement(1920 - 100, -50, 260, 240);

        Assert.Equal(saved, WindowPlacementPolicy.Resolve(saved, [Primary], DisplayMode.Mini));
    }

    [Theory]
    [InlineData(DisplayMode.Mini, 240, 220)]
    [InlineData(DisplayMode.Expanded, 300, 320)]
    public void TooSmall_IsClampedToModeMinimum(DisplayMode mode, double minW, double minH)
    {
        var p = WindowPlacementPolicy.Resolve(new WindowPlacement(100, 100, 50, 40), [Primary], mode);

        Assert.Equal(minW, p.Width);
        Assert.Equal(minH, p.Height);
    }

    [Fact]
    public void NonFiniteValues_UseDefault()
    {
        var p = WindowPlacementPolicy.Resolve(new WindowPlacement(double.NaN, 0, double.PositiveInfinity, 100), [Primary], DisplayMode.Mini);

        Assert.Equal(WindowPlacementPolicy.Resolve(null, [Primary], DisplayMode.Mini), p);
    }

    [Fact]
    public void NoScreens_ReturnsDefaultAtOrigin()
    {
        var p = WindowPlacementPolicy.Resolve(null, [], DisplayMode.Mini);

        Assert.True(p.IsFinite);
        Assert.Equal(0, p.Top);
    }
}
