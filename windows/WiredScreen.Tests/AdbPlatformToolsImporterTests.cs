using System.IO;
using System.IO.Compression;
using WiredScreen.Transport.Adb;
using Xunit;

namespace WiredScreen.Tests;

public sealed class AdbPlatformToolsImporterTests : IDisposable
{
    private readonly string _tempDir;

    public AdbPlatformToolsImporterTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "ws-adb-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task ImportFromZip_RejectsPathTraversal()
    {
        string zipPath = Path.Combine(_tempDir, "bad-traversal.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var e1 = archive.CreateEntry("platform-tools/adb.exe");
            using (var w = new StreamWriter(e1.Open())) w.Write("dummy");
            var e2 = archive.CreateEntry("platform-tools/../../evil.exe");
            using (var w = new StreamWriter(e2.Open())) w.Write("evil");
        }

        AdbImportResult result = await AdbPlatformToolsImporter.ImportFromZipAsync(zipPath, Path.Combine(_tempDir, "tools"));
        Assert.False(result.Success);
        Assert.Contains("không an toàn", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ImportFromZip_RejectsMissingRequiredDlls()
    {
        string zipPath = Path.Combine(_tempDir, "incomplete.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var e1 = archive.CreateEntry("platform-tools/adb.exe");
            using (var w = new StreamWriter(e1.Open())) w.Write("dummy");
        }

        AdbImportResult result = await AdbPlatformToolsImporter.ImportFromZipAsync(zipPath, Path.Combine(_tempDir, "tools"));
        Assert.False(result.Success);
        Assert.Contains("DLL", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ImportFromZip_RejectsEntryOutsidePlatformTools()
    {
        string zipPath = Path.Combine(_tempDir, "wrong-root.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var e1 = archive.CreateEntry("other/adb.exe");
            using (var w = new StreamWriter(e1.Open())) w.Write("dummy");
        }

        AdbImportResult result = await AdbPlatformToolsImporter.ImportFromZipAsync(zipPath, Path.Combine(_tempDir, "tools"));
        Assert.False(result.Success);
        Assert.Contains("platform-tools/", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup failure in temp dir
        }
    }
}
