using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using WiredScreen.Core.Models;

namespace WiredScreen.Display.Smart;

/// <summary>
/// Triển khai chính thức Windows Connecting and Configuring Displays (CCD) API:
/// - Đọc cả màn hình đang hoạt động (Active) lẫn màn hình đã kết nối nhưng chưa mở rộng (Inactive Connected) qua <c>QDC_ALL_PATHS</c>.
/// - Không hardcode DISPLAY1/DISPLAY2/DISPLAY3.
/// - Không suy luận Dummy Plug chỉ từ tên "Generic PnP Monitor".
/// - Mọi thay đổi dùng cờ tạm thời trong phiên (<c>SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_ALLOW_CHANGES</c>, KHÔNG truyền <c>SDC_SAVE_TO_DATABASE</c>).
/// - Không bao giờ vô hiệu hóa hoặc thay đổi màn hình chính (Primary Monitor) hay màn hình vật lý khác.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsDisplayConfigurationBackend : IDisplayConfigurationBackend
{
    private const uint QDC_ALL_PATHS = 0x00000001;
    private const uint QDC_ONLY_ACTIVE_PATHS = 0x00000002;
    private const uint DISPLAYCONFIG_PATH_ACTIVE = 0x00000001;

    private const uint SDC_VALIDATE = 0x00000040;
    private const uint SDC_APPLY = 0x00000080;
    private const uint SDC_USE_SUPPLIED_DISPLAY_CONFIG = 0x00000020;
    private const uint SDC_ALLOW_CHANGES = 0x00000400;

    private const uint DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE = 1;
    private const uint DISPLAYCONFIG_MODE_INFO_TYPE_TARGET = 2;

    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;
    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;
    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_ADAPTER_NAME = 4;
    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_PREFERRED_MODE = 9;

    public IReadOnlyList<ManagedDisplayInfo> QueryAllDisplays()
    {
        var results = new List<ManagedDisplayInfo>();
        var dpiMap = QueryMonitorDpiByGdiName();
        var seenTargetKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (GetDisplayConfigBufferSizes(QDC_ALL_PATHS, out uint pathCount, out uint modeCount) != 0 || pathCount == 0)
        {
            return results;
        }

        var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
        var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
        if (QueryDisplayConfig(QDC_ALL_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0)
        {
            return results;
        }

        // Sắp xếp đường Active trước để ưu tiên đúng path đang chạy của từng target (nhánh inactive trùng target sẽ bị lọc bỏ).
        var orderedPaths = paths
            .Where(p => p.targetInfo.targetAvailable != 0)
            .OrderByDescending(p => (p.flags & DISPLAYCONFIG_PATH_ACTIVE) != 0 ? 1 : 0)
            .ToList();

        foreach (DISPLAYCONFIG_PATH_INFO p in orderedPaths)
        {
            bool isActive = (p.flags & DISPLAYCONFIG_PATH_ACTIVE) != 0;
            long luid = ((long)p.targetInfo.adapterId.HighPart << 32) | p.targetInfo.adapterId.LowPart;
            string dedupeKey = $"{luid:X16}:{p.targetInfo.id}";
            if (!seenTargetKeys.Add(dedupeKey))
            {
                continue;
            }

            (string monitorPath, string friendlyName, ushort edidMfg, ushort edidProd, uint connInst, uint outTech) =
                QueryTargetDeviceInfo(p.targetInfo.adapterId, p.targetInfo.id);
            string adapterPath = QueryAdapterDevicePath(p.targetInfo.adapterId);
            string gdiName = isActive
                ? QuerySourceGdiDeviceName(p.sourceInfo.adapterId, p.sourceInfo.id)
                : string.Empty;

            (int nativeW, int nativeH) = QueryTargetPreferredMode(p.targetInfo.adapterId, p.targetInfo.id);
            string mfgCode = DisplayIdentityService.DecodeEdidManufacturerCode(edidMfg);
            string connectorName = MapConnectorTechnologyName(outTech);
            string? serial = TryExtractSerialFromMonitorPath(monitorPath);
            string instanceId = TryExtractInstanceIdFromMonitorPath(monitorPath);

            int posX = 0, posY = 0, width = 0, height = 0;
            double refreshHz = 60.0;
            bool isPrimary = false;
            var supportedModes = new List<DisplayModeInfo>();

            if (isActive && !string.IsNullOrWhiteSpace(gdiName))
            {
                var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
                if (EnumDisplaySettingsEx(gdiName, -1, ref dm, 0))
                {
                    posX = dm.dmPositionX;
                    posY = dm.dmPositionY;
                    width = dm.dmPelsWidth;
                    height = dm.dmPelsHeight;
                    if (dm.dmDisplayFrequency > 1)
                    {
                        refreshHz = dm.dmDisplayFrequency;
                    }
                }
                else if (p.sourceInfo.modeInfoIdx < modeCount && modes[p.sourceInfo.modeInfoIdx].infoType == DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE)
                {
                    var sm = modes[p.sourceInfo.modeInfoIdx].modeInfo.sourceMode;
                    posX = sm.position.x;
                    posY = sm.position.y;
                    width = (int)sm.width;
                    height = (int)sm.height;
                }

                if (p.targetInfo.refreshRate.Denominator > 0 && p.targetInfo.refreshRate.Numerator > 0)
                {
                    refreshHz = Math.Round((double)p.targetInfo.refreshRate.Numerator / p.targetInfo.refreshRate.Denominator, 2);
                }

                isPrimary = QueryIsPrimaryGdiDevice(gdiName, posX, posY);
                supportedModes = QuerySupportedModesForGdiName(gdiName);
            }
            else if (nativeW > 0 && nativeH > 0)
            {
                supportedModes.Add(new DisplayModeInfo(nativeW, nativeH, 60.0));
            }

            DisplayOrientationKind rotation = p.targetInfo.rotation switch
            {
                2 => DisplayOrientationKind.Portrait,
                3 => DisplayOrientationKind.LandscapeFlipped,
                4 => DisplayOrientationKind.PortraitFlipped,
                _ => (width > 0 && height > 0 ? width >= height : nativeW >= nativeH)
                    ? DisplayOrientationKind.Landscape
                    : DisplayOrientationKind.Portrait
            };

            int dpiScale = !string.IsNullOrWhiteSpace(gdiName) && dpiMap.TryGetValue(gdiName, out int foundDpi)
                ? foundDpi
                : 100;

            bool isVirtual = DisplayTopologySnapshotService.IsGenericVirtualDisplay(monitorPath, adapterPath, friendlyName, outTech);
            string displayLabel = !string.IsNullOrWhiteSpace(friendlyName)
                ? friendlyName
                : (!string.IsNullOrWhiteSpace(mfgCode) ? $"{mfgCode} {edidProd:X4}" : (string.IsNullOrWhiteSpace(gdiName) ? $"Target {p.targetInfo.id}" : gdiName));

            results.Add(new ManagedDisplayInfo(
                FriendlyName: displayLabel,
                GdiDeviceName: gdiName,
                MonitorDevicePath: monitorPath,
                DeviceInstanceId: instanceId,
                AdapterDevicePath: adapterPath,
                AdapterLuid: luid,
                SourceId: p.sourceInfo.id,
                TargetId: p.targetInfo.id,
                OutputTechnology: outTech,
                ConnectorTypeName: connectorName,
                EdidManufacturerId: edidMfg,
                EdidManufacturerCode: mfgCode,
                EdidProductCodeId: edidProd,
                EdidSerial: serial,
                ConnectorInstance: connInst,
                NativeWidth: nativeW,
                NativeHeight: nativeH,
                PositionX: posX,
                PositionY: posY,
                Width: width,
                Height: height,
                RefreshRateHz: refreshHz,
                Rotation: rotation,
                DpiScalePercent: dpiScale,
                ScalingMode: p.targetInfo.scaling,
                IsPrimary: isPrimary,
                IsVirtualDisplay: isVirtual,
                TargetAvailable: p.targetInfo.targetAvailable != 0,
                ConnectionState: isActive ? DisplayConnectionState.Active : DisplayConnectionState.InactiveConnected,
                IsManagedByWiredScreen: false,
                SupportedModes: supportedModes));
        }

        return results
            .OrderBy(d => d.ConnectionState == DisplayConnectionState.Active ? 0 : 1)
            .ThenBy(d => d.IsPrimary ? 0 : 1)
            .ThenBy(d => d.GdiDeviceName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.TargetId)
            .ToList();
    }

    public IReadOnlyList<DisplayModeInfo> QuerySupportedModes(ManagedDisplayInfo display)
    {
        if (!string.IsNullOrWhiteSpace(display.GdiDeviceName))
        {
            var modes = QuerySupportedModesForGdiName(display.GdiDeviceName);
            if (modes.Count > 0)
            {
                return modes;
            }
        }

        if (display.SupportedModes.Count > 0)
        {
            return display.SupportedModes;
        }

        if (display.NativeWidth > 0 && display.NativeHeight > 0)
        {
            return [new DisplayModeInfo(display.NativeWidth, display.NativeHeight, 60.0)];
        }

        return Array.Empty<DisplayModeInfo>();
    }

    public SmartDisplaySnapshot CaptureSnapshot(DisplaySnapshotKind kind, string machineFingerprint)
    {
        IReadOnlyList<ManagedDisplayInfo> all = QueryAllDisplays();
        var entries = all.Select(d => new SmartSnapshotDisplayEntry(
            GdiDeviceName: d.GdiDeviceName,
            MonitorDevicePath: d.MonitorDevicePath,
            AdapterDevicePath: d.AdapterDevicePath,
            FriendlyName: d.FriendlyName,
            EdidManufacturerCode: d.EdidManufacturerCode,
            EdidProductCodeId: d.EdidProductCodeId,
            EdidSerial: d.EdidSerial,
            ConnectorTypeName: d.ConnectorTypeName,
            ConnectorInstance: d.ConnectorInstance,
            AdapterLuid: d.AdapterLuid,
            SourceId: d.SourceId,
            TargetId: d.TargetId,
            IsPrimary: d.IsPrimary,
            IsVirtualDisplay: d.IsVirtualDisplay,
            IsManagedByWiredScreen: d.IsManagedByWiredScreen,
            IsActive: d.ConnectionState == DisplayConnectionState.Active,
            PositionX: d.PositionX,
            PositionY: d.PositionY,
            Width: d.Width,
            Height: d.Height,
            RefreshRateHz: d.RefreshRateHz,
            Rotation: d.Rotation,
            DpiScalePercent: d.DpiScalePercent,
            ScalingMode: d.ScalingMode)).ToList();

        var active = entries.Where(e => e.IsActive).ToList();
        var primary = active.FirstOrDefault(e => e.IsPrimary) ?? active.FirstOrDefault();
        string topologyKind = active.Count <= 1 ? "SINGLE" : "EXTEND";
        string primaryPath = primary?.MonitorDevicePath ?? string.Empty;
        string primaryGdi = primary?.GdiDeviceName ?? string.Empty;

        string checksum = SmartDisplaySnapshot.ComputePayloadSha256(
            SmartSnapshotAndRecoveryService.CurrentSchemaVersion,
            kind,
            machineFingerprint,
            topologyKind,
            primaryPath,
            primaryGdi,
            entries);

        return new SmartDisplaySnapshot(
            SchemaVersion: SmartSnapshotAndRecoveryService.CurrentSchemaVersion,
            Kind: kind,
            MachineFingerprintSha256: machineFingerprint,
            CapturedAtUtc: DateTimeOffset.UtcNow,
            TopologyKind: topologyKind,
            PrimaryMonitorPath: primaryPath,
            PrimaryGdiDeviceName: primaryGdi,
            Displays: entries,
            PayloadSha256: checksum);
    }

    public (bool Passed, int ErrorCode, string Message) ValidateTopologyChange(DisplayTopologyChangeRequest request)
        => ExecuteSetDisplayConfigInternal(request, apply: false, allowChanges: true);

    public (bool Passed, int ErrorCode, string Message) ValidateTopologyChangeStrict(DisplayTopologyChangeRequest request)
        => ExecuteSetDisplayConfigInternal(request, apply: false, allowChanges: false);

    public (bool StrictPassed, int StrictError, bool AllowChangesPassed, int AllowChangesError, string Message)
        ValidateRestartFromInactiveSimulation(DisplayTopologyChangeRequest request)
    {
        // Xây dựng topology giả định "Dummy Plug đang Inactive -> kích hoạt lại đúng mode/vị trí/rotation"
        // bằng cách chỉ gọi SDC_VALIDATE (TUYỆT ĐỐI KHÔNG GỌN SDC_APPLY).
        var (sOk, sErr, sMsg) = ExecuteSetDisplayConfigInternal(request, apply: false, allowChanges: false, forceSimulateFromInactive: true);
        if (sOk)
        {
            return (true, 0, true, 0, $"Strict SDC_VALIDATE (không SDC_ALLOW_CHANGES) PASSED cho mô phỏng Inactive -> Active ({request.TargetWidth}x{request.TargetHeight} @ {request.TargetRefreshRateHz:0.#}Hz tại ({request.TargetPositionX},{request.TargetPositionY})).");
        }

        var (rOk, rErr, rMsg) = ExecuteSetDisplayConfigInternal(request, apply: false, allowChanges: true, forceSimulateFromInactive: true);
        return (false, sErr, rOk, rErr, rOk
            ? $"Strict FAIL (Win32={sErr}); chỉ PASSED khi bật SDC_ALLOW_CHANGES ({rMsg})."
            : $"Cả Strict (Win32={sErr}) và AllowChanges (Win32={rErr}) đều FAIL: {rMsg}");
    }

    public (bool Succeeded, int ErrorCode, string Message) ApplyTopologyChange(DisplayTopologyChangeRequest request)
        => ExecuteSetDisplayConfigInternal(request, apply: true, allowChanges: false);

    public (bool Succeeded, int ErrorCode, string Message) RestoreFromSnapshot(SmartDisplaySnapshot snapshot, string? targetMonitorPathOnly)
    {
        IReadOnlyList<ManagedDisplayInfo> current = QueryAllDisplays();
        if (string.IsNullOrWhiteSpace(targetMonitorPathOnly))
        {
            return (false, 87, "Thiếu định danh màn hình mục tiêu để khôi phục an toàn.");
        }

        SmartSnapshotDisplayEntry? snapTarget = snapshot.Displays.FirstOrDefault(d =>
            string.Equals(d.MonitorDevicePath, targetMonitorPathOnly, StringComparison.OrdinalIgnoreCase));
        ManagedDisplayInfo? currTarget = current.FirstOrDefault(d =>
            string.Equals(d.MonitorDevicePath, targetMonitorPathOnly, StringComparison.OrdinalIgnoreCase));

        if (snapTarget is null || currTarget is null)
        {
            return (false, 1168, "Không tìm thấy đúng màn hình mục tiêu trong snapshot hoặc trên GPU hiện tại.");
        }

        if (currTarget.IsPrimary || snapTarget.IsPrimary)
        {
            return (false, 5, "Chặn an toàn: không được phép khôi phục đè lên màn hình chính (Primary Monitor).");
        }

        var req = new DisplayTopologyChangeRequest(
            TargetDisplay: currTarget,
            EnableTarget: snapTarget.IsActive,
            TargetWidth: snapTarget.Width > 0 ? snapTarget.Width : currTarget.NativeWidth,
            TargetHeight: snapTarget.Height > 0 ? snapTarget.Height : currTarget.NativeHeight,
            TargetRefreshRateHz: snapTarget.RefreshRateHz > 0 ? snapTarget.RefreshRateHz : 60.0,
            TargetPositionX: snapTarget.PositionX,
            TargetPositionY: snapTarget.PositionY,
            CurrentDisplays: current);

        return ApplyTopologyChange(req);
    }

    private (bool Ok, int ErrorCode, string Message) ExecuteSetDisplayConfigInternal(
        DisplayTopologyChangeRequest request,
        bool apply,
        bool allowChanges = false,
        bool forceSimulateFromInactive = false)
    {
        if (request.TargetDisplay.IsPrimary)
        {
            return (false, 5, "CHẶN AN TOÀN: Không được phép thay đổi hoặc tắt Primary Monitor.");
        }

        if (GetDisplayConfigBufferSizes(QDC_ALL_PATHS, out uint allPathCount, out uint allModeCount) != 0 || allPathCount == 0)
        {
            return (false, -1, "GetDisplayConfigBufferSizes(QDC_ALL_PATHS) thất bại.");
        }

        var allPaths = new DISPLAYCONFIG_PATH_INFO[allPathCount];
        var allModes = new DISPLAYCONFIG_MODE_INFO[allModeCount];
        if (QueryDisplayConfig(QDC_ALL_PATHS, ref allPathCount, allPaths, ref allModeCount, allModes, IntPtr.Zero) != 0)
        {
            return (false, -1, "QueryDisplayConfig(QDC_ALL_PATHS) thất bại.");
        }

        var activeList = new List<DISPLAYCONFIG_PATH_INFO>();
        var modeList = new List<DISPLAYCONFIG_MODE_INFO>(allModes);
        var usedSources = new HashSet<(long Luid, uint SourceId)>();

        bool targetAlreadyIncluded = false;
        long targetLuid = request.TargetDisplay.AdapterLuid;

        for (int i = 0; i < allPathCount; i++)
        {
            var p = allPaths[i];
            bool isActive = (p.flags & DISPLAYCONFIG_PATH_ACTIVE) != 0;
            if (!isActive)
            {
                continue;
            }

            long pLuid = ((long)p.targetInfo.adapterId.HighPart << 32) | p.targetInfo.adapterId.LowPart;
            bool isTarget = pLuid == targetLuid && p.targetInfo.id == request.TargetDisplay.TargetId;

            if (isTarget)
            {
                if (!request.EnableTarget || forceSimulateFromInactive)
                {
                    // Tắt riêng Dummy Plug mục tiêu (hoặc giả lập trạng thái đã ngắt trước khi dựng lại path cho Scenario C)
                    // — giữ nguyên 100% đường dẫn màn hình vật lý khác!
                    continue;
                }

                // Cập nhật mode mong muốn cho Dummy Plug đang active
                if (p.sourceInfo.modeInfoIdx < modeList.Count && modeList[(int)p.sourceInfo.modeInfoIdx].infoType == DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE)
                {
                    var m = modeList[(int)p.sourceInfo.modeInfoIdx];
                    m.modeInfo.sourceMode.width = (uint)Math.Max(640, request.TargetWidth);
                    m.modeInfo.sourceMode.height = (uint)Math.Max(480, request.TargetHeight);
                    m.modeInfo.sourceMode.position.x = request.TargetPositionX;
                    m.modeInfo.sourceMode.position.y = request.TargetPositionY;
                    modeList[(int)p.sourceInfo.modeInfoIdx] = m;
                }

                targetAlreadyIncluded = true;
            }

            activeList.Add(p);
            usedSources.Add((((long)p.sourceInfo.adapterId.HighPart << 32) | p.sourceInfo.adapterId.LowPart, p.sourceInfo.id));
        }

        if (request.EnableTarget && !targetAlreadyIncluded)
        {
            // Tìm path đang rảnh của đúng Dummy Plug mục tiêu trên cùng GPU adapter mà không trùng sourceId với màn hình vật lý
            DISPLAYCONFIG_PATH_INFO? candidate = null;
            for (int i = 0; i < allPathCount; i++)
            {
                var p = allPaths[i];
                long pLuid = ((long)p.targetInfo.adapterId.HighPart << 32) | p.targetInfo.adapterId.LowPart;
                long srcLuid = ((long)p.sourceInfo.adapterId.HighPart << 32) | p.sourceInfo.adapterId.LowPart;
                if (pLuid == targetLuid &&
                    p.targetInfo.id == request.TargetDisplay.TargetId &&
                    p.targetInfo.targetAvailable != 0 &&
                    !usedSources.Contains((srcLuid, p.sourceInfo.id)))
                {
                    candidate = p;
                    break;
                }
            }

            if (candidate is null)
            {
                return (false, 1168, "Không tìm thấy nguồn GPU (Source ID) rảnh để kích hoạt Dummy Plug mà không ảnh hưởng màn hình vật lý.");
            }

            var newPath = candidate.Value;
            newPath.flags |= DISPLAYCONFIG_PATH_ACTIVE;

            var newSrcMode = new DISPLAYCONFIG_MODE_INFO
            {
                infoType = DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE,
                id = newPath.sourceInfo.id,
                adapterId = newPath.sourceInfo.adapterId,
                modeInfo = new DISPLAYCONFIG_MODE_INFO_UNION
                {
                    sourceMode = new DISPLAYCONFIG_SOURCE_MODE
                    {
                        width = (uint)Math.Max(640, request.TargetWidth),
                        height = (uint)Math.Max(480, request.TargetHeight),
                        pixelFormat = 4, // DISPLAYCONFIG_PIXELFORMAT_32BPP
                        position = new POINTL { x = request.TargetPositionX, y = request.TargetPositionY }
                    }
                }
            };

            uint newSrcIdx = (uint)modeList.Count;
            modeList.Add(newSrcMode);
            newPath.sourceInfo.modeInfoIdx = newSrcIdx;
            newPath.targetInfo.modeInfoIdx = 0xFFFFFFFFu; // Để Windows chọn timing chuẩn theo EDID của Dummy Plug
            activeList.Add(newPath);
        }

        if (activeList.Count == 0)
        {
            return (false, 87, "CHẶN AN TOÀN: Kết quả topology không còn màn hình hoạt động nào.");
        }

        var pathArr = activeList.ToArray();
        var modeArr = modeList.ToArray();
        uint flags = (apply ? SDC_APPLY : SDC_VALIDATE) | SDC_USE_SUPPLIED_DISPLAY_CONFIG | (allowChanges ? SDC_ALLOW_CHANGES : 0u);
        int rc = SetDisplayConfig((uint)pathArr.Length, pathArr, (uint)modeArr.Length, modeArr, flags);
        string modeLabel = allowChanges ? "SDC_ALLOW_CHANGES" : "STRICT (không SDC_ALLOW_CHANGES)";
        if (rc == 0)
        {
            return (true, 0, apply
                ? $"SetDisplayConfig(SDC_APPLY, {modeLabel}) thành công."
                : $"SetDisplayConfig(SDC_VALIDATE, {modeLabel}) hợp lệ (Passed — chưa thay đổi hệ thống).");
        }

        return (false, rc, apply
            ? $"SetDisplayConfig(SDC_APPLY, {modeLabel}) thất bại với mã lỗi Win32={rc}."
            : $"SetDisplayConfig(SDC_VALIDATE, {modeLabel}) từ chối cấu hình (Win32={rc}).");
    }

    private static string MapConnectorTechnologyName(uint tech) => tech switch
    {
        0 => "VGA (HD15)",
        1 => "S-Video",
        2 => "Composite",
        3 => "Component",
        4 => "DVI",
        5 => "HDMI",
        6 => "LVDS",
        8 => "D-JPN",
        9 => "SDI",
        10 => "DisplayPort",
        11 => "DisplayPort (Embedded)",
        12 => "UDI External",
        13 => "UDI Embedded",
        14 => "SDTV Dongle",
        15 => "Miracast",
        16 => "Indirect Wired",
        17 => "Indirect Virtual",
        _ => $"Other ({tech})"
    };

    private static string? TryExtractSerialFromMonitorPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        // Standard format: \\?\DISPLAY#MFGPROD#instance#...
        var parts = path.Split('#');
        return parts.Length >= 3 && parts[2].Length >= 6 ? parts[2] : null;
    }

    private static string TryExtractInstanceIdFromMonitorPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var parts = path.Split('#');
        return parts.Length >= 3 ? $"{parts[1]}\\{parts[2]}" : path;
    }

    private static List<DisplayModeInfo> QuerySupportedModesForGdiName(string gdiName)
    {
        var seen = new HashSet<(int W, int H, int Hz)>();
        var list = new List<DisplayModeInfo>();

        for (int modeIdx = 0; modeIdx < 512; modeIdx++)
        {
            var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            if (!EnumDisplaySettingsEx(gdiName, modeIdx, ref dm, 0))
            {
                break;
            }

            if (dm.dmPelsWidth < 640 || dm.dmPelsHeight < 480 || dm.dmBitsPerPel < 32 || dm.dmDisplayFrequency < 23)
            {
                continue;
            }

            if (seen.Add((dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency)))
            {
                list.Add(new DisplayModeInfo(dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency));
            }
        }

        return list
            .OrderByDescending(m => m.Width * m.Height)
            .ThenByDescending(m => m.RefreshRateHz)
            .ToList();
    }

    private static (int Width, int Height) QueryTargetPreferredMode(LUID adapterId, uint targetId)
    {
        var req = new DISPLAYCONFIG_TARGET_PREFERRED_MODE
        {
            header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_PREFERRED_MODE,
                size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_PREFERRED_MODE>(),
                adapterId = adapterId,
                id = targetId
            }
        };

        return DisplayConfigGetDeviceInfo(ref req) == 0 && req.width > 0 && req.height > 0
            ? ((int)req.width, (int)req.height)
            : (0, 0);
    }

    private static string QuerySourceGdiDeviceName(LUID adapterId, uint sourceId)
    {
        var req = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
        {
            header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                adapterId = adapterId,
                id = sourceId
            }
        };

        return DisplayConfigGetDeviceInfo(ref req) == 0
            ? (req.viewGdiDeviceName?.Trim('\0', ' ') ?? string.Empty)
            : string.Empty;
    }

    private static (string MonitorPath, string FriendlyName, ushort EdidMfg, ushort EdidProd, uint ConnInst, uint OutTech)
        QueryTargetDeviceInfo(LUID adapterId, uint targetId)
    {
        var req = new DISPLAYCONFIG_TARGET_DEVICE_NAME
        {
            header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                adapterId = adapterId,
                id = targetId
            }
        };

        if (DisplayConfigGetDeviceInfo(ref req) != 0)
        {
            return (string.Empty, string.Empty, 0, 0, 0, 0);
        }

        return (
            req.monitorDevicePath?.Trim('\0', ' ') ?? string.Empty,
            req.monitorFriendlyDeviceName?.Trim('\0', ' ') ?? string.Empty,
            req.edidManufactureId,
            req.edidProductCodeId,
            req.connectorInstance,
            req.outputTechnology);
    }

    private static string QueryAdapterDevicePath(LUID adapterId)
    {
        var req = new DISPLAYCONFIG_ADAPTER_NAME
        {
            header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                type = DISPLAYCONFIG_DEVICE_INFO_GET_ADAPTER_NAME,
                size = (uint)Marshal.SizeOf<DISPLAYCONFIG_ADAPTER_NAME>(),
                adapterId = adapterId,
                id = 0
            }
        };

        return DisplayConfigGetDeviceInfo(ref req) == 0
            ? (req.adapterDevicePath?.Trim('\0', ' ') ?? string.Empty)
            : string.Empty;
    }

    private static bool QueryIsPrimaryGdiDevice(string gdiName, int posX, int posY)
    {
        for (uint devNum = 0; devNum < 16; devNum++)
        {
            var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (!EnumDisplayDevices(null, devNum, ref dd, 0))
            {
                break;
            }

            if (string.Equals(dd.DeviceName?.Trim('\0', ' '), gdiName, StringComparison.OrdinalIgnoreCase))
            {
                return (dd.StateFlags & 0x00000004) != 0;
            }
        }

        return posX == 0 && posY == 0;
    }

    private static Dictionary<string, int> QueryMonitorDpiByGdiName()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        MonitorEnumDelegate cb = (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(hMon, ref mi) && !string.IsNullOrWhiteSpace(mi.szDevice))
            {
                int scale = 100;
                if (GetDpiForMonitor(hMon, 0, out uint dpiX, out _) == 0 && dpiX > 0)
                {
                    scale = (int)Math.Round((dpiX * 100.0) / 96.0);
                }
                map[mi.szDevice.Trim('\0', ' ')] = scale;
            }
            return true;
        };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);
        return map;
    }

    #region Native CCD & GDI Interop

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

    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(
        uint numPathArrayElements,
        [In] DISPLAYCONFIG_PATH_INFO[] pathArray,
        uint numModeInfoArrayElements,
        [In] DISPLAYCONFIG_MODE_INFO[] modeInfoArray,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME req);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME req);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_ADAPTER_NAME req);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_PREFERRED_MODE req);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsEx(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumDelegate lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_RATIONAL { public uint Numerator; public uint Denominator; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTL { public int x; public int y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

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

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_TARGET_PREFERRED_MODE
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint width;
        public uint height;
        private unsafe fixed byte _targetModePadding[48];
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
