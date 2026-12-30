using Avalonia;
using Client.Application.Ports;
using Client.Services.Overlay.Linux;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Client.Application.Tests;

/// <summary>Marks on a wrong monitor are worse than none, so a monitor is found for sure or not at all.</summary>
public sealed class PortalMonitorTests
{
    private static readonly PixelRect[] Two = [new(0, 360, 1920, 1080), new(1920, 0, 2560, 1440)];
    private static readonly PixelRect[] Twins = [new(0, 0, 1920, 1080), new(1920, 0, 1920, 1080)];

    [Fact]
    public void MonitorIsFoundByPositionAndSize()
    {
        Assert.Equal(0, PortalMonitor.Find(Input(1920, 1080, (0, 360)), Two));
        Assert.Equal(1, PortalMonitor.Find(Input(2560, 1440, (1920, 0)), Two));
        Assert.Equal(1, PortalMonitor.Find(Input(1920, 1080, (1920, 0)), Twins));
    }

    [Fact]
    public void WithoutPositionOnlyAnUnmistakableSizeIsEnough()
    {
        Assert.Null(PortalMonitor.Find(Input(1920, 1080), Twins));
        Assert.Equal(0, PortalMonitor.Find(Input(1920, 1080), [new PixelRect(0, 0, 1920, 1080), new PixelRect(1920, 0, 1920, 1200)]));
    }

    [Fact]
    public void ScaledDesktopIsMatchedInTheUnitsOfTheCompositor()
    {
        // 150%: X11 counts in pixels, the compositor in larger units, rounded
        PixelRect[] screens = [new(0, 0, 2560, 1440), new(2560, 0, 2560, 1440)];

        Assert.Equal(1, PortalMonitor.Find(Input(1707, 960, (1707, 0)), screens));
    }

    [Fact]
    public void WindowOrUnknownSizeOrPlaceGivesNone()
    {
        Assert.Null(PortalMonitor.Find(Input(1920, 1080, (0, 360), PipeWireSourceKind.Window), Two));
        Assert.Null(PortalMonitor.Find(Input(0, 0, (0, 360)), Two));
        Assert.Null(PortalMonitor.Find(Input(1920, 1080, (100, 360)), Two));
        Assert.Null(PortalMonitor.Find(Input(1920, 1080, (0, 0)), []));
    }

    private static PipeWireVideoInput Input(int width, int height, (int X, int Y)? position = null,
        PipeWireSourceKind kind = PipeWireSourceKind.Monitor) =>
        new(1, new SafeFileHandle(), width, height, kind, position);
}
