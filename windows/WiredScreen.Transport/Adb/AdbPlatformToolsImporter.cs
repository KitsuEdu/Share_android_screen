using System.Diagnostics;
using System.IO.Compression;

namespace WiredScreen.Transport.Adb;

public sealed record AdbImportResult(bool Success, string Message, string? AdbPath = null, string? Version = null);

/// <summary>
/// Safely validates and extracts an official Google Android SDK Platform Tools ZIP
/// into WiredScreen's private LocalAppData directory (%LOCALAPPDATA%\WiredScreen\tools\platform-tools).
/// Never modifies system PATH, never overwrites shared ADB installations, and never downloads automatically.
/// </summary>
public static class AdbPlatformToolsImporter
{
    public const string OfficialDownloadUrl = "https://developer.android.com/tools/releases/platform-tools";
    private const long MaxArchiveBytes = 100L * 1024 * 1024;
    private const long MaxExtractedBytes = 250L * 1024 * 1024;
    private const int MaxEntryCount = 200;

    public static string PrivateToolsRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), WiredScreen.Core.Services.AppDataPaths.DirectoryName, "tools");

    public static string PrivatePlatformToolsDir => Path.Combine(PrivateToolsRoot, "platform-tools");

    public static async Task<AdbImportResult> ImportFromZipAsync(
        string zipPath,
        string? overrideToolsRoot = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
        {
            return new AdbImportResult(false, "Không tìm thấy tệp ZIP đã chọn.");
        }

        var fileInfo = new FileInfo(zipPath);
        if (fileInfo.Length <= 0 || fileInfo.Length > MaxArchiveBytes)
        {
            return new AdbImportResult(false, "Kích thước tệp ZIP không hợp lệ (giới hạn tối đa 100 MB).");
        }

        string toolsRoot = string.IsNullOrWhiteSpace(overrideToolsRoot) ? PrivateToolsRoot : overrideToolsRoot;
        string stagingDir = Path.Combine(toolsRoot, "platform-tools.staging");
        string finalDir = Path.Combine(toolsRoot, "platform-tools");

        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            if (archive.Entries.Count == 0 || archive.Entries.Count > MaxEntryCount)
            {
                return new AdbImportResult(false, "Cấu trúc tệp ZIP không khớp gói Android SDK Platform Tools.");
            }

            long totalUncompressed = 0;
            bool hasAdbExe = false;
            bool hasAdbWinApi = false;
            bool hasAdbWinUsbApi = false;

            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string normalized = entry.FullName.Replace('\\', '/');
                if (normalized.Contains("..", StringComparison.Ordinal) ||
                    Path.IsPathRooted(normalized) ||
                    !normalized.StartsWith("platform-tools/", StringComparison.OrdinalIgnoreCase))
                {
                    return new AdbImportResult(false, "Từ chối tệp ZIP vì chứa đường dẫn ngoài thư mục platform-tools/ hoặc không an toàn.");
                }

                totalUncompressed += entry.Length;
                if (totalUncompressed > MaxExtractedBytes)
                {
                    return new AdbImportResult(false, "Dung lượng giải nén vượt quá giới hạn an toàn (250 MB).");
                }

                if (normalized.Equals("platform-tools/adb.exe", StringComparison.OrdinalIgnoreCase))
                {
                    hasAdbExe = true;
                }
                else if (normalized.Equals("platform-tools/AdbWinApi.dll", StringComparison.OrdinalIgnoreCase))
                {
                    hasAdbWinApi = true;
                }
                else if (normalized.Equals("platform-tools/AdbWinUsbApi.dll", StringComparison.OrdinalIgnoreCase))
                {
                    hasAdbWinUsbApi = true;
                }
            }

            if (!hasAdbExe || !hasAdbWinApi || !hasAdbWinUsbApi)
            {
                return new AdbImportResult(false,
                    "Tệp ZIP không phải gói Android SDK Platform Tools chính thức cho Windows (thiếu adb.exe hoặc DLL bắt buộc).");
            }

            Directory.CreateDirectory(toolsRoot);
            if (Directory.Exists(stagingDir))
            {
                Directory.Delete(stagingDir, recursive: true);
            }

            Directory.CreateDirectory(stagingDir);
            string stagingFull = Path.GetFullPath(stagingDir);
            if (!stagingFull.EndsWith(Path.DirectorySeparatorChar))
            {
                stagingFull += Path.DirectorySeparatorChar;
            }

            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string relative = entry.FullName.Replace('\\', '/').Substring("platform-tools/".Length);
                if (string.IsNullOrEmpty(relative))
                {
                    continue;
                }

                string destinationPath = Path.GetFullPath(Path.Combine(stagingDir, relative));
                if (!destinationPath.StartsWith(stagingFull, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("Phát hiện đường dẫn giải nén không an toàn.");
                }

                if (relative.EndsWith('/'))
                {
                    Directory.CreateDirectory(destinationPath);
                    continue;
                }

                string? parent = Path.GetDirectoryName(destinationPath);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                entry.ExtractToFile(destinationPath, overwrite: true);
            }

            string stagedAdb = Path.Combine(stagingDir, "adb.exe");
            string? version = await ProbeAdbVersionAsync(stagedAdb, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(version))
            {
                TryDeleteDirectory(stagingDir);
                return new AdbImportResult(false, "Đã giải nén nhưng không thể chạy kiểm tra phiên bản adb.exe.");
            }

            string backupDir = Path.Combine(toolsRoot, "platform-tools.old");
            TryDeleteDirectory(backupDir);
            if (Directory.Exists(finalDir))
            {
                Directory.Move(finalDir, backupDir);
            }

            Directory.Move(stagingDir, finalDir);
            TryDeleteDirectory(backupDir);

            string finalAdb = Path.Combine(finalDir, "adb.exe");
            return new AdbImportResult(true, $"Đã thiết lập ADB thành công: {version}", finalAdb, version);
        }
        catch (InvalidDataException)
        {
            TryDeleteDirectory(stagingDir);
            return new AdbImportResult(false, "Tệp ZIP bị hỏng hoặc không đúng định dạng nén.");
        }
        catch (Exception ex)
        {
            TryDeleteDirectory(stagingDir);
            return new AdbImportResult(false, $"Không thể thiết lập ADB: {ex.Message}");
        }
    }

    public static async Task<string?> ProbeAdbVersionAsync(string adbPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(adbPath) || !File.Exists(adbPath))
        {
            return null;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = adbPath,
                Arguments = "version",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var process = Process.Start(psi);
            if (process is null)
            {
                return null;
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            string stdout = await process.StandardOutput.ReadToEndAsync(cts.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                return null;
            }

            return stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        }
        catch
        {
            return null;
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }
}
