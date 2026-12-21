using System.IO;
using System.Text.Json;
using WiredScreen.Core.Models;

namespace WiredScreen.App;

/// <summary>
/// Caches HardwareDiagnosticsReport locally so startup doesn't re-instantiate and
/// benchmark H.264 encoders on every launch. Real streaming always verifies the actual
/// encoder when starting a session.
/// </summary>
public static class EncoderProbeCache
{
    private static readonly TimeSpan MaxCacheAge = TimeSpan.FromHours(24);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private sealed record CacheEnvelope(
        DateTimeOffset CachedAtUtc,
        HardwareDiagnosticsReport Report);

    public static string CacheFilePath { get; } = Path.Combine(
        WiredScreen.Core.Services.AppDataPaths.Root, "encoder-probe-cache.json");

    public static HardwareDiagnosticsReport? TryLoadFresh()
    {
        try
        {
            if (!File.Exists(CacheFilePath)) return null;
            string json = File.ReadAllText(CacheFilePath);
            var env = JsonSerializer.Deserialize<CacheEnvelope>(json, JsonOptions);
            if (env?.Report is null) return null;
            if (DateTimeOffset.UtcNow - env.CachedAtUtc > MaxCacheAge) return null;
            if (env.Report.Gpus.Count == 0 || env.Report.Encoders.Count == 0) return null;
            return env.Report;
        }
        catch
        {
            return null;
        }
    }

    public static void Save(HardwareDiagnosticsReport report)
    {
        try
        {
            string? dir = Path.GetDirectoryName(CacheFilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var env = new CacheEnvelope(DateTimeOffset.UtcNow, report);
            File.WriteAllText(CacheFilePath, JsonSerializer.Serialize(env, JsonOptions));
        }
        catch
        {
        }
    }
}
