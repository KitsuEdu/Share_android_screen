using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WiredScreen.Display.Smart;

/// <summary>
/// Quản lý 3 loại Snapshot màn hình (`PreSession`, `PreferredWorkspace`, `NormalWorkspace`) với:
/// - Ghi file atomic (`.tmp` -> `Move overwrite`).
/// - Mã băm SHA-256 phát hiện dữ liệu hỏng/sửa đổi.
/// - Khóa `MachineFingerprintSha256` chống dùng nhầm snapshot chéo máy.
/// - `CrashRecoveryMarker` lưu PID + StartTimeUtcTicks (không bị nhầm khi Windows tái sử dụng PID).
/// - Không bao giờ ghi đè bản backup tốt bằng snapshot lỗi.
/// </summary>
public sealed class SmartSnapshotAndRecoveryService
{
    public const string CurrentSchemaVersion = "2.0";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _directory;
    private readonly string _machineFingerprint;

    public string StorageDirectory => _directory;
    public string MachineFingerprint => _machineFingerprint;
    public string RecoveryMarkerPath => Path.Combine(_directory, "active-session.recovery-marker.json");

    public SmartSnapshotAndRecoveryService(string? storageDirectory = null, string? machineFingerprintOverride = null)
    {
        _directory = string.IsNullOrWhiteSpace(storageDirectory)
            ? (OperatingSystem.IsWindows()
                ? DisplayTopologySnapshotService.ResolveDefaultSnapshotDirectory()
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), WiredScreen.Core.Services.AppDataPaths.DirectoryName, "display-snapshots"))
            : storageDirectory;
        _machineFingerprint = string.IsNullOrWhiteSpace(machineFingerprintOverride)
            ? (OperatingSystem.IsWindows()
                ? DisplayTopologySnapshotService.ComputeLocalMachineFingerprintSha256()
                : Environment.MachineName)
            : machineFingerprintOverride;
    }

    public string GetSlotPath(DisplaySnapshotKind kind) => kind switch
    {
        DisplaySnapshotKind.PreSession => Path.Combine(_directory, "pre-session.v2.display-snapshot.json"),
        DisplaySnapshotKind.PreferredWorkspace => Path.Combine(_directory, "preferred-workspace.v2.display-snapshot.json"),
        DisplaySnapshotKind.NormalWorkspace => Path.Combine(_directory, "normal-workspace.v2.display-snapshot.json"),
        _ => Path.Combine(_directory, "pre-session.v2.display-snapshot.json")
    };

    public bool TrySaveSnapshotAtomic(SmartDisplaySnapshot snapshot, out string savedPath, out string message)
    {
        savedPath = GetSlotPath(snapshot.Kind);
        if (!ValidateSnapshot(snapshot, out string valMsg))
        {
            message = $"Từ chối ghi đè backup bằng snapshot không hợp lệ: {valMsg}";
            return false;
        }

        Directory.CreateDirectory(_directory);
        string tempPath = savedPath + ".tmp";
        string json = JsonSerializer.Serialize(snapshot, JsonOptions);
        File.WriteAllText(tempPath, json, Encoding.UTF8);
        File.Move(tempPath, savedPath, overwrite: true);
        message = $"Đã lưu atomic snapshot [{snapshot.Kind}] tại '{Path.GetFileName(savedPath)}'.";
        return true;
    }

    public SmartDisplaySnapshot? LoadSnapshot(DisplaySnapshotKind kind) => LoadSnapshotFromPath(GetSlotPath(kind));

    public SmartDisplaySnapshot? LoadSnapshotFromPath(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<SmartDisplaySnapshot>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public bool ValidateSnapshot(SmartDisplaySnapshot? snapshot, out string message)
    {
        if (snapshot is null)
        {
            message = "Snapshot rỗng hoặc tệp JSON bị hỏng.";
            return false;
        }

        if (!string.Equals(snapshot.SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal))
        {
            message = $"Schema version '{snapshot.SchemaVersion}' không khớp '{CurrentSchemaVersion}'.";
            return false;
        }

        if (!string.Equals(snapshot.MachineFingerprintSha256, _machineFingerprint, StringComparison.OrdinalIgnoreCase))
        {
            message = "Snapshot thuộc về một máy tính khác (MachineFingerprint không khớp).";
            return false;
        }

        if (snapshot.Displays.Count == 0 || !snapshot.Displays.Any(d => d.IsActive && d.IsPrimary))
        {
            message = "Snapshot không có màn hình chính (Primary Monitor) hợp lệ.";
            return false;
        }

        string expectedChecksum = SmartDisplaySnapshot.ComputePayloadSha256(
            snapshot.SchemaVersion,
            snapshot.Kind,
            snapshot.MachineFingerprintSha256,
            snapshot.TopologyKind,
            snapshot.PrimaryMonitorPath,
            snapshot.PrimaryGdiDeviceName,
            snapshot.Displays);

        if (!string.Equals(snapshot.PayloadSha256, expectedChecksum, StringComparison.OrdinalIgnoreCase))
        {
            message = "Checksum SHA-256 của snapshot không khớp — tệp có thể đã bị hỏng hoặc chỉnh sửa.";
            return false;
        }

        message = $"Snapshot [{snapshot.Kind}] hợp lệ ({snapshot.Displays.Count(d => d.IsActive)} active, Primary={snapshot.PrimaryGdiDeviceName}).";
        return true;
    }

    public CrashRecoveryMarker WriteCrashRecoveryMarker(string snapshotPath, string boundDisplayFingerprint, string reason)
    {
        Directory.CreateDirectory(_directory);
        long startTicks = 0;
        string procName = "WiredScreen.App";
        using (var self = Process.GetCurrentProcess())
        {
            try { startTicks = self.StartTime.ToUniversalTime().Ticks; } catch { }
            procName = self.ProcessName;
        }

        var marker = new CrashRecoveryMarker(
            SchemaVersion: CurrentSchemaVersion,
            HostProcessId: Environment.ProcessId,
            HostProcessStartTimeUtcTicks: startTicks,
            HostProcessName: procName,
            SnapshotPath: snapshotPath,
            BoundDisplayFingerprint: boundDisplayFingerprint,
            CreatedAtUtc: DateTimeOffset.UtcNow,
            Reason: reason);

        string tempPath = RecoveryMarkerPath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(marker, JsonOptions), Encoding.UTF8);
        File.Move(tempPath, RecoveryMarkerPath, overwrite: true);
        return marker;
    }

    public CrashRecoveryMarker? LoadPendingCrashRecoveryMarker()
    {
        if (!File.Exists(RecoveryMarkerPath))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(RecoveryMarkerPath, Encoding.UTF8);
            return JsonSerializer.Deserialize<CrashRecoveryMarker>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public void ClearCrashRecoveryMarker()
    {
        if (File.Exists(RecoveryMarkerPath))
        {
            File.Delete(RecoveryMarkerPath);
        }
    }

    public static bool IsMarkerProcessStillAlive(CrashRecoveryMarker marker)
    {
        try
        {
            using var proc = Process.GetProcessById(marker.HostProcessId);
            if (proc.HasExited) return false;
            if (!string.Equals(proc.ProcessName, marker.HostProcessName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (marker.HostProcessStartTimeUtcTicks > 0)
            {
                long actualStart = proc.StartTime.ToUniversalTime().Ticks;
                if (Math.Abs(actualStart - marker.HostProcessStartTimeUtcTicks) > TimeSpan.FromSeconds(2).Ticks)
                {
                    return false; // PID đã được Windows tái sử dụng cho tiến trình khác
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Kiểm tra an toàn xem có màn hình vật lý (không thuộc phạm vi quản lý) bị thay đổi từ bên ngoài sau khi chụp snapshot hay không.
    /// </summary>
    public static IReadOnlyList<string> DetectExternalPhysicalChanges(
        SmartDisplaySnapshot snapshot,
        IReadOnlyList<ManagedDisplayInfo> currentDisplays,
        string? managedTargetFingerprint)
    {
        var changes = new List<string>();
        var currentActive = currentDisplays.Where(d => d.ConnectionState == DisplayConnectionState.Active).ToList();

        string? currPrimaryPath = currentActive.FirstOrDefault(d => d.IsPrimary)?.MonitorDevicePath;
        if (!string.IsNullOrWhiteSpace(snapshot.PrimaryMonitorPath) &&
            !string.Equals(currPrimaryPath, snapshot.PrimaryMonitorPath, StringComparison.OrdinalIgnoreCase))
        {
            changes.Add("Màn hình chính (Primary Monitor) đã thay đổi từ bên ngoài.");
        }

        foreach (var snapDisp in snapshot.Displays.Where(d => d.IsActive && !d.IsVirtualDisplay))
        {
            string snapFp = BuildSnapshotDisplayFingerprint(snapDisp);
            if (!string.IsNullOrWhiteSpace(managedTargetFingerprint) &&
                string.Equals(snapFp, managedTargetFingerprint, StringComparison.OrdinalIgnoreCase))
            {
                continue; // Bỏ qua chính Dummy Plug đang do WiredScreen quản lý
            }

            var match = currentActive.FirstOrDefault(c =>
                !string.IsNullOrWhiteSpace(snapDisp.MonitorDevicePath) &&
                string.Equals(c.MonitorDevicePath, snapDisp.MonitorDevicePath, StringComparison.OrdinalIgnoreCase));

            if (match is null)
            {
                changes.Add($"Màn hình vật lý '{snapDisp.FriendlyName}' không còn active hoặc đã thay đổi.");
                continue;
            }

            if (match.Width != snapDisp.Width || match.Height != snapDisp.Height)
            {
                changes.Add($"Độ phân giải '{snapDisp.FriendlyName}' đã đổi từ bên ngoài: {snapDisp.Width}x{snapDisp.Height} -> {match.Width}x{match.Height}.");
            }

            if (match.PositionX != snapDisp.PositionX || match.PositionY != snapDisp.PositionY)
            {
                changes.Add($"Vị trí '{snapDisp.FriendlyName}' đã đổi từ bên ngoài: ({snapDisp.PositionX},{snapDisp.PositionY}) -> ({match.PositionX},{match.PositionY}).");
            }
        }

        return changes;
    }

    private static string BuildSnapshotDisplayFingerprint(SmartSnapshotDisplayEntry e)
    {
        string raw = string.Join('|',
            "WiredScreen.DisplayId.v2",
            e.EdidManufacturerCode.ToUpperInvariant(),
            e.EdidProductCodeId.ToString("X4"),
            (e.EdidSerial ?? string.Empty).Trim().ToUpperInvariant(),
            e.ConnectorTypeName.ToUpperInvariant(),
            e.ConnectorInstance.ToString(),
            e.MonitorDevicePath.Trim().ToUpperInvariant());
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
    }
}
