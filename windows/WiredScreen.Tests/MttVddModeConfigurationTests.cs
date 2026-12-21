using System.Text;
using System.Xml.Linq;
using WiredScreen.Display.Smart;

namespace WiredScreen.Tests;

public sealed class MttVddModeConfigurationTests
{
    private const string Original = """
        <?xml version="1.0" encoding="utf-8"?>
        <vdd_settings>
          <monitors><count>1</count></monitors>
          <global><g_refresh_rate>60</g_refresh_rate><g_refresh_rate>90</g_refresh_rate></global>
          <resolutions><resolution><width>1920</width><height>1080</height><refresh_rate>30</refresh_rate></resolution></resolutions>
          <options><!-- keep --><HardwareCursor>true</HardwareCursor></options>
        </vdd_settings>
        """;

    [Fact]
    public void AppendsOnlyMissingModesAndLeavesExistingSettingsIntact()
    {
        byte[] original = Encoding.UTF8.GetBytes(Original);
        DisplayModeInfo[] requested = [new(1920, 1080, 60), new(1920, 1200, 60), new(1920, 1200, 60), new(2304, 1440, 60)];
        var plan = MttVddModeConfiguration.Append60HzModes(original, requested);
        Assert.Equal(requested.Skip(2), plan.Added);
        var before = XDocument.Parse(Original);
        using var bytes = new MemoryStream(plan.Candidate);
        var after = XDocument.Load(bytes);
        Assert.All(before.Root!.Elements().Where(e => e.Name != "resolutions"),
            node => Assert.True(XNode.DeepEquals(node, after.Root!.Element(node.Name))));
        Assert.True(XNode.DeepEquals(before.Root.Element("resolutions")!.Elements().First(),
            after.Root!.Element("resolutions")!.Elements().First()));
        var repeated = MttVddModeConfiguration.Append60HzModes(plan.Candidate, requested);
        Assert.Empty(repeated.Added);
        Assert.Same(plan.Candidate, repeated.Candidate);
    }

    [Fact]
    public void RejectsMultipleTargetsAndUnknownResolutionSchema()
    {
        foreach (string xml in new[] { Original.Replace("<count>1", "<count>2"), Original.Replace("<width>", "<unknown/><width>") })
            Assert.Throws<InvalidDataException>(() => MttVddModeConfiguration.Append60HzModes(Encoding.UTF8.GetBytes(xml), [new(1920, 1200, 60)]));
    }

    [Fact]
    public void RejectsExternalEntities()
    {
        const string xml = "<!DOCTYPE vdd_settings [<!ENTITY example SYSTEM 'file:///forbidden'>]><vdd_settings>&example;</vdd_settings>";
        Assert.Throws<System.Xml.XmlException>(() => MttVddModeConfiguration.Append60HzModes(Encoding.UTF8.GetBytes(xml), []));
    }

    [Fact]
    public async Task FailedValidationRestoresOriginalBytesAndRestartsAgain()
    {
        byte[] original = Encoding.UTF8.GetBytes(Original.Replace("\n", "\r\n"));
        byte[] candidate = MttVddModeConfiguration.Append60HzModes(original, [new(1920, 1200, 60)]).Candidate;
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, original);
            var reloads = new List<byte[]>();
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                MttVddProvisioningTransaction.RunAsync(original, candidate, () => File.ReadAllBytes(path),
                    bytes => File.WriteAllBytes(path, bytes),
                    () => { reloads.Add(File.ReadAllBytes(path)); return Task.CompletedTask; },
                    applied => applied ? Task.FromException(new InvalidDataException("Injected CCD failure")) : Task.CompletedTask));
            Assert.Contains("Đã khôi phục", failure.Message);
            Assert.Collection(reloads, bytes => Assert.Equal(candidate, bytes), bytes => Assert.Equal(original, bytes));
            Assert.Equal(original, File.ReadAllBytes(path));
        }
        finally { File.Delete(path); }
    }
}
