using System.Text;

namespace WiredScreen.Display.Smart;

/// <summary>
/// Nhật ký chẩn đoán vòng đời màn hình &amp; shutdown cục bộ có giới hạn dung lượng (tối đa 256 KB),
/// dùng để theo dõi chính xác quá trình tắt màn hình khi đóng ứng dụng (khi log UI đã biến mất).
/// Tuyệt đối không ghi pixel desktop, token hay dữ liệu nhạy cảm.
/// </summary>
public static class DisplayLifecycleFileLogger
{
    private const long MaxLogBytes = 256 * 1024;
    private static readonly object SyncLock = new();

    public static string LogFilePath => ResolveLogPath();

    private static string ResolveLogPath()
    {
        string? repoRoot = OperatingSystem.IsWindows() ? DisplayTopologySnapshotService.TryFindRepoRoot() : null;
        string dir = !string.IsNullOrWhiteSpace(repoRoot)
            ? Path.Combine(repoRoot, ".local", "logs")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WiredScreen", "logs");
        return Path.Combine(dir, "display-lifecycle.log");
    }

    public static void Write(string category, string message)
    {
        try
        {
            string path = LogFilePath;
            string line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}] [{category}] {message}{Environment.NewLine}";
            lock (SyncLock)
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                if (File.Exists(path))
                {
                    var fi = new FileInfo(path);
                    if (fi.Length >= MaxLogBytes)
                    {
                        string backup = path + ".1";
                        File.Move(path, backup, overwrite: true);
                    }
                }

                File.AppendAllText(path, line, Encoding.UTF8);
            }
        }
        catch
        {
            // Không bao giờ làm crash app do lỗi ghi log chẩn đoán
        }
    }
}
