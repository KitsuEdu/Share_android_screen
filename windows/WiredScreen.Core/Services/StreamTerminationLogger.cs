using System.Text;

namespace WiredScreen.Core.Services;

/// <summary>
/// Records the first root cause of every streaming session termination into
/// %LOCALAPPDATA%\WiredScreen\diagnostics\stream-termination.log (capped at 512 KB).
/// Preserves the first failure before cleanup so cleanup reasons never overwrite root cause.
/// Contains zero personal data, serials, tokens, or screenshots.
/// </summary>
public static class StreamTerminationLogger
{
    private const long MaxLogBytes = 512 * 1024;
    private static readonly object FileLock = new();
    private static readonly object StateLock = new();

    private static string? _firstFailureReason;
    private static string? _firstFailureSource;
    private static string? _firstExceptionType;
    private static int? _firstHResult;

    public static string LogFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        WiredScreen.Core.Services.AppDataPaths.DirectoryName,
        "diagnostics",
        "stream-termination.log");

    public static void ResetForNewSession()
    {
        lock (StateLock)
        {
            _firstFailureReason = null;
            _firstFailureSource = null;
            _firstExceptionType = null;
            _firstHResult = null;
        }
    }

    public static void RecordFirstFailure(string source, string reason, Exception? exception = null, int? hresult = null)
    {
        lock (StateLock)
        {
            if (_firstFailureReason is not null)
            {
                return;
            }

            _firstFailureSource = source;
            _firstFailureReason = reason;
            _firstExceptionType = exception?.GetType().FullName;
            _firstHResult = hresult ?? exception?.HResult;
        }
    }

    public static void LogTermination(
        string sessionId,
        TimeSpan streamDuration,
        string stopReason,
        string triggerSource,
        string caller,
        bool wasUserInitiated,
        bool usbAuthenticated,
        string? displayId = null,
        ulong lastSentFrame = 0,
        string? overrideLogPath = null)
    {
        string? firstReason;
        string? firstSource;
        string? firstExType;
        int? firstHr;
        lock (StateLock)
        {
            firstReason = _firstFailureReason ?? stopReason;
            firstSource = _firstFailureSource ?? triggerSource;
            firstExType = _firstExceptionType ?? "-";
            firstHr = _firstHResult;
            _firstFailureReason = null;
            _firstFailureSource = null;
            _firstExceptionType = null;
            _firstHResult = null;
        }

        string hrText = firstHr.HasValue ? $"0x{firstHr.Value:X8}" : "-";
        string line =
            $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] " +
            $"Session={sessionId} | Duration={streamDuration.TotalSeconds:0.0}s | " +
            $"UserInitiated={wasUserInitiated} | StopReason='{stopReason}' | Trigger={triggerSource} | Caller={caller} | " +
            $"FirstFailure='{firstReason}' (Source={firstSource}, Exception={firstExType}, HR={hrText}) | " +
            $"UsbAuth={usbAuthenticated} | Display={displayId ?? "-"} | LastSentFrame={lastSentFrame}{Environment.NewLine}";

        string path = string.IsNullOrWhiteSpace(overrideLogPath) ? LogFilePath : overrideLogPath;
        try
        {
            lock (FileLock)
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                if (File.Exists(path) && new FileInfo(path).Length > MaxLogBytes)
                {
                    string bak = path + ".bak";
                    if (File.Exists(bak))
                    {
                        File.Delete(bak);
                    }
                    File.Move(path, bak);
                }

                File.AppendAllText(path, line, Encoding.UTF8);
            }
        }
        catch
        {
            // Never crash streaming teardown due to diagnostics logging
        }
    }
}
