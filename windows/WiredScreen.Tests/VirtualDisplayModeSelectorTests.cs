using WiredScreen.Display.Smart;

namespace WiredScreen.Tests;

public sealed class VirtualDisplayModeSelectorTests
{
    [Fact]
    public void AutoKeepsHighDetailCompatibleModeOverSmallAspectMatch()
    {
        var selected = VirtualDisplayModeSelector.Select(
            [new(1152, 720, 60), new(1920, 1080, 60), new(2560, 1440, 60)], 2304, 1440, 60, true);
        Assert.Equal(new DisplayModeInfo(1920, 1080, 60), selected);
    }

    [Fact]
    public void PrefersNativeThenComparableSameAspectAtRequestedRefresh()
    {
        DisplayModeInfo[] modes = [new(1920, 1080, 60), new(1920, 1200, 90), new(1920, 1200, 60), new(2304, 1440, 60)];
        Assert.Equal(modes[3], VirtualDisplayModeSelector.Select(modes, 2304, 1440, 60, true));
        Assert.Equal(modes[2], VirtualDisplayModeSelector.Select(modes[..3], 2304, 1440, 60, true));
    }

    [Fact]
    public void RespectsDecoderLimitsInAutomaticAndManualModes()
    {
        DisplayModeInfo[] modes = [new(1340, 800, 60), new(1920, 1200, 60), new(2304, 1440, 60)];
        Assert.Equal(modes[1], VirtualDisplayModeSelector.Select(modes, 2304, 1440, 60, true, 1920, 1200));
        Assert.Null(VirtualDisplayModeSelector.Select(modes, 2304, 1440, 60, false, 1920, 1200));
        Assert.Equal(modes[0], VirtualDisplayModeSelector.Select(modes, 1340, 800, 60, false, 1920, 1200));
    }

    [Fact]
    public void ManualModeNeverSubstitutesADifferentResolution()
    {
        DisplayModeInfo[] modes = [new(1152, 720, 60), new(1920, 1080, 60)];
        Assert.Equal(modes[0], VirtualDisplayModeSelector.Select(modes, 1152, 720, 60, false));
        Assert.Null(VirtualDisplayModeSelector.Select(modes, 1280, 800, 60, false));
    }
}
