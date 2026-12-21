using WiredScreen.Core.Models;
using WiredScreen.Display.Smart;
using Xunit;
using System.Runtime.Versioning;

namespace WiredScreen.Tests;

[SupportedOSPlatform("windows")]
public sealed class VirtualDisplayBindingTests
{
    [Fact]
    public void ResolvesSameIdentityAfterDisplayNumberAndAdapterLuidChange()
    {
        var original = Target();
        var moved = original with { Display = original.Display with { GdiDeviceName = @"\\.\DISPLAY28", AdapterLuid = 99 } };
        Assert.Same(moved, WindowsDisplayConfigurationBackend.ResolveMttBinding(original.Identity, [moved]));
    }

    [Fact]
    public void DoesNotMatchAnotherTargetWithSameEdid()
    {
        var original = Target();
        var replacement = original with { Identity = original.Identity with { MonitorPath = "different-target" } };
        Assert.Null(WindowsDisplayConfigurationBackend.ResolveMttBinding(original.Identity, [replacement]));
        Assert.Null(WindowsDisplayConfigurationBackend.ResolveMttBinding(original.Identity, [original, original]));
    }

    [Fact]
    public void RejectsPrimaryClonedUnavailableAndChangedDriver()
    {
        var original = Target();
        Assert.Null(WindowsDisplayConfigurationBackend.ResolveMttBinding(original.Identity,
            [original with { Display = original.Display with { IsPrimary = true } }]));
        Assert.Null(WindowsDisplayConfigurationBackend.ResolveMttBinding(original.Identity, [original with { IsClone = true }]));
        Assert.Null(WindowsDisplayConfigurationBackend.ResolveMttBinding(original.Identity,
            [original with { Display = original.Display with { TargetAvailable = false } }]));
        Assert.Null(WindowsDisplayConfigurationBackend.ResolveMttBinding(original.Identity,
            [original with { Identity = original.Identity with { DriverVersion = "2.0" } }]));
    }

    [Fact]
    public void RetainsBindingToAnInactiveConnectedTargetWithoutDxgiOutput()
    {
        var original = Target();
        var inactive = original with { HasDxgiOutput = false, Display = original.Display with
        {
            GdiDeviceName = "", ConnectionState = DisplayConnectionState.InactiveConnected
        }};
        Assert.Same(inactive, WindowsDisplayConfigurationBackend.ResolveMttBinding(original.Identity, [inactive]));
    }

    private static VirtualDisplayTarget Target() =>
        new(new ManagedDisplayInfo("Virtual", @"\\.\DISPLAY8", "monitor", "instance", "adapter", 77, 0, 1,
                5, "HDMI", 24, "MTT", 7, null, 0, 1920, 1080, 1920, 0, 1920, 1080, 60,
                DisplayOrientationKind.Landscape, 100, 1, false, true, true, DisplayConnectionState.Active, false,
                [new DisplayModeInfo(1920, 1080, 60)]),
            new("monitor", "adapter", "driver-instance", "1.0", 0, 24, 7), false, true);
}
