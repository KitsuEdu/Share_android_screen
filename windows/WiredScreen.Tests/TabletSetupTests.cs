using WiredScreen.Core.Protocol;
using WiredScreen.Display.Smart;

namespace WiredScreen.Tests;

public sealed class TabletSetupTests
{
    [Theory]
    [InlineData(false, 0u, false, false, VirtualDisplayDriverState.NotInstalled)]
    [InlineData(true, 22u, false, false, VirtualDisplayDriverState.InstalledDisabled)]
    [InlineData(true, 14u, false, false, VirtualDisplayDriverState.RestartRequired)]
    [InlineData(true, 43u, false, false, VirtualDisplayDriverState.DriverError)]
    [InlineData(true, 0u, true, true, VirtualDisplayDriverState.ConfigurationConflict)]
    [InlineData(true, 0u, true, false, VirtualDisplayDriverState.InstalledReady)]
    [InlineData(true, 0u, false, false, VirtualDisplayDriverState.Unknown)]
    public void ClassifiesDriverState(bool present, uint code, bool target, bool conflict, VirtualDisplayDriverState expected)
    {
        Assert.Equal(expected, VirtualDisplayDriverService.Classify(present, code, target, conflict, [], 0, 0));
    }

    [Fact]
    public void DriverReadyAndModeAvailabilityAreSeparate()
    {
        Assert.Equal(VirtualDisplayDriverState.InstalledMissingModes,
            VirtualDisplayDriverService.Classify(true, 0, true, false, [new(1340, 800, 30)], 1340, 800));
        Assert.Equal(VirtualDisplayDriverState.InstalledReady,
            VirtualDisplayDriverService.Classify(true, 0, true, false, [new(1340, 800, 59.94)], 1340, 800));
    }

    [Fact]
    public void RecommendsNativeWhenDecoderAndSourceSupportItWithoutDuplicateSharpPreset()
    {
        var result = TabletRecommendations.Create(1340, 800, 60,
            [new(1340, 800, 60), new(1340, 800, 30)], [new(1340, 800, 60)]);
        Assert.Collection(result,
            p => Assert.Equal((TabletPreset.Balanced, 1340, 800, 60), (p.Preset, p.Width, p.Height, p.Fps)),
            p => Assert.Equal((TabletPreset.Economy, 1340, 800, 30), (p.Preset, p.Width, p.Height, p.Fps)));
    }

    [Fact]
    public void UnknownTabletGetsSeparatePresetsUsingSupportedSizeAndRatePairs()
    {
        var result = TabletRecommendations.Create(2400, 1500, 90,
            [new(2400, 1500, 30), new(1920, 1200, 60), new(1200, 750, 30), new(3840, 2160, 60)],
            [new(2400, 1500, 60)]);
        Assert.Collection(result,
            p => Assert.Equal((TabletPreset.Balanced, 1920, 60), (p.Preset, p.Width, p.Fps)),
            p => Assert.Equal((TabletPreset.Sharp, 2400, 30), (p.Preset, p.Width, p.Fps)),
            p => Assert.Equal((TabletPreset.Economy, 1200, 30), (p.Preset, p.Width, p.Fps)));
    }

    [Fact]
    public void OmitsModesWhenSourceIsTooSmallOrRefreshTooLow()
    {
        var modes = new[] { new DecoderVideoMode(1340, 800, 60) };
        Assert.Empty(TabletRecommendations.Create(1340, 800, 60, modes, [new(1024, 600, 60)]));
        Assert.Empty(TabletRecommendations.Create(1340, 800, 60, modes, [new(1340, 800, 30)]));
        Assert.Empty(TabletRecommendations.Create(1340, 800, 30, modes, [new(1340, 800, 60)]));
        Assert.Empty(TabletRecommendations.Create(1340, 800, 60, [], [new(1340, 800, 60)]));
    }
}
