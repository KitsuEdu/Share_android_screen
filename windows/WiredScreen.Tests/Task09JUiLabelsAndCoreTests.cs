using WiredScreen.Core.Models;
using Xunit;

namespace WiredScreen.Tests;

public sealed class Task09JUiLabelsAndCoreTests
{
    [Fact]
    public void StreamProfiles_DisplayNames_ContainNoRawEnumIdentifiers()
    {
        var profiles = new[]
        {
            StreamProfile.AutoNative,
            StreamProfile.TabS9FeRecommended,
            StreamProfile.TabA9Target
        };

        foreach (var p in profiles)
        {
            Assert.DoesNotContain("AUTO_NATIVE", p.DisplayName, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("TAB_S9_FE_RECOMMENDED", p.DisplayName, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("TAB_A9_TARGET", p.DisplayName, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Native @", p.DisplayName, StringComparison.OrdinalIgnoreCase);
        }

        // Serialized backend IDs MUST remain unchanged for compatibility.
        Assert.Equal("AUTO_NATIVE", StreamProfile.AutoNative.Id);
        Assert.Equal("TAB_S9_FE_RECOMMENDED", StreamProfile.TabS9FeRecommended.Id);
        Assert.Equal("TAB_A9_TARGET", StreamProfile.TabA9Target.Id);
    }

    [Fact]
    public void FriendlyDisplayNames_AreConciseVietnamese()
    {
        Assert.Equal("Tự động theo thiết bị", StreamProfile.AutoNative.DisplayName);
        Assert.Equal("Samsung Galaxy Tab S9 FE", StreamProfile.TabS9FeRecommended.DisplayName);
        Assert.Equal("Samsung Galaxy Tab A9", StreamProfile.TabA9Target.DisplayName);
    }
}
