using System.Collections.Generic;
using Xunit;

namespace UnitTests;

// Pure high-DPI (PerMonitorV2) and multi-monitor placement math. No Win32 calls,
// so these run on any CI machine.
public sealed class DpiScaleFactorTests
{
    [Theory]
    [InlineData(96, 1.0)]
    [InlineData(120, 1.25)]
    [InlineData(144, 1.5)]
    [InlineData(168, 1.75)]
    [InlineData(192, 2.0)]
    [InlineData(240, 2.5)]
    [InlineData(288, 3.0)]
    public void CommonDpiSteps_MapToExpectedFactors(int dpi, double expected)
    {
        Assert.Equal(expected, DisplayScale.ScaleFactorForDpi(dpi), 9);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-120)]
    [InlineData(int.MinValue)]
    public void AbsurdDpi_FallsBackToBaseline(int dpi)
    {
        Assert.Equal(96, DisplayScale.ClampDpi(dpi));
        Assert.Equal(1.0, DisplayScale.ScaleFactorForDpi(dpi), 9);
    }

    [Theory]
    [InlineData(481)]
    [InlineData(1000)]
    [InlineData(int.MaxValue)]
    public void ExtremeDpi_IsCapped(int dpi)
    {
        Assert.Equal(480, DisplayScale.ClampDpi(dpi));
        Assert.Equal(5.0, DisplayScale.ScaleFactorForDpi(dpi), 9);
    }

    [Theory]
    [InlineData(100, 96, 100)]
    [InlineData(100, 120, 125)]
    [InlineData(100, 144, 150)]
    [InlineData(100, 150, 156)] // 156.25 rounds away from zero
    [InlineData(1, 120, 1)]     // 1.25 rounds down
    [InlineData(3, 120, 4)]     // 3.75 rounds up
    [InlineData(-100, 144, -150)]
    [InlineData(0, 192, 0)]
    public void LogicalToPhysical_RoundsHalfAwayFromZero(int logical, int dpi, int expected)
    {
        Assert.Equal(expected, DisplayScale.LogicalToPhysical(logical, dpi));
    }

    [Fact]
    public void PixelRoundTrip_StaysWithinOnePixel_At200Percent()
    {
        for (int logical = 0; logical < 2000; logical++)
        {
            int physical = DisplayScale.LogicalToPhysical(logical, 192);
            int back = DisplayScale.PhysicalToLogical(physical, 192);
            Assert.InRange(back - logical, -1, 1);
        }
    }

    [Theory]
    [InlineData(125, 96, 125)]
    [InlineData(125, 120, 100)]
    [InlineData(150, 144, 100)]
    [InlineData(-150, 144, -100)]
    public void PhysicalToLogical_InvertsTheScale(int physical, int dpi, int expected)
    {
        Assert.Equal(expected, DisplayScale.PhysicalToLogical(physical, dpi));
    }
}

public sealed class MonitorClampTests
{
    private static readonly DisplayScale.Area Primary = new DisplayScale.Area(0, 0, 1920, 1080);

    [Fact]
    public void WindowInside_StaysPut()
    {
        var window = new DisplayScale.Area(100, 100, 800, 600);
        Assert.Equal(window, DisplayScale.ClampWindow(window, Primary));
    }

    [Theory]
    [InlineData(-50, 100, 0, 100)]       // past the left edge
    [InlineData(100, -30, 100, 0)]       // past the top edge
    [InlineData(1900, 100, 1120, 100)]   // past the right edge (1920 - 800)
    [InlineData(100, 1000, 100, 480)]    // past the bottom edge (1080 - 600)
    public void OverflowingWindow_IsPulledInside(int x, int y, int expectedX, int expectedY)
    {
        var clamped = DisplayScale.ClampWindow(new DisplayScale.Area(x, y, 800, 600), Primary);
        Assert.Equal(expectedX, clamped.X);
        Assert.Equal(expectedY, clamped.Y);
    }

    [Fact]
    public void OversizedWindow_PinsToAreaOrigin()
    {
        var clamped = DisplayScale.ClampWindow(new DisplayScale.Area(500, 500, 4000, 3000), Primary);
        Assert.Equal(0, clamped.X);
        Assert.Equal(0, clamped.Y);
        Assert.Equal(4000, clamped.Width);
    }

    [Fact]
    public void NegativeOffsetMonitor_ClampsIntoItsOwnCoordinates()
    {
        // A secondary monitor sitting left of the primary at a different DPI.
        var left = new DisplayScale.Area(-1920, 0, 1920, 1080);
        var clamped = DisplayScale.ClampWindow(new DisplayScale.Area(-2000, 100, 800, 600), left);
        Assert.Equal(-1920, clamped.X);
        Assert.Equal(100, clamped.Y);
    }

    [Fact]
    public void ZeroSizeWindow_DoesNotMove()
    {
        var clamped = DisplayScale.ClampWindow(new DisplayScale.Area(50, 50, 0, 0), Primary);
        Assert.Equal(50, clamped.X);
        Assert.Equal(50, clamped.Y);
    }
}

public sealed class BestMonitorTests
{
    [Fact]
    public void WindowFullyOnSecondMonitor_PicksIt()
    {
        var monitors = new List<DisplayScale.Area>
        {
            new DisplayScale.Area(0, 0, 1920, 1080),
            new DisplayScale.Area(1920, 0, 1920, 1080),
        };
        Assert.Equal(1, DisplayScale.BestMonitorIndex(new DisplayScale.Area(2000, 100, 800, 600), monitors));
    }

    [Fact]
    public void WindowStraddlingTwoMonitors_PicksTheLargerOverlap()
    {
        var monitors = new List<DisplayScale.Area>
        {
            new DisplayScale.Area(0, 0, 1920, 1080),
            new DisplayScale.Area(1920, 0, 1920, 1080),
        };
        // 120 px overlap on the left, 680 px on the right.
        Assert.Equal(1, DisplayScale.BestMonitorIndex(new DisplayScale.Area(1800, 100, 800, 600), monitors));
    }

    [Fact]
    public void ExactTie_FallsBackToPrimary()
    {
        var monitors = new List<DisplayScale.Area>
        {
            new DisplayScale.Area(0, 0, 1920, 1080),
            new DisplayScale.Area(1920, 0, 1920, 1080),
        };
        Assert.Equal(0, DisplayScale.BestMonitorIndex(new DisplayScale.Area(1520, 100, 800, 600), monitors));
    }

    [Fact]
    public void WindowOnNoMonitor_FallsBackToPrimary()
    {
        var monitors = new List<DisplayScale.Area>
        {
            new DisplayScale.Area(0, 0, 1920, 1080),
            new DisplayScale.Area(1920, 0, 1920, 1080),
        };
        Assert.Equal(0, DisplayScale.BestMonitorIndex(new DisplayScale.Area(5000, 5000, 100, 100), monitors));
    }

    [Fact]
    public void NoMonitors_ReturnsMinusOne()
    {
        Assert.Equal(-1, DisplayScale.BestMonitorIndex(new DisplayScale.Area(0, 0, 100, 100), new List<DisplayScale.Area>()));
        Assert.Equal(-1, DisplayScale.BestMonitorIndex(new DisplayScale.Area(0, 0, 100, 100), null));
    }

    [Fact]
    public void StackedMonitorsWithDifferentHeights_PicksCorrectRow()
    {
        var monitors = new List<DisplayScale.Area>
        {
            new DisplayScale.Area(0, 0, 1920, 1080),
            new DisplayScale.Area(0, 1080, 1920, 1200),
        };
        Assert.Equal(1, DisplayScale.BestMonitorIndex(new DisplayScale.Area(100, 1500, 800, 600), monitors));
        Assert.Equal(0, DisplayScale.BestMonitorIndex(new DisplayScale.Area(100, 100, 800, 600), monitors));
    }
}
