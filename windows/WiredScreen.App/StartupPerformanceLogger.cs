using System.Diagnostics;
using System.IO;
using System.Text;

namespace WiredScreen.App;

/// <summary>
/// Bounded monotonic startup timeline logger (zero PII).
/// Records each phase elapsed ms since process launch to:
/// %LOCALAPPDATA%\WiredScreen\diagnostics\startup-performance.log
/// </summary>
public static class StartupPerformanceLogger
{
    private const long MaxLogBytes = 256 * 1024;
    private static readonly object Gate = new();
    private static readonly Stopwatch Sw = Stopwatch.StartNew();
    private static readonly StringBuilder SessionBuffer = new();
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        WiredScreen.Core.Services.AppDataPaths.DirectoryName, "diagnostics", "startup-performance.log");

    private static string? _lastSummary;

    public static string LogFilePath => LogPath;
    public static double ElapsedMs => Sw.Elapsed.TotalMilliseconds;
    public static string LastSummary
    {
        get { lock (Gate) return _lastSummary ?? "Chưa hoàn tất đo khởi động."; }
    }

    public static void Mark(string stage, string? detail = null)
    {
        double ms = Sw.Elapsed.TotalMilliseconds;
        string line = string.IsNullOrWhiteSpace(detail)
            ? $"[{ms,7:0.0} ms] {stage}"
            : $"[{ms,7:0.0} ms] {stage} | {detail}";
        lock (Gate)
        {
            SessionBuffer.AppendLine(line);
        }
    }

    public static void FlushSession(string outcome = "OK")
    {
        string payload;
        double totalMs = Sw.Elapsed.TotalMilliseconds;
        lock (Gate)
        {
            if (SessionBuffer.Length == 0) return;
            _lastSummary = $"Startup={totalMs:0.0} ms ({outcome})";
            var header = $"=== Startup {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} | PID={Environment.ProcessId} | Total={totalMs:0.0} ms | Outcome={outcome} ===";
            payload = header + Environment.NewLine + SessionBuffer + Environment.NewLine;
            SessionBuffer.Clear();
        }

        try
        {
            lock (Gate)
            {
                string? dir = Path.GetDirectoryName(LogPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length >= MaxLogBytes)
                {
                    File.Move(LogPath, LogPath + ".bak", overwrite: true);
                }
                File.AppendAllText(LogPath, payload);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
