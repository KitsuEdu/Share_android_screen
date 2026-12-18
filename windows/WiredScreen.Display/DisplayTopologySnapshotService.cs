using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using WiredScreen.Core.Models;

namespace WiredScreen.Display;

/// <summary>
/// Quản lý sao lưu (Snapshot), xác thực, so sánh cấu trúc hiển thị (Topology) và khôi phục an toàn (Dry Run mặc định)
/// dựa trên Windows Connecting and Configuring Displays (CCD) API (<c>QueryDisplayConfig</c> / <c>SetDisplayConfig</c>).
/// - Gắn chặt MachineFingerprintSha256 để ngăn tuyệt đối việc lấy snapshot máy công ty áp dụng lên máy ở nhà.
/// - Chỉ lưu snapshot cục bộ ngoài Git (<c>.local/display-snapshots/</c> hoặc đường dẫn cục bộ chỉ định).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DisplayTopologySnapshotService
{
    public const string CurrentSchemaVersion = "1.0";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _snapshotDirectory;
    private readonly string _currentMachineFingerprint;

    public string SnapshotDirectory => _snapshotDirectory;
    public string CurrentMachineFingerprint => _currentMachineFingerprint;

    public DisplayTopologySnapshotService(string? snapshotDirectory = null, string? machineFingerprintOverride = null)
    {
        _snapshotDirectory = string.IsNullOrWhiteSpace(snapshotDirectory)
            ? ResolveDefaultSnapshotDirectory()
            : snapshotDirectory;
        _currentMachineFingerprint = string.IsNullOrWhiteSpace(machineFingerprintOverride)
            ? ComputeLocalMachineFingerprintSha256()
            : machineFingerprintOverride;
    }

    public static string ResolveDefaultSnapshotDirectory()
    {
        string? repoRoot = TryFindRepoRoot();
        if (!string.IsNullOrWhiteSpace(repoRoot))
        {
            return Path.Combine(repoRoot, ".local", "display-snapshots");
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "WiredScreen", "display-snapshots");
    }

    public static string? TryFindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        for (int depth = 0; depth < 8 && !string.IsNullOrWhiteSpace(dir); depth++)
        {
            if (File.Exists(Path.Combine(dir, "AGENTS.md")) &&
                Directory.Exists(Path.Combine(dir, "windows")))
            {
                return dir;
            }

            dir = Directory.GetParent(dir)?.FullName;
        }

        string cwd = Directory.GetCurrentDirectory();
        if (File.Exists(Path.Combine(cwd, "AGENTS.md")) &&
            Directory.Exists(Path.Combine(cwd, "windows")))
        {
            return cwd;
        }

        return null;
    }

    public static string ComputeLocalMachineFingerprintSha256()
    {
        string machineGuid = string.Empty;
        try
        {
            using RegistryKey? baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? cryptoKey = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            machineGuid = cryptoKey?.GetValue("MachineGuid")?.ToString() ?? string.Empty;
        }
        catch
        {
            // Fallback an toàn nếu môi trường hạn chế đọc HKLM
        }

        string raw = $"WiredScreen.MachineBind.v1|{machineGuid}|{Environment.MachineName}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>
    /// Đọc trạng thái topology màn hình hiện tại trực tiếp từ Windows CCD (<c>QueryDisplayConfig</c>) + GDI + DPI.
    /// Không thay đổi bất kỳ cấu hình nào của hệ thống.
    /// </summary>
    public DisplayTopologySnapshot CaptureCurrentTopology()
    {
        var displays = new List<DisplayTopologyPathSnapshot>();
        string topologyKind = "EXTEND";

        const uint QDC_ONLY_ACTIVE_PATHS = 0x00000002;
        if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount) == 0 && pathCount > 0)
        {
            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];

            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) == 0)
            {
                var dpiMap = QueryMonitorDpiByGdiName();

                for (int i = 0; i < pathCount; i++)
                {
                    DISPLAYCONFIG_PATH_INFO p = paths[i];
                    long luid = ((long)p.sourceInfo.adapterId.HighPart << 32) | p.sourceInfo.adapterId.LowPart;

                    string gdiName = QuerySourceGdiDeviceName(p.sourceInfo.adapterId, p.sourceInfo.id);
                    (string monitorDevicePath, string friendlyName) = QueryTargetMonitorInfo(p.targetInfo.adapterId, p.targetInfo.id);
                    string adapterDevicePath = QueryAdapterDevicePath(p.targetInfo.adapterId);

                    int posX = 0;
                    int posY = 0;
                    int width = 0;
                    int height = 0;

                    var devMode = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
                    bool hasDevMode = !string.IsNullOrWhiteSpace(gdiName) && EnumDisplaySettings(gdiName, -1, ref devMode);
                    if (hasDevMode)
                    {
                        posX = devMode.dmPositionX;
                        posY = devMode.dmPositionY;
                        width = devMode.dmPelsWidth;
                        height = devMode.dmPelsHeight;
                    }
                    else if (p.sourceInfo.modeInfoIdx < modeCount && modes[p.sourceInfo.modeInfoIdx].infoType == 1)
                    {
                        DISPLAYCONFIG_SOURCE_MODE sm = modes[p.sourceInfo.modeInfoIdx].modeInfo.sourceMode;
                        posX = sm.position.x;
                        posY = sm.position.y;
                        width = (int)sm.width;
                        height = (int)sm.height;
                    }

                    double refreshHz = 60.0;
                    if (p.targetInfo.refreshRate.Denominator > 0 && p.targetInfo.refreshRate.Numerator > 0)
                    {
                        refreshHz = Math.Round((double)p.targetInfo.refreshRate.Numerator / p.targetInfo.refreshRate.Denominator, 2);
                    }
                    else if (hasDevMode && devMode.dmDisplayFrequency > 1)
                    {
                        refreshHz = devMode.dmDisplayFrequency;
                    }

                    DisplayOrientationKind orientation = p.targetInfo.rotation switch
                    {
                        2 => DisplayOrientationKind.Portrait,
                        3 => DisplayOrientationKind.LandscapeFlipped,
                        4 => DisplayOrientationKind.PortraitFlipped,
                        _ => width >= height ? DisplayOrientationKind.Landscape : DisplayOrientationKind.Portrait
                    };

                    bool isPrimary = QueryIsPrimaryGdiDevice(gdiName, posX, posY);
                    bool isMttVdd = IsMttVddMonitorOrAdapter(monitorDevicePath, adapterDevicePath, friendlyName);
                    bool isVirtual = isMttVdd || IsGenericVirtualDisplay(monitorDevicePath, adapterDevicePath, friendlyName, p.targetInfo.outputTechnology);

                    int dpiPercent = dpiMap.TryGetValue(gdiName, out int foundDpi) ? foundDpi : 100;

                    displays.Add(new DisplayTopologyPathSnapshot(
                        GdiDeviceName: gdiName,
                        MonitorDevicePath: SanitizeDevicePathForLocalSnapshot(monitorDevicePath),
                        AdapterDevicePath: SanitizeDevicePathForLocalSnapshot(adapterDevicePath),
                        MonitorFriendlyName: string.IsNullOrWhiteSpace(friendlyName) ? gdiName : friendlyName,
                        AdapterLuid: luid,
                        SourceId: p.sourceInfo.id,
                        TargetId: p.targetInfo.id,
                        IsPrimary: isPrimary,
                        IsVirtualDisplay: isVirtual,
                        IsManagedByWiredScreen: isMttVdd,
                        PositionX: posX,
                        PositionY: posY,
                        Width: width,
                        Height: height,
                        RefreshRateHz: refreshHz,
                        Orientation: orientation,
                        DpiScalePercent: dpiPercent));
                }
            }
        }

        var ordered = displays
            .OrderBy(d => d.IsPrimary ? 0 : 1)
            .ThenBy(d => d.IsVirtualDisplay ? 1 : 0)
            .ThenBy(d => d.GdiDeviceName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        int physicalCount = ordered.Count(d => !d.IsVirtualDisplay);
        int virtualCount = ordered.Count(d => d.IsVirtualDisplay);
        if (ordered.Count <= 1)
        {
            topologyKind = "SINGLE";
        }
        else if (ordered.Select(d => (d.PositionX, d.PositionY)).Distinct().Count() == 1)
        {
            topologyKind = "CLONE";
        }

        string primaryGdi = ordered.FirstOrDefault(d => d.IsPrimary)?.GdiDeviceName
            ?? ordered.FirstOrDefault()?.GdiDeviceName
            ?? string.Empty;

        return new DisplayTopologySnapshot(
            SchemaVersion: CurrentSchemaVersion,
            MachineFingerprintSha256: _currentMachineFingerprint,
            CapturedAtUtc: DateTimeOffset.UtcNow,
            TopologyKind: topologyKind,
            TotalActiveDisplayCount: ordered.Count,
            PhysicalDisplayCount: physicalCount,
            VirtualDisplayCount: virtualCount,
            PrimaryGdiDeviceName: primaryGdi,
            Displays: ordered);
    }

    public string SaveDisplaySnapshot(string? customFilePath = null, DisplayTopologySnapshot? snapshotOverride = null)
    {
        DisplayTopologySnapshot snapshot = snapshotOverride ?? CaptureCurrentTopology();
        Directory.CreateDirectory(_snapshotDirectory);

        string targetPath = string.IsNullOrWhiteSpace(customFilePath)
            ? Path.Combine(_snapshotDirectory, $"baseline-{snapshot.CapturedAtUtc:yyyyMMdd-HHmmss}.display-snapshot.json")
            : customFilePath;

        string? parent = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        string json = JsonSerializer.Serialize(snapshot, JsonOptions);
        File.WriteAllText(targetPath, json, Encoding.UTF8);

        // Ghi đè thêm bản latest.display-snapshot.json của máy hiện tại nếu chưa chứa màn hình ảo mồ côi
        if (string.IsNullOrWhiteSpace(customFilePath) && snapshot.VirtualDisplayCount == 0 && snapshot.PhysicalDisplayCount > 0)
        {
            string latestCleanPath = Path.Combine(_snapshotDirectory, "latest-clean-physical.display-snapshot.json");
            File.WriteAllText(latestCleanPath, json, Encoding.UTF8);
        }

        return targetPath;
    }

    public DisplayTopologySnapshot? LoadSnapshot(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(filePath, Encoding.UTF8);
            return JsonSerializer.Deserialize<DisplayTopologySnapshot>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public DisplayTopologySnapshot? TryLoadLatestCleanSnapshot()
    {
        string cleanPath = Path.Combine(_snapshotDirectory, "latest-clean-physical.display-snapshot.json");
        if (File.Exists(cleanPath))
        {
            return LoadSnapshot(cleanPath);
        }

        if (!Directory.Exists(_snapshotDirectory))
        {
            return null;
        }

        string? newest = Directory.GetFiles(_snapshotDirectory, "*.display-snapshot.json")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();

        return newest is null ? null : LoadSnapshot(newest);
    }

    public bool ValidateDisplaySnapshot(DisplayTopologySnapshot? snapshot, out string validationMessage)
    {
        if (snapshot is null)
        {
            validationMessage = "Snapshot rỗng hoặc không đọc được JSON.";
            return false;
        }

        if (!string.Equals(snapshot.SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal))
        {
            validationMessage = $"Phiên bản schema snapshot '{snapshot.SchemaVersion}' không tương thích với '{CurrentSchemaVersion}'.";
            return false;
        }

        if (!string.Equals(snapshot.MachineFingerprintSha256, _currentMachineFingerprint, StringComparison.OrdinalIgnoreCase))
        {
            validationMessage = "TỪ CHỐI AN TOÀN: Snapshot này được chụp từ một máy tính khác (ví dụ máy công ty). Không được phép áp dụng lên máy hiện tại.";
            return false;
        }

        if (snapshot.PhysicalDisplayCount <= 0 || snapshot.Displays.Count == 0)
        {
            validationMessage = "Snapshot không chứa màn hình vật lý hợp lệ nào.";
            return false;
        }

        if (!snapshot.Displays.Any(d => d.IsPrimary && !d.IsVirtualDisplay))
        {
            validationMessage = "Snapshot không có màn hình chính vật lý hợp lệ.";
            return false;
        }

        if (snapshot.Displays.Any(d => d.Width <= 0 || d.Height <= 0))
        {
            validationMessage = "Snapshot chứa thông số độ phân giải không hợp lệ (<= 0).";
            return false;
        }

        validationMessage = $"Snapshot hợp lệ ({snapshot.PhysicalDisplayCount} màn hình vật lý, Primary={snapshot.PrimaryGdiDeviceName}).";
        return true;
    }

    public IReadOnlyList<DisplayTopologyPathSnapshot> DetectOrphanVirtualDisplay(
        DisplayTopologySnapshot? currentTopology = null,
        bool isWiredScreenActivelyStreamingVirtual = false)
    {
        if (isWiredScreenActivelyStreamingVirtual)
        {
            return Array.Empty<DisplayTopologyPathSnapshot>();
        }

        DisplayTopologySnapshot current = currentTopology ?? CaptureCurrentTopology();
        return current.Displays
            .Where(d => d.IsVirtualDisplay && d.IsManagedByWiredScreen)
            .ToList();
    }

    public DisplayTopologyComparisonResult CompareDisplayTopology(
        DisplayTopologySnapshot baseline,
        DisplayTopologySnapshot? currentOverride = null,
        bool isWiredScreenActivelyStreamingVirtual = false)
    {
        DisplayTopologySnapshot current = currentOverride ?? CaptureCurrentTopology();
        var diffs = new List<string>();

        bool sameMachine = string.Equals(baseline.MachineFingerprintSha256, current.MachineFingerprintSha256, StringComparison.OrdinalIgnoreCase);
        if (!sameMachine)
        {
            diffs.Add("MachineFingerprint không khớp — Snapshot thuộc về máy tính khác.");
        }

        if (baseline.PhysicalDisplayCount != current.PhysicalDisplayCount)
        {
            diffs.Add($"Số màn hình vật lý thay đổi: Baseline={baseline.PhysicalDisplayCount}, Hiện tại={current.PhysicalDisplayCount}.");
        }

        string? basePrimaryMonitorPath = baseline.Displays.FirstOrDefault(d => d.IsPrimary)?.MonitorDevicePath;
        string? currPrimaryMonitorPath = current.Displays.FirstOrDefault(d => d.IsPrimary)?.MonitorDevicePath;
        bool primaryUnchanged = string.Equals(basePrimaryMonitorPath, currPrimaryMonitorPath, StringComparison.OrdinalIgnoreCase);
        if (!primaryUnchanged)
        {
            diffs.Add($"Màn hình chính thay đổi: Baseline='{baseline.PrimaryGdiDeviceName}', Hiện tại='{current.PrimaryGdiDeviceName}'.");
        }

        foreach (DisplayTopologyPathSnapshot baseDisp in baseline.Displays.Where(d => !d.IsVirtualDisplay))
        {
            DisplayTopologyPathSnapshot? match = current.Displays.FirstOrDefault(c =>
                !c.IsVirtualDisplay &&
                (!string.IsNullOrWhiteSpace(baseDisp.MonitorDevicePath)
                    ? string.Equals(c.MonitorDevicePath, baseDisp.MonitorDevicePath, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(c.GdiDeviceName, baseDisp.GdiDeviceName, StringComparison.OrdinalIgnoreCase)));

            if (match is null)
            {
                diffs.Add($"Thiếu màn hình vật lý đã lưu: {baseDisp.MonitorFriendlyName} ({baseDisp.GdiDeviceName}).");
                continue;
            }

            if (match.Width != baseDisp.Width || match.Height != baseDisp.Height)
            {
                diffs.Add($"Độ phân giải {baseDisp.MonitorFriendlyName} thay đổi: {baseDisp.Width}x{baseDisp.Height} -> {match.Width}x{match.Height}.");
            }

            if (match.PositionX != baseDisp.PositionX || match.PositionY != baseDisp.PositionY)
            {
                diffs.Add($"Vị trí tọa độ {baseDisp.MonitorFriendlyName} thay đổi: ({baseDisp.PositionX},{baseDisp.PositionY}) -> ({match.PositionX},{match.PositionY}).");
            }
        }

        IReadOnlyList<DisplayTopologyPathSnapshot> orphans = DetectOrphanVirtualDisplay(current, isWiredScreenActivelyStreamingVirtual);
        if (orphans.Count > 0)
        {
            diffs.Add($"Phát hiện {orphans.Count} màn hình ảo MttVDD đang hoạt động ngoài phiên phát hình (Orphan Virtual Display).");
        }

        bool physicalIntact = sameMachine &&
                              baseline.PhysicalDisplayCount == current.PhysicalDisplayCount &&
                              primaryUnchanged &&
                              diffs.Count == (orphans.Count > 0 ? 1 : 0);

        return new DisplayTopologyComparisonResult(
            IsSameMachine: sameMachine,
            PhysicalTopologyIntact: physicalIntact,
            PrimaryDisplayUnchanged: primaryUnchanged,
            HasOrphanVirtualDisplay: orphans.Count > 0,
            SnapshotPhysicalCount: baseline.PhysicalDisplayCount,
            CurrentPhysicalCount: current.PhysicalDisplayCount,
            CurrentVirtualCount: current.VirtualDisplayCount,
            Differences: diffs,
            OrphanVirtualDisplays: orphans);
    }

    /// <summary>
    /// Khôi phục cấu hình màn hình từ Snapshot hợp lệ của chính máy tính này.
    /// Mặc định <paramref name="dryRun"/> = <c>true</c> (chỉ kiểm tra an toàn và trả về danh sách các hành động dự kiến, KHÔNG sửa hệ thống).
    /// </summary>
    public DisplayOperationResult RestoreDisplayConfiguration(
        DisplayTopologySnapshot? baseline,
        bool dryRun = true,
        DisplayTopologySnapshot? currentOverride = null)
    {
        if (!ValidateDisplaySnapshot(baseline, out string validationMsg) || baseline is null)
        {
            return new DisplayOperationResult(
                Succeeded: false,
                WasDryRun: dryRun,
                StatusCode: "INVALID_SNAPSHOT",
                Message: validationMsg,
                PlannedActions: Array.Empty<string>());
        }

        DisplayTopologyComparisonResult cmp = CompareDisplayTopology(baseline, currentOverride);
        if (!cmp.IsSameMachine)
        {
            return new DisplayOperationResult(
                Succeeded: false,
                WasDryRun: dryRun,
                StatusCode: "CROSS_MACHINE_BLOCKED",
                Message: "Chặn khôi phục chéo máy tính: Snapshot không thuộc về máy hiện tại.",
                PlannedActions: Array.Empty<string>());
        }

        var actions = new List<string>();
        foreach (DisplayTopologyPathSnapshot orphan in cmp.OrphanVirtualDisplays)
        {
            actions.Add($"Tách màn hình ảo MttVDD '{orphan.MonitorFriendlyName}' ({orphan.GdiDeviceName}) khỏi desktop mở rộng (không tác động GPU vật lý).");
        }

        foreach (DisplayTopologyPathSnapshot phys in baseline.Displays.Where(d => !d.IsVirtualDisplay))
        {
            actions.Add(
                $"Đảm bảo màn hình vật lý '{phys.MonitorFriendlyName}' ({phys.GdiDeviceName}) ở {phys.Width}x{phys.Height}@{phys.RefreshRateHz:0.#}Hz, " +
                $"Tọa độ=({phys.PositionX},{phys.PositionY}), Primary={phys.IsPrimary}.");
        }

        if (cmp.PhysicalTopologyIntact && !cmp.HasOrphanVirtualDisplay)
        {
            return new DisplayOperationResult(
                Succeeded: true,
                WasDryRun: dryRun,
                StatusCode: "ALREADY_CLEAN",
                Message: "Cấu hình 2 màn hình vật lý hiện tại khớp 100% với bản Snapshot gốc và không có màn hình ảo mồ côi.",
                PlannedActions: actions);
        }

        if (dryRun)
        {
            return new DisplayOperationResult(
                Succeeded: true,
                WasDryRun: true,
                StatusCode: "DRY_RUN_READY",
                Message: $"[DRY RUN] Đã lập kế hoạch khôi phục an toàn {baseline.PhysicalDisplayCount} màn hình vật lý ({cmp.Differences.Count} khác biệt được phát hiện). Không có thay đổi nào được ghi xuống hệ thống.",
                PlannedActions: actions);
        }

        // Chế độ thực thi thật (chỉ dùng trên PC ở nhà khi người dùng chủ động yêu cầu Apply):
        // Khôi phục lại vị trí và độ phân giải của các màn hình vật lý qua ChangeDisplaySettingsEx + CDS_UPDATEREGISTRY | CDS_NORESET rồi commit.
        const uint CDS_UPDATEREGISTRY = 0x00000001;
        const uint CDS_NORESET = 0x10000000;
        const uint CDS_SET_PRIMARY = 0x00000010;
        const int DM_POSITION = 0x00000020;
        const int DM_PELSWIDTH = 0x00080000;
        const int DM_PELSHEIGHT = 0x00100000;
        const int DM_DISPLAYFREQUENCY = 0x00400000;

        foreach (DisplayTopologyPathSnapshot phys in baseline.Displays.Where(d => !d.IsVirtualDisplay))
        {
            var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            if (!EnumDisplaySettings(phys.GdiDeviceName, -1, ref dm))
            {
                continue;
            }

            dm.dmPositionX = phys.PositionX;
            dm.dmPositionY = phys.PositionY;
            dm.dmPelsWidth = phys.Width;
            dm.dmPelsHeight = phys.Height;
            dm.dmDisplayFrequency = (int)Math.Round(phys.RefreshRateHz);
            dm.dmFields = DM_POSITION | DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY;

            uint flags = CDS_UPDATEREGISTRY | CDS_NORESET | (phys.IsPrimary ? CDS_SET_PRIMARY : 0u);
            ChangeDisplaySettingsEx(phys.GdiDeviceName, ref dm, IntPtr.Zero, flags, IntPtr.Zero);
        }

        int commitRc = ChangeDisplaySettingsEx(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
        bool ok = commitRc == 0;

        return new DisplayOperationResult(
            Succeeded: ok,
            WasDryRun: false,
            StatusCode: ok ? "RESTORED" : $"CDS_ERROR_{commitRc}",
            Message: ok
                ? "Đã áp dụng khôi phục bố cục màn hình vật lý thành công."
                : $"ChangeDisplaySettingsEx trả về mã {commitRc}. Hãy chạy scripts/recovery/recover-display.ps1 để kiểm tra node MttVDD.",
            PlannedActions: actions);
    }

    internal static bool IsMttVddMonitorOrAdapter(string monitorPath, string adapterPath, string friendlyName)
    {
        return ContainsToken(monitorPath, "MttVDD") ||
               ContainsToken(adapterPath, "MttVDD") ||
               ContainsToken(friendlyName, "MttVDD") ||
               ContainsToken(friendlyName, "MikeTheTech");
    }

    internal static bool IsGenericVirtualDisplay(string monitorPath, string adapterPath, string friendlyName, uint outputTech)
    {
        const uint DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INDIRECT_WIRED = 16;
        const uint DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INDIRECT_VIRTUAL = 17;

        if (outputTech is DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INDIRECT_WIRED or DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INDIRECT_VIRTUAL)
        {
            return true;
        }

        return IsMttVddMonitorOrAdapter(monitorPath, adapterPath, friendlyName) ||
               ContainsToken(friendlyName, "Virtual Display") ||
               ContainsToken(monitorPath, "VDD");
    }

    private static bool ContainsToken(string? input, string token) =>
        !string.IsNullOrWhiteSpace(input) && input.Contains(token, StringComparison.OrdinalIgnoreCase);

    private static string SanitizeDevicePathForLocalSnapshot(string path) =>
        string.IsNullOrWhiteSpace(path) ? string.Empty : path.Trim('\0', ' ');

    private static bool QueryIsPrimaryGdiDevice(string gdiName, int posX, int posY)
    {
        if (!string.IsNullOrWhiteSpace(gdiName))
        {
            for (uint devNum = 0; devNum < 16; devNum++)
            {
                var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                if (!EnumDisplayDevices(null, devNum, ref dd, 0))
                {
                    break;
                }

                string name = dd.DeviceName?.Trim('\0', ' ') ?? string.Empty;
                if (string.Equals(name, gdiName, StringComparison.OrdinalIgnoreCase))
                {
                    const int DISPLAY_DEVICE_PRIMARY_DEVICE = 0x00000004;
                    return (dd.StateFlags & DISPLAY_DEVICE_PRIMARY_DEVICE) != 0;
                }
            }
        }

        return posX == 0 && posY == 0;
    }

    private static Dictionary<string, int> QueryMonitorDpiByGdiName()
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        MonitorEnumDelegate callback = (IntPtr hMonitor, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(hMonitor, ref mi) && !string.IsNullOrWhiteSpace(mi.szDevice))
            {
                int scale = 100;
                if (GetDpiForMonitor(hMonitor, 0, out uint dpiX, out _) == 0 && dpiX > 0)
                {
                    scale = (int)Math.Round((dpiX * 100.0) / 96.0);
                }

                result[mi.szDevice.Trim('\0', ' ')] = scale;
            }

            return true;
        };

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        return result;
    }

    private static string QuerySourceGdiDeviceName(LUID adapterId, uint sourceId)
    {
        var req = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
        {
            header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                type = 1, // DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME
                size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                adapterId = adapterId,
                id = sourceId
            }
        };

        return DisplayConfigGetDeviceInfo(ref req) == 0
            ? (req.viewGdiDeviceName?.Trim('\0', ' ') ?? string.Empty)
            : string.Empty;
    }

    private static (string MonitorPath, string FriendlyName) QueryTargetMonitorInfo(LUID adapterId, uint targetId)
    {
        var req = new DISPLAYCONFIG_TARGET_DEVICE_NAME
        {
            header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                type = 2, // DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME
                size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                adapterId = adapterId,
                id = targetId
            }
        };

        if (DisplayConfigGetDeviceInfo(ref req) != 0)
        {
            return (string.Empty, string.Empty);
        }

        return (
            req.monitorDevicePath?.Trim('\0', ' ') ?? string.Empty,
            req.monitorFriendlyDeviceName?.Trim('\0', ' ') ?? string.Empty);
    }

    private static string QueryAdapterDevicePath(LUID adapterId)
    {
        var req = new DISPLAYCONFIG_ADAPTER_NAME
        {
            header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                type = 4, // DISPLAYCONFIG_DEVICE_INFO_GET_ADAPTER_NAME
                size = (uint)Marshal.SizeOf<DISPLAYCONFIG_ADAPTER_NAME>(),
                adapterId = adapterId,
                id = 0
            }
        };

        return DisplayConfigGetDeviceInfo(ref req) == 0
            ? (req.adapterDevicePath?.Trim('\0', ' ') ?? string.Empty)
            : string.Empty;
    }

    #region Win32 CCD & GDI Interop

    private delegate bool MonitorEnumDelegate(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        [Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements,
        [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray,
        IntPtr currentTopologyId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME requestPacket);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME requestPacket);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_ADAPTER_NAME requestPacket);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string? lpszDeviceName, ref DEVMODE lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string? lpszDeviceName, IntPtr lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumDelegate lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_RATIONAL
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTL
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_SOURCE_MODE
    {
        public uint width;
        public uint height;
        public uint pixelFormat;
        public POINTL position;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct DISPLAYCONFIG_MODE_INFO_UNION
    {
        [FieldOffset(0)]
        public DISPLAYCONFIG_SOURCE_MODE sourceMode;

        [FieldOffset(0)]
        private unsafe fixed byte _padding[48];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        public uint infoType;
        public uint id;
        public LUID adapterId;
        public DISPLAYCONFIG_MODE_INFO_UNION modeInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string monitorDevicePath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_ADAPTER_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string adapterDevicePath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

    #endregion
}
