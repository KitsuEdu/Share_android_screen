using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Xml.Linq;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;

namespace WiredScreen.Display;

/// <summary>
/// Adapter quản lý an toàn và khóa phiên bản cho trình điều khiển màn hình ảo <c>VirtualDrivers/Virtual-Display-Driver</c> (<c>MttVDD</c> IddCx UMDF2).
/// Chính sách bảo mật bắt buộc (Task 04D.1):
/// - KHÔNG tự động tải, KHÔNG tự động cập nhật, KHÔNG tự động cài đặt driver.
/// - KHÔNG sử dụng kênh <c>\\.\pipe\MTTVirtualDisplayPipe</c> do kiểm toán mã nguồn <c>Driver.cpp</c> (26.12.3) xác nhận
///   SDDL <c>D:(A;;GA;;;WD)</c> cấp quyền Generic All cho Everyone mà chưa kiểm tra Admin trên hầu hết lệnh điều khiển.
/// - Nhận diện driver đã cài, phiên bản driver, trạng thái PnP, phân biệt màn hình vật lý với màn hình ảo qua SetupAPI + Windows CCD
///   (không hardcode <c>DISPLAY3</c>).
/// - Chuẩn bị cơ chế điều chỉnh độ phân giải (<c>1340x800@60Hz</c> SDR Landscape, fallback <c>1280x800</c>, <c>1280x720</c>)
///   và vị trí màn hình thứ ba bên cạnh 2 màn hình vật lý mà không bao giờ đổi màn hình chính hay chuyển sang chế độ chỉ màn hình ảo.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class VirtualDisplayProvider : IDisplayProvider
{
    public const string DefaultVddConfigPath = @"C:\VirtualDisplayDriver\vdd_settings.xml";
    public const string PinnedDriverVersion = "26.12.3";
    public const string PinnedInfDriverVersion = "26.12.3.103";

    private readonly VddPackageVerifier _packageVerifier;
    private readonly DisplayTopologySnapshotService _snapshotService;

    public string ProviderName => "Virtual-Display-Driver (IddCx UMDF2 — Pinned 26.12.3) Adapter";
    public VddPackageVerifier PackageVerifier => _packageVerifier;
    public DisplayTopologySnapshotService SnapshotService => _snapshotService;

    public VirtualDisplayProvider(
        VddPackageVerifier? packageVerifier = null,
        DisplayTopologySnapshotService? snapshotService = null)
    {
        _packageVerifier = packageVerifier ?? new VddPackageVerifier();
        _snapshotService = snapshotService ?? new DisplayTopologySnapshotService();
    }

    public static string ToVietnameseReadinessLabel(Level5ReadinessState state) => state switch
    {
        Level5ReadinessState.DriverNotInstalled => "Chưa có driver",
        Level5ReadinessState.PackageNotVerified => "Chưa xác minh",
        Level5ReadinessState.PackageIntegrityVerified => "Đã xác minh tính toàn vẹn",
        Level5ReadinessState.InstallationNotApproved => "Chưa được phê duyệt cài đặt",
        Level5ReadinessState.DriverIncompatible => "Driver không tương thích",
        Level5ReadinessState.DriverInstalled => "Driver đã cài",
        Level5ReadinessState.ReadyToCreateDisplay => "Sẵn sàng tạo màn hình",
        Level5ReadinessState.VirtualDisplayActive => "Màn hình ảo đang hoạt động",
        Level5ReadinessState.ConfigurationError => "Lỗi cấu hình",
        Level5ReadinessState.RecoveryRequired => "Cần khôi phục",
        _ => state.ToString()
    };

    public VirtualDriverStatus InspectDriverStatus()
    {
        VddPackageVerificationReport pkgReport = _packageVerifier.VerifyPackage();
        InstalledPnpVddInfo pnpInfo = QueryInstalledMttVddPnpDevice();
        DisplayTopologySnapshot currentTopology = _snapshotService.CaptureCurrentTopology();

        var activeManagedVirtualDisplays = currentTopology.Displays
            .Where(d => d.IsVirtualDisplay && d.IsManagedByWiredScreen)
            .ToList();

        var unmetConditions = new List<string>();
        if (!pkgReport.PackageExists)
        {
            unmetConditions.Add("Chưa có gói offline VirtualDisplayDriver-x64.Driver.Only.zip trong .local/vendor/virtual-display-driver/26.12.3/package/.");
        }
        else if (!pkgReport.Sha256Matched || !pkgReport.SignatureValid || !pkgReport.CatalogVerified)
        {
            unmetConditions.Add($"Gói driver chưa đạt kiểm tra toàn vẹn ({pkgReport.Classification}: {pkgReport.Reason}).");
        }

        if (!pkgReport.InstallationApproved)
        {
            unmetConditions.Add("Trường installationApproved=false trong VERSION.lock.json (Từ chối trên máy công ty; chỉ phê duyệt thủ công trên PC cá nhân ở nhà).");
        }

        if (_snapshotService.TryLoadLatestCleanSnapshot() is null)
        {
            unmetConditions.Add("Chưa lưu bản Snapshot cấu hình 2 màn hình vật lý gốc trước khi thao tác.");
        }

        if (!pnpInfo.IsPresent)
        {
            unmetConditions.Add("Trình điều khiển MttVDD (Hardware ID: Root\\MttVDD) chưa được cài đặt trên Windows.");
        }

        Level5ReadinessState readiness;
        if (pnpInfo.IsPresent)
        {
            bool versionCompatible = string.IsNullOrWhiteSpace(pnpInfo.DriverVersion) ||
                                     pnpInfo.DriverVersion.StartsWith(PinnedDriverVersion + ".", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(pnpInfo.DriverVersion, PinnedDriverVersion, StringComparison.OrdinalIgnoreCase);

            if (!versionCompatible)
            {
                readiness = Level5ReadinessState.DriverIncompatible;
                unmetConditions.Add($"Phiên bản driver đang cài ({pnpInfo.DriverVersion}) không khớp phiên bản đã khóa ({PinnedDriverVersion}).");
            }
            else if (pnpInfo.HasProblem)
            {
                readiness = pnpInfo.ProblemCode == 43
                    ? Level5ReadinessState.RecoveryRequired
                    : Level5ReadinessState.ConfigurationError;
                unmetConditions.Add($"Thiết bị PnP MttVDD báo mã lỗi {pnpInfo.ProblemCode} ({pnpInfo.StatusText}).");
            }
            else if (currentTopology.PhysicalDisplayCount == 0 && activeManagedVirtualDisplays.Count > 0)
            {
                // Đang rơi vào trạng thái chỉ còn màn hình ảo (rủi ro Issue #531 màn hình đen)
                readiness = Level5ReadinessState.RecoveryRequired;
                unmetConditions.Add("CẢNH BÁO: Không thấy màn hình vật lý hoạt động — Cần chạy khôi phục cấu hình màn hình ngay.");
            }
            else if (activeManagedVirtualDisplays.Count > 0)
            {
                readiness = Level5ReadinessState.VirtualDisplayActive;
            }
            else
            {
                readiness = pkgReport.InstallationApproved
                    ? Level5ReadinessState.ReadyToCreateDisplay
                    : Level5ReadinessState.DriverInstalled;
            }
        }
        else
        {
            // Driver chưa cài đặt trên máy hiện tại
            readiness = pkgReport.Classification switch
            {
                VddPackageVerificationResult.PackageMissing => Level5ReadinessState.DriverNotInstalled,
                VddPackageVerificationResult.HashMismatch or
                VddPackageVerificationResult.SignatureInvalid or
                VddPackageVerificationResult.SignatureUnknown or
                VddPackageVerificationResult.CatalogNotVerified or
                VddPackageVerificationResult.VersionMismatch => Level5ReadinessState.PackageNotVerified,
                VddPackageVerificationResult.ReviewRequired => Level5ReadinessState.InstallationNotApproved,
                VddPackageVerificationResult.Verified => Level5ReadinessState.PackageIntegrityVerified,
                _ => Level5ReadinessState.DriverNotInstalled
            };
        }

        string readinessLabel = ToVietnameseReadinessLabel(readiness);
        string verificationSummary = pnpInfo.IsPresent
            ? $"{readinessLabel} | Driver PnP: {pnpInfo.DriverVersion ?? "N/A"} ({pnpInfo.StatusText}) | Gói {pkgReport.PinnedVersion}: {pkgReport.Classification}"
            : $"{readinessLabel} | Chưa cài MttVDD | Gói offline {pkgReport.PinnedVersion}: {pkgReport.Classification} (SHA-256={(pkgReport.Sha256Matched ? "Khớp" : "Chưa khớp")}, Catalog={(pkgReport.CatalogVerified ? "Hợp lệ" : "Chưa xác minh")})";

        return new VirtualDriverStatus(
            IsDriverInstalled: pnpInfo.IsPresent,
            IsControlPipeReachable: false, // Named Pipe control bị vô hiệu hóa theo chính sách bảo mật (DACL D:(A;;GA;;;WD))
            DriverProjectName: "VirtualDrivers/Virtual-Display-Driver (MttVDD IddCx)",
            VerificationStatus: verificationSummary,
            ConfigFilePath: DefaultVddConfigPath,
            Notes: pkgReport.Reason,
            PinnedVersion: pkgReport.PinnedVersion,
            InstalledDriverVersion: pnpInfo.DriverVersion,
            PnpDeviceStatus: pnpInfo.StatusText,
            PnpDeviceInstanceId: pnpInfo.DeviceInstanceId,
            ActiveVirtualDisplayCount: activeManagedVirtualDisplays.Count,
            ReadinessState: readiness,
            ReadinessStateDisplayText: readinessLabel,
            PackageVerification: pkgReport.Classification,
            InstallationApproved: pkgReport.InstallationApproved,
            UnmetConditions: unmetConditions);
    }

    public IReadOnlyList<DisplaySourceDescriptor> GetSources()
    {
        VirtualDriverStatus status = InspectDriverStatus();
        if (!status.IsDriverInstalled || status.ActiveVirtualDisplayCount == 0)
        {
            return
            [
                new DisplaySourceDescriptor(
                    Id: "VIRTUAL:VDD_LEVEL5",
                    DisplayName: "Mở rộng màn hình — Extend Display (Level 5 — Virtual Display 1340x800)",
                    Kind: DisplaySourceKind.VirtualDisplay,
                    DeviceName: "Root\\MttVDD",
                    IsPrimary: false,
                    IsAvailable: false,
                    Width: 1340,
                    Height: 800,
                    DesktopLeft: 0,
                    DesktopTop: 0,
                    RefreshRateHz: 60,
                    DpiScalePercent: 100,
                    Orientation: DisplayOrientationKind.Landscape,
                    StatusReason: $"{status.ReadinessStateDisplayText} — Phiên bản khóa {status.PinnedVersion} ({status.PackageVerification})")
            ];
        }

        // Khi driver đã cài và màn hình ảo đang hoạt động, ExistingDisplayProvider (DXGI) sẽ liệt kê màn hình đó dựa trên thông tin thiết bị thực tế.
        return Array.Empty<DisplaySourceDescriptor>();
    }

    /// <summary>
    /// Sinh cấu hình <c>vdd_settings.xml</c> tối giản, an toàn cho màn hình thứ 3 (Galaxy Tab A9 <c>1340x800 @ 60Hz</c> SDR Landscape
    /// kèm fallback <c>1280x800</c>, <c>1280x720</c>, <c>1920x1080</c>):
    /// - Giới hạn chỉ 4 mode @ 1 tần số quét 60Hz để phòng ngừa giới hạn bộ đệm mode của IddCx (commit <c>99ff2c3</c>).
    /// - Tắt <c>SendLogsThroughPipe</c>, tắt <c>HDRPlus</c>/<c>SDR10bit</c> và đặt <c>D3D12SwapChain=false</c> để ưu tiên ổn định D3D11.
    /// - Không bao giờ tự động ghi vào <c>C:\VirtualDisplayDriver</c>.
    /// </summary>
    public static string GenerateTabA9VddSettingsXml(int monitorCount = 1)
    {
        int clampedCount = Math.Clamp(monitorCount, 1, 2);
        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("vdd_settings",
                new XElement("monitors", new XElement("count", clampedCount)),
                new XElement("gpu", new XElement("friendlyname", "default")),
                new XElement("global", new XElement("g_refresh_rate", 60)),
                new XElement("resolutions",
                    CreateResElement(1340, 800, 60),
                    CreateResElement(1280, 800, 60),
                    CreateResElement(1280, 720, 60),
                    CreateResElement(1920, 1080, 60)),
                new XElement("logging",
                    new XElement("SendLogsThroughPipe", "false"),
                    new XElement("logging", "false"),
                    new XElement("debuglogging", "false")),
                new XElement("colour",
                    new XElement("SDR10bit", "false"),
                    new XElement("HDRPlus", "false"),
                    new XElement("ColourFormat", "RGB")),
                new XElement("cursor",
                    new XElement("HardwareCursor", "true"),
                    new XElement("CursorMaxX", 128),
                    new XElement("CursorMaxY", 128),
                    new XElement("AlphaCursorSupport", "true")),
                new XElement("edid",
                    new XElement("CustomEdid", "false"),
                    new XElement("CustomDisplayId", "false"),
                    new XElement("PreventSpoof", "false"),
                    new XElement("EdidCeaOverride", "false")),
                new XElement("iddcx",
                    new XElement("D3D12SwapChain", "false"),
                    new XElement("VirtualI2c", "false"),
                    new XElement("StaticDesktopReencodeFrameCount", 0))));

        return doc.Declaration + Environment.NewLine + doc.ToString();
    }

    /// <summary>
    /// Chuẩn bị kích hoạt và đặt vị trí màn hình ảo thứ 3 bên cạnh các màn hình vật lý hiện có (không đổi Primary, không tắt màn vật lý).
    /// Chặn nghiêm ngặt khi driver chưa cài hoặc <c>installationApproved=false</c>, mặc định <paramref name="dryRun"/> = <c>true</c>.
    /// </summary>
    public DisplayOperationResult EnableVirtualDisplay(int targetWidth = 1340, int targetHeight = 800, int refreshHz = 60, bool dryRun = true)
    {
        VirtualDriverStatus status = InspectDriverStatus();
        if (!status.IsDriverInstalled)
        {
            return new DisplayOperationResult(
                Succeeded: false,
                WasDryRun: dryRun,
                StatusCode: "DRIVER_NOT_INSTALLED",
                Message: "Chưa cài đặt driver MttVDD trên hệ thống. WiredScreen không tự động cài driver.",
                PlannedActions: Array.Empty<string>());
        }

        if (!status.InstallationApproved)
        {
            return new DisplayOperationResult(
                Succeeded: false,
                WasDryRun: dryRun,
                StatusCode: "INSTALLATION_NOT_APPROVED",
                Message: "Chưa phê duyệt sử dụng driver (installationApproved=false trong VERSION.lock.json).",
                PlannedActions: Array.Empty<string>());
        }

        DisplayTopologySnapshot topology = _snapshotService.CaptureCurrentTopology();
        if (topology.PhysicalDisplayCount <= 0)
        {
            return new DisplayOperationResult(
                Succeeded: false,
                WasDryRun: dryRun,
                StatusCode: "NO_PHYSICAL_DISPLAY",
                Message: "Từ chối bật màn hình ảo khi không xác định được màn hình vật lý để tránh chế độ chỉ màn hình ảo (Issue #531).",
                PlannedActions: Array.Empty<string>());
        }

        int rightMostEdge = topology.Displays
            .Where(d => !d.IsVirtualDisplay)
            .Select(d => d.PositionX + d.Width)
            .DefaultIfEmpty(1920)
            .Max();

        var planned = new List<string>
        {
            $"Giữ nguyên {topology.PhysicalDisplayCount} màn hình vật lý hiện tại và giữ nguyên màn hình chính '{topology.PrimaryGdiDeviceName}'.",
            $"Đặt màn hình ảo MttVDD ở chế độ Extend Desktop tại tọa độ ({rightMostEdge}, 0) với cấu hình {targetWidth}x{targetHeight} @ {refreshHz}Hz SDR Landscape."
        };

        DisplayTopologyPathSnapshot? activeVirt = topology.Displays.FirstOrDefault(d => d.IsVirtualDisplay && d.IsManagedByWiredScreen);
        if (dryRun || activeVirt is null)
        {
            return new DisplayOperationResult(
                Succeeded: activeVirt is not null || dryRun,
                WasDryRun: true,
                StatusCode: activeVirt is not null ? "DRY_RUN_EXTEND_READY" : "WAITING_FOR_PNP_DISPLAY_TARGET",
                Message: activeVirt is not null
                    ? $"[DRY RUN] Sẵn sàng áp dụng cấu hình màn hình thứ 3 ({targetWidth}x{targetHeight}@{refreshHz}Hz tại X={rightMostEdge})."
                    : "Driver đã cài nhưng chưa có target màn hình ảo đang bật trong Windows Display Settings.",
                PlannedActions: planned);
        }

        DisplayOperationResult resResult = ConfigureResolution(activeVirt.GdiDeviceName, targetWidth, targetHeight, refreshHz, dryRun: false);
        if (!resResult.Succeeded)
        {
            return resResult;
        }

        return ConfigureDisplayPosition(activeVirt.GdiDeviceName, rightMostEdge, 0, dryRun: false);
    }

    public DisplayOperationResult DisableVirtualDisplay(bool dryRun = true)
    {
        DisplayTopologySnapshot topology = _snapshotService.CaptureCurrentTopology();
        DisplayTopologyPathSnapshot? activeVirt = topology.Displays.FirstOrDefault(d => d.IsVirtualDisplay && d.IsManagedByWiredScreen);
        if (activeVirt is null)
        {
            return new DisplayOperationResult(
                Succeeded: true,
                WasDryRun: dryRun,
                StatusCode: "NO_ACTIVE_VIRTUAL_DISPLAY",
                Message: "Không có màn hình ảo MttVDD nào đang gắn vào desktop.",
                PlannedActions: Array.Empty<string>());
        }

        if (topology.PhysicalDisplayCount <= 0)
        {
            return new DisplayOperationResult(
                Succeeded: false,
                WasDryRun: dryRun,
                StatusCode: "ABORT_LAST_DISPLAY",
                Message: "Từ chối ngắt màn hình cuối cùng khi chưa khôi phục màn hình vật lý.",
                PlannedActions: Array.Empty<string>());
        }

        var planned = new List<string>
        {
            $"Tách màn hình ảo MttVDD '{activeVirt.GdiDeviceName}' khỏi Windows Desktop (giữ nguyên {topology.PhysicalDisplayCount} màn hình vật lý)."
        };

        if (dryRun)
        {
            return new DisplayOperationResult(
                Succeeded: true,
                WasDryRun: true,
                StatusCode: "DRY_RUN_DETACH_READY",
                Message: $"[DRY RUN] Sẽ tách an toàn màn hình ảo '{activeVirt.GdiDeviceName}' khỏi desktop mà không đụng tới màn hình vật lý.",
                PlannedActions: planned);
        }

        // Tách nguồn ảo khỏi desktop qua ChangeDisplaySettingsEx với dmPelsWidth=0, dmPelsHeight=0 + DM_POSITION
        const uint CDS_UPDATEREGISTRY = 0x00000001;
        const uint CDS_NORESET = 0x10000000;
        const int DM_POSITION = 0x00000020;
        const int DM_PELSWIDTH = 0x00080000;
        const int DM_PELSHEIGHT = 0x00100000;

        var dm = new DEVMODE
        {
            dmSize = (short)Marshal.SizeOf<DEVMODE>(),
            dmPelsWidth = 0,
            dmPelsHeight = 0,
            dmFields = DM_POSITION | DM_PELSWIDTH | DM_PELSHEIGHT
        };

        ChangeDisplaySettingsEx(activeVirt.GdiDeviceName, ref dm, IntPtr.Zero, CDS_UPDATEREGISTRY | CDS_NORESET, IntPtr.Zero);
        int rc = ChangeDisplaySettingsEx(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);

        return new DisplayOperationResult(
            Succeeded: rc == 0,
            WasDryRun: false,
            StatusCode: rc == 0 ? "VIRTUAL_DISPLAY_DETACHED" : $"CDS_ERROR_{rc}",
            Message: rc == 0
                ? $"Đã tách màn hình ảo '{activeVirt.GdiDeviceName}' và thu hồi cửa sổ về màn hình vật lý."
                : $"Không thể tách màn hình ảo qua GDI (mã {rc}). Dùng scripts/recovery/recover-display.ps1 để tắt node PnP.",
            PlannedActions: planned);
    }

    public DisplayOperationResult ConfigureResolution(string virtualGdiDeviceName, int width, int height, int refreshHz = 60, bool dryRun = true)
    {
        DisplayTopologySnapshot topology = _snapshotService.CaptureCurrentTopology();
        DisplayTopologyPathSnapshot? target = topology.Displays.FirstOrDefault(d =>
            string.Equals(d.GdiDeviceName, virtualGdiDeviceName, StringComparison.OrdinalIgnoreCase));

        if (target is null)
        {
            return new DisplayOperationResult(false, dryRun, "DISPLAY_NOT_FOUND", $"Không tìm thấy màn hình '{virtualGdiDeviceName}'.", Array.Empty<string>());
        }

        if (!target.IsVirtualDisplay || target.IsPrimary)
        {
            return new DisplayOperationResult(
                Succeeded: false,
                WasDryRun: dryRun,
                StatusCode: "PHYSICAL_DISPLAY_PROTECTED",
                Message: $"TỪ CHỐI AN TOÀN: '{virtualGdiDeviceName}' là màn hình vật lý hoặc màn hình chính. Chỉ cho phép đổi độ phân giải trên màn hình ảo phụ.",
                PlannedActions: Array.Empty<string>());
        }

        (int Width, int Height)[] candidates =
        [
            (width, height),
            (1280, 800),
            (1280, 720)
        ];

        (int chosenW, int chosenH) = SelectSupportedModeOrFallback(virtualGdiDeviceName, candidates, refreshHz);
        var planned = new List<string>
        {
            $"Đặt độ phân giải màn hình ảo '{virtualGdiDeviceName}' thành {chosenW}x{chosenH} @ {refreshHz}Hz Landscape SDR."
        };

        if (dryRun)
        {
            return new DisplayOperationResult(true, true, "DRY_RUN_MODE_READY", $"[DRY RUN] Sẽ áp dụng mode {chosenW}x{chosenH}@{refreshHz}Hz cho '{virtualGdiDeviceName}'.", planned);
        }

        var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
        if (!EnumDisplaySettings(virtualGdiDeviceName, -1, ref dm))
        {
            return new DisplayOperationResult(false, false, "ENUM_MODE_FAILED", "Không đọc được cấu hình hiện tại của màn hình ảo.", planned);
        }

        const int DM_PELSWIDTH = 0x00080000;
        const int DM_PELSHEIGHT = 0x00100000;
        const int DM_DISPLAYFREQUENCY = 0x00400000;
        const uint CDS_UPDATEREGISTRY = 0x00000001;

        dm.dmPelsWidth = chosenW;
        dm.dmPelsHeight = chosenH;
        dm.dmDisplayFrequency = refreshHz;
        dm.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY;

        int rc = ChangeDisplaySettingsEx(virtualGdiDeviceName, ref dm, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero);
        return new DisplayOperationResult(
            Succeeded: rc == 0,
            WasDryRun: false,
            StatusCode: rc == 0 ? "RESOLUTION_APPLIED" : $"CDS_ERROR_{rc}",
            Message: rc == 0
                ? $"Đã đặt độ phân giải màn hình ảo thành {chosenW}x{chosenH} @ {refreshHz}Hz."
                : $"ChangeDisplaySettingsEx trả về mã {rc}.",
            PlannedActions: planned);
    }

    public DisplayOperationResult ConfigureDisplayPosition(string virtualGdiDeviceName, int posX, int posY, bool dryRun = true)
    {
        DisplayTopologySnapshot topology = _snapshotService.CaptureCurrentTopology();
        DisplayTopologyPathSnapshot? target = topology.Displays.FirstOrDefault(d =>
            string.Equals(d.GdiDeviceName, virtualGdiDeviceName, StringComparison.OrdinalIgnoreCase));

        if (target is null)
        {
            return new DisplayOperationResult(false, dryRun, "DISPLAY_NOT_FOUND", $"Không tìm thấy màn hình '{virtualGdiDeviceName}'.", Array.Empty<string>());
        }

        if (!target.IsVirtualDisplay || target.IsPrimary)
        {
            return new DisplayOperationResult(
                Succeeded: false,
                WasDryRun: dryRun,
                StatusCode: "PHYSICAL_DISPLAY_PROTECTED",
                Message: $"TỪ CHỐI AN TOÀN: Không được phép dịch chuyển vị trí màn hình vật lý hoặc màn hình chính '{virtualGdiDeviceName}'.",
                PlannedActions: Array.Empty<string>());
        }

        if (posX == 0 && posY == 0)
        {
            return new DisplayOperationResult(
                Succeeded: false,
                WasDryRun: dryRun,
                StatusCode: "PRIMARY_ORIGIN_FORBIDDEN",
                Message: "Không được đặt màn hình ảo trùng gốc tọa độ (0,0) của màn hình chính.",
                PlannedActions: Array.Empty<string>());
        }

        var planned = new List<string>
        {
            $"Đặt vị trí màn hình ảo '{virtualGdiDeviceName}' tại ({posX}, {posY}) bên cạnh màn hình vật lý."
        };

        if (dryRun)
        {
            return new DisplayOperationResult(true, true, "DRY_RUN_POSITION_READY", $"[DRY RUN] Sẽ đặt tọa độ màn hình ảo '{virtualGdiDeviceName}' tại ({posX}, {posY}).", planned);
        }

        var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
        if (!EnumDisplaySettings(virtualGdiDeviceName, -1, ref dm))
        {
            return new DisplayOperationResult(false, false, "ENUM_MODE_FAILED", "Không đọc được cấu hình màn hình ảo.", planned);
        }

        const int DM_POSITION = 0x00000020;
        const uint CDS_UPDATEREGISTRY = 0x00000001;
        dm.dmPositionX = posX;
        dm.dmPositionY = posY;
        dm.dmFields = DM_POSITION;

        int rc = ChangeDisplaySettingsEx(virtualGdiDeviceName, ref dm, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero);
        return new DisplayOperationResult(
            Succeeded: rc == 0,
            WasDryRun: false,
            StatusCode: rc == 0 ? "POSITION_APPLIED" : $"CDS_ERROR_{rc}",
            Message: rc == 0
                ? $"Đã đặt vị trí màn hình ảo tại ({posX}, {posY})."
                : $"ChangeDisplaySettingsEx trả về mã {rc}.",
            PlannedActions: planned);
    }

    public DisplayOperationResult RestoreDisplayConfiguration(bool dryRun = true)
    {
        DisplayTopologySnapshot? baseline = _snapshotService.TryLoadLatestCleanSnapshot();
        return _snapshotService.RestoreDisplayConfiguration(baseline, dryRun: dryRun);
    }

    private static (int Width, int Height) SelectSupportedModeOrFallback(
        string gdiDeviceName,
        IReadOnlyList<(int Width, int Height)> candidates,
        int preferredHz)
    {
        var supported = new HashSet<(int, int)>();
        var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
        for (int modeIdx = 0; EnumDisplaySettings(gdiDeviceName, modeIdx, ref dm); modeIdx++)
        {
            if (dm.dmDisplayFrequency == preferredHz || dm.dmDisplayFrequency == 0)
            {
                supported.Add((dm.dmPelsWidth, dm.dmPelsHeight));
            }
        }

        foreach ((int w, int h) in candidates)
        {
            if (supported.Contains((w, h)))
            {
                return (w, h);
            }
        }

        return candidates[0];
    }

    private static XElement CreateResElement(int width, int height, int hz) =>
        new("resolution",
            new XElement("width", width),
            new XElement("height", height),
            new XElement("refresh_rate", hz));

    internal sealed record InstalledPnpVddInfo(
        bool IsPresent,
        string? DeviceInstanceId,
        string? DriverVersion,
        string StatusText,
        bool HasProblem,
        uint ProblemCode,
        string? PublishedInf = null);

    /// <summary>
    /// Đọc trạng thái PnP thực tế của thiết bị <c>Root\MttVDD</c> / <c>MttVDD</c> thuộc lớp Display (<c>{4d36e968-e325-11ce-bfc1-08002be10318}</c>)
    /// hoàn toàn ở chế độ chỉ đọc qua SetupAPI + CfgMgr32 (không yêu cầu quyền Admin).
    /// </summary>
    internal static InstalledPnpVddInfo QueryInstalledMttVddPnpDevice()
    {
        Guid displayClassGuid = new("4d36e968-e325-11ce-bfc1-08002be10318");
        const uint DIGCF_PRESENT = 0x00000002;

        IntPtr hDevInfo = SetupDiGetClassDevsW(ref displayClassGuid, null, IntPtr.Zero, DIGCF_PRESENT);
        if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1))
        {
            return new InstalledPnpVddInfo(false, null, null, "NOT_PRESENT", false, 0);
        }

        try
        {
            for (uint idx = 0; idx < 32; idx++)
            {
                var devData = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
                if (!SetupDiEnumDeviceInfo(hDevInfo, idx, ref devData))
                {
                    break;
                }

                // SPDRP_HARDWAREID = 0x00000001
                string hwIds = GetDeviceRegistryStringProperty(hDevInfo, ref devData, 0x00000001);
                if (!hwIds.Split('\0').Any(id => id.Equals(@"Root\MttVDD", StringComparison.OrdinalIgnoreCase)
                    || id.Equals("MttVDD", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                string instanceId = GetDeviceInstanceId(hDevInfo, ref devData);
                // Bảo vệ bổ sung: MttVDD là thiết bị phần mềm Root-enumerated, không bao giờ là card đồ họa PCI vật lý
                if (!instanceId.StartsWith(@"ROOT\DISPLAY\", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var (drvVer, publishedInf) = ReadDeviceDriverKey(hDevInfo, ref devData);
                uint status = 0;
                uint problem = 0;
                int cr = CM_Get_DevNode_Status(out status, out problem, devData.DevInst, 0);
                const uint DN_HAS_PROBLEM = 0x00000400;
                bool hasProblem = cr != 0 || (status & DN_HAS_PROBLEM) != 0 || problem != 0;
                string statusText = hasProblem ? $"PROBLEM_CODE_{problem}" : "OK";

                return new InstalledPnpVddInfo(
                    IsPresent: true,
                    DeviceInstanceId: instanceId,
                    DriverVersion: drvVer,
                    StatusText: statusText,
                    HasProblem: hasProblem,
                    ProblemCode: problem,
                    PublishedInf: publishedInf);
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(hDevInfo);
        }

        return new InstalledPnpVddInfo(false, null, null, "NOT_INSTALLED", false, 0);
    }

    private static string GetDeviceRegistryStringProperty(IntPtr hDevInfo, ref SP_DEVINFO_DATA devData, uint propertyId)
    {
        byte[] buffer = new byte[1024];
        if (!SetupDiGetDeviceRegistryPropertyW(hDevInfo, ref devData, propertyId, out _, buffer, (uint)buffer.Length, out uint required) || required == 0)
        {
            return string.Empty;
        }

        string raw = System.Text.Encoding.Unicode.GetString(buffer, 0, (int)Math.Min(required, (uint)buffer.Length));
        return raw.Replace('\0', ' ').Trim();
    }

    private static string GetDeviceInstanceId(IntPtr hDevInfo, ref SP_DEVINFO_DATA devData)
    {
        char[] chars = new char[260];
        if (!SetupDiGetDeviceInstanceIdW(hDevInfo, ref devData, chars, (uint)chars.Length, out _))
        {
            return string.Empty;
        }

        int nullIdx = Array.IndexOf(chars, '\0');
        return nullIdx >= 0 ? new string(chars, 0, nullIdx) : new string(chars);
    }

    private static (string? Version, string? InfPath) ReadDeviceDriverKey(IntPtr hDevInfo, ref SP_DEVINFO_DATA devData)
    {
        // SPDRP_DRIVER = 0x00000009 -> ví dụ "{4d36e968-e325-11ce-bfc1-08002be10318}\0002"
        string driverKeyRel = GetDeviceRegistryStringProperty(hDevInfo, ref devData, 0x00000009);
        if (string.IsNullOrWhiteSpace(driverKeyRel))
        {
            return default;
        }

        try
        {
            using var hklm = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64);
            using var key = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + driverKeyRel);
            return (key?.GetValue("DriverVersion")?.ToString(), key?.GetValue("InfPath")?.ToString());
        }
        catch
        {
            return default;
        }
    }

    #region SetupAPI, CfgMgr32 & GDI Interop

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex, ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceRegistryPropertyW(
        IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        uint property,
        out uint propertyRegDataType,
        [Out] byte[] propertyBuffer,
        uint propertyBufferSize,
        out uint requiredSize);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInstanceIdW(
        IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        [Out] char[] deviceInstanceId,
        uint deviceInstanceIdSize,
        out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_Status(out uint status, out uint problemNumber, uint dnDevInst, uint ulFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string? lpszDeviceName, ref DEVMODE lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string? lpszDeviceName, IntPtr lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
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
