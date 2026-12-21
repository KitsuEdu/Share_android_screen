using System.Text;

namespace WiredScreen.Core.Services;

/// <summary>
/// Cơ chế chẩn đoán sự cố (Crash Diagnostics 16 giai đoạn) và chốt an toàn (Crash-Recovery Sentinel) cục bộ 100% offline:
/// - Ghi nhật ký giới hạn dung lượng (tối đa ~256 KB, tự xoay vòng 1 tệp <c>.bak</c>) vào <c>%LOCALAPPDATA%\WiredScreen\diagnostics\</c>.
/// - Không bao giờ ghi dữ liệu pixel, gói video, serial đầy đủ hay khóa xác thực.
/// - Quản lý cờ hiệu <c>stream-init.sentinel</c>: nếu phiên trước bị kết thúc đột ngột bởi Native Access Violation / Heap Corruption
///   ngay trong lúc khởi tạo hoặc phát các khung hình đầu tiên, lần mở ứng dụng tiếp theo sẽ phát hiện và tự động ép về cấu hình an toàn nhất.
/// </summary>
public static class CrashDiagnosticsService
{
    private const int MaxLogFileBytes = 256 * 1024;
    private static readonly object FileLock = new();

    public static string DiagnosticsDirectory { get; } = ResolveDiagnosticsDirectory();
    public static string DiagnosticLogPath { get; } = Path.Combine(DiagnosticsDirectory, "host-streaming-stages.log");
    public static string StreamInitSentinelPath { get; } = Path.Combine(DiagnosticsDirectory, "stream-init.sentinel");

    /// <summary>
    /// Feature flag nội bộ cho đường ống chia sẻ trực tiếp D3D11 GPU Zero-Readback giữa Capture, D3D11 VideoProcessor và Hardware MFT.
    /// MẶC ĐỊNH TẮT (<c>false</c> — PENDING FIX): trên AMD Radeon Graphics (<c>AMDh264Encoder</c>), việc nhiều luồng native của MFT
    /// truy cập chung <c>ID3D11Device</c>/<c>ID3D11DeviceContext</c> với luồng Capture <c>CopyResource</c> gây lỗi native
    /// <c>0xC0000005 (AccessViolationException)</c> và <c>0xC0000374 (STATUS_HEAP_CORRUPTION)</c>.
    /// Khi tắt cờ này, ứng dụng sử dụng đường ống <c>CPU Staging + Bilinear BT.709 -> Hardware H.264 Encoder</c> đã chứng minh ổn định tuyệt đối ở 60 FPS!
    /// </summary>
    public static bool EnableExperimentalGpuZeroReadback { get; set; } = false;

    public static bool WasPreviousSessionAbortedDuringStreamInit { get; private set; }
    public static string? PreviousAbortedStageSummary { get; private set; }

    private static string ResolveDiagnosticsDirectory()
    {
        string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = AppContext.BaseDirectory;
        }

        string dir = Path.Combine(baseDir, WiredScreen.Core.Services.AppDataPaths.DirectoryName, "diagnostics");
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch
        {
        }

        return dir;
    }

    public static bool CheckAndRecoverPreviousCrashSentinel()
    {
        lock (FileLock)
        {
            try
            {
                if (!File.Exists(StreamInitSentinelPath))
                {
                    return false;
                }

                string raw = File.ReadAllText(StreamInitSentinelPath, Encoding.UTF8).Trim();
                File.Delete(StreamInitSentinelPath);

                WasPreviousSessionAbortedDuringStreamInit = true;
                PreviousAbortedStageSummary = string.IsNullOrWhiteSpace(raw) ? "Unknown stage" : raw;
                EnableExperimentalGpuZeroReadback = false;

                RecordEvent("CRASH_RECOVERY", $"Phát hiện phiên trước thoát đột ngột khi đang phát hình tại giai đoạn: [{PreviousAbortedStageSummary}]. Đã tự động kích hoạt Safe Pipeline (CPU Convert + Hardware H.264).");
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public static void BeginStreamInitSentinel(string sourceKind, int width, int height, int fps)
    {
        lock (FileLock)
        {
            try
            {
                Directory.CreateDirectory(DiagnosticsDirectory);
                string content = $"Stage=01_StartStreamingRequested | Source={sourceKind} | {width}x{height}@{fps}fps | Thread={Environment.CurrentManagedThreadId}";
                File.WriteAllText(StreamInitSentinelPath, content, Encoding.UTF8);
            }
            catch
            {
            }
        }
    }

    public static void UpdateSentinelStage(int stageNumber, string stageName)
    {
        lock (FileLock)
        {
            try
            {
                if (File.Exists(StreamInitSentinelPath))
                {
                    File.WriteAllText(
                        StreamInitSentinelPath,
                        $"Stage={stageNumber:D2}_{stageName} | Thread={Environment.CurrentManagedThreadId}",
                        Encoding.UTF8);
                }
            }
            catch
            {
            }
        }
    }

    public static void ClearStreamInitSentinel(string reason)
    {
        lock (FileLock)
        {
            try
            {
                if (File.Exists(StreamInitSentinelPath))
                {
                    File.Delete(StreamInitSentinelPath);
                }
            }
            catch
            {
            }
        }

        RecordEvent("SENTINEL_CLEARED", reason);
    }

    public static void RecordStage(int stageNumber, string stageName, string detail = "", int? hresult = null)
    {
        string hrPart = hresult.HasValue ? $" | HR=0x{hresult.Value:X8}" : string.Empty;
        string detailPart = string.IsNullOrWhiteSpace(detail) ? string.Empty : $" | {detail}";
        RecordEvent($"STAGE-{stageNumber:D2}", $"{stageName}{hrPart}{detailPart}");
        if (stageNumber <= 15)
        {
            UpdateSentinelStage(stageNumber, stageName);
        }
    }

    public static void RecordException(string origin, Exception ex)
    {
        var sb = new StringBuilder(512);
        sb.Append($"Origin={origin} | Type={ex.GetType().FullName} | HR=0x{ex.HResult:X8} | Msg={ex.Message}");
        if (ex.InnerException is not null)
        {
            sb.Append($" | Inner={ex.InnerException.GetType().Name}(0x{ex.InnerException.HResult:X8}): {ex.InnerException.Message}");
        }

        if (!string.IsNullOrWhiteSpace(ex.StackTrace))
        {
            string compactStack = string.Join(" <- ",
                ex.StackTrace
                    .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .Take(6)
                    .Select(s => s.Trim()));
            sb.Append($" | Stack: {compactStack}");
        }

        RecordEvent("EXCEPTION", sb.ToString());
    }

    public static void RecordEvent(string category, string message)
    {
        string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [TID={Environment.CurrentManagedThreadId:D2}] [{category}] {message}{Environment.NewLine}";
        lock (FileLock)
        {
            try
            {
                Directory.CreateDirectory(DiagnosticsDirectory);
                if (File.Exists(DiagnosticLogPath))
                {
                    var fi = new FileInfo(DiagnosticLogPath);
                    if (fi.Length > MaxLogFileBytes)
                    {
                        string bak = DiagnosticLogPath + ".bak";
                        if (File.Exists(bak))
                        {
                            File.Delete(bak);
                        }

                        File.Move(DiagnosticLogPath, bak);
                    }
                }

                File.AppendAllText(DiagnosticLogPath, line, Encoding.UTF8);
            }
            catch
            {
            }
        }
    }
}
