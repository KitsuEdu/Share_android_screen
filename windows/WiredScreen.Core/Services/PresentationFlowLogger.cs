using System.Text;

namespace WiredScreen.Core.Services;

/// <summary>
/// Size-bounded diagnostic trace logger for end-to-end presentation startup flow.
/// Path: %LOCALAPPDATA%\WiredScreen\diagnostics\presentation-flow.log
/// Never logs raw serials, tokens, HMAC secrets, image content, or per-frame telemetry.
/// </summary>
public static class PresentationFlowLogger
{
    private const long MaxFileBytes = 512 * 1024;
    private static readonly object Gate = new();

    public static string LogFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        WiredScreen.Core.Services.AppDataPaths.DirectoryName,
        "diagnostics",
        "presentation-flow.log");

    public static void Log(
        string stage,
        long requestId = 0,
        long sessionId = 0,
        string? trigger = null,
        long elapsedMs = 0,
        int clickSequence = 0,
        string? prevState = null,
        string? newState = null,
        string? detail = null)
    {
        try
        {
            string? dir = Path.GetDirectoryName(LogFilePath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

            var sb = new StringBuilder(220);
            sb.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("] ");
            sb.Append("[TID=").Append(Environment.CurrentManagedThreadId.ToString("D2")).Append("] ");
            sb.Append('[').Append(stage).Append(']');
            if (requestId > 0) sb.Append(" Req=").Append(requestId);
            if (sessionId > 0) sb.Append(" Sess=").Append(sessionId);
            if (!string.IsNullOrWhiteSpace(trigger)) sb.Append(" Trig=").Append(trigger);
            if (clickSequence > 0) sb.Append(" Click=").Append(clickSequence);
            if (elapsedMs > 0) sb.Append(" Elapsed=").Append(elapsedMs).Append("ms");
            if (!string.IsNullOrWhiteSpace(prevState) || !string.IsNullOrWhiteSpace(newState))
                sb.Append(" State=").Append(prevState ?? "-").Append("->").Append(newState ?? "-");
            if (!string.IsNullOrWhiteSpace(detail)) sb.Append(" | ").Append(detail);
            sb.AppendLine();

            lock (Gate)
            {
                if (File.Exists(LogFilePath))
                {
                    var fi = new FileInfo(LogFilePath);
                    if (fi.Length > MaxFileBytes)
                    {
                        string bak = LogFilePath + ".bak";
                        try { File.Copy(LogFilePath, bak, overwrite: true); } catch { }
                        File.WriteAllText(LogFilePath, string.Empty);
                    }
                }
                File.AppendAllText(LogFilePath, sb.ToString());
            }
        }
        catch
        {
            // Diagnostics logging must never crash or block presentation flow.
        }
    }

    public static void LogException(string stage, Exception ex, long requestId = 0, long sessionId = 0)
    {
        string stack = (ex.StackTrace ?? string.Empty).Replace("\r", " ").Replace("\n", " <- ");
        if (stack.Length > 500) stack = stack[..500];
        Log(stage, requestId, sessionId, detail: $"Ex={ex.GetType().Name} HR=0x{ex.HResult:X8} Msg={ex.Message} Stack={stack}");
    }
}
