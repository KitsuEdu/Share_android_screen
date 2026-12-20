using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WiredScreen.Display.Smart;

/// <summary>
/// Quản lý liên kết định danh DisplayPort Dummy Plug theo nhiều mức độ tin cậy:
/// <c>EXACT MATCH</c>, <c>HIGH CONFIDENCE</c>, <c>AMBIGUOUS</c>, <c>NOT FOUND</c>.
/// Không bao giờ tự chọn bừa khi có 2 màn hình giống nhau hoặc cho phép liên kết màn hình chính.
/// </summary>
public sealed class DisplayIdentityService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _bindingFilePath;

    public string BindingFilePath => _bindingFilePath;

    public DisplayIdentityService(string? bindingFilePath = null)
    {
        _bindingFilePath = string.IsNullOrWhiteSpace(bindingFilePath)
            ? ResolveDefaultBindingPath()
            : bindingFilePath;
    }

    public static string ResolveDefaultBindingPath()
    {
        string localDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WiredScreen",
            "display-profiles");
        string localPath = Path.Combine(localDir, "bound-display.json");

        // One-time safe migration from legacy repo-local path (never overwrites existing LocalAppData binding).
        if (!File.Exists(localPath) && OperatingSystem.IsWindows())
        {
            string? repoRoot = DisplayTopologySnapshotService.TryFindRepoRoot();
            if (!string.IsNullOrWhiteSpace(repoRoot))
            {
                string legacyPath = Path.Combine(repoRoot, ".local", "display-profiles", "bound-display.json");
                if (File.Exists(legacyPath))
                {
                    try
                    {
                        Directory.CreateDirectory(localDir);
                        File.Copy(legacyPath, localPath, overwrite: false);
                    }
                    catch
                    {
                        // Keep legacy path untouched on failure.
                    }
                }
            }
        }

        return localPath;
    }

    public static string DecodeEdidManufacturerCode(ushort edidManufactureId)
    {
        if (edidManufactureId == 0)
        {
            return string.Empty;
        }

        // EDID 1.x encodes 3 uppercase ASCII letters (1..26 -> A..Z) in big-endian 5-bit fields.
        // Windows DISPLAYCONFIG_TARGET_DEVICE_NAME.edidManufactureId stores the bytes in big-endian byte order.
        int swapped = ((edidManufactureId & 0x00FF) << 8) | ((edidManufactureId & 0xFF00) >> 8);
        int c1 = (swapped >> 10) & 0x1F;
        int c2 = (swapped >> 5) & 0x1F;
        int c3 = swapped & 0x1F;
        if (c1 is >= 1 and <= 26 && c2 is >= 1 and <= 26 && c3 is >= 1 and <= 26)
        {
            return $"{(char)('A' + c1 - 1)}{(char)('A' + c2 - 1)}{(char)('A' + c3 - 1)}";
        }

        return $"{edidManufactureId:X4}";
    }

    public static bool CanBindDisplay(ManagedDisplayInfo display, out string errorReason)
    {
        if (display.IsPrimary)
        {
            errorReason = "Không được phép liên kết màn hình chính (Primary Monitor) vào chế độ quản lý tự động Dummy Plug.";
            return false;
        }

        if (display.ConnectionState == DisplayConnectionState.Disconnected)
        {
            errorReason = "Màn hình đã ngắt kết nối khỏi GPU — không thể liên kết.";
            return false;
        }

        errorReason = string.Empty;
        return true;
    }

    public DisplayIdentityBinding CreateAndSaveBinding(ManagedDisplayInfo display, bool userConfirmed)
    {
        if (!userConfirmed)
        {
            throw new InvalidOperationException("Cần người dùng chủ động xác nhận trước khi liên kết màn hình với WiredScreen.");
        }

        if (!CanBindDisplay(display, out string reason))
        {
            throw new InvalidOperationException(reason);
        }

        var binding = new DisplayIdentityBinding(
            DisplayFingerprintSha256: display.ComputeFingerprintSha256(),
            MonitorDevicePath: display.MonitorDevicePath,
            DeviceInstanceId: display.DeviceInstanceId,
            FriendlyName: display.FriendlyName,
            EdidManufacturerCode: display.EdidManufacturerCode,
            EdidProductCodeId: display.EdidProductCodeId,
            EdidSerial: string.IsNullOrWhiteSpace(display.EdidSerial) ? null : display.EdidSerial.Trim(),
            ConnectorTypeName: display.ConnectorTypeName,
            ConnectorInstance: display.ConnectorInstance,
            AdapterDevicePath: display.AdapterDevicePath,
            LastKnownGdiName: display.GdiDeviceName,
            LastKnownWidth: display.Width > 0 ? display.Width : display.NativeWidth,
            LastKnownHeight: display.Height > 0 ? display.Height : display.NativeHeight,
            LastKnownRefreshRateHz: display.RefreshRateHz > 0 ? display.RefreshRateHz : 60.0,
            LastKnownPositionX: display.PositionX,
            LastKnownPositionY: display.PositionY,
            IsVirtualDisplay: display.IsVirtualDisplay,
            UserConfirmed: true,
            BoundAtUtc: DateTimeOffset.UtcNow);

        SaveBindingAtomic(binding);
        return binding;
    }

    public DisplayIdentityBinding? LoadBinding()
    {
        if (!File.Exists(_bindingFilePath))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(_bindingFilePath, Encoding.UTF8);
            var binding = JsonSerializer.Deserialize<DisplayIdentityBinding>(json, JsonOptions);
            return binding is { UserConfirmed: true } ? binding : null;
        }
        catch
        {
            return null;
        }
    }

    public void Unbind()
    {
        if (File.Exists(_bindingFilePath))
        {
            File.Delete(_bindingFilePath);
        }
    }

    private void SaveBindingAtomic(DisplayIdentityBinding binding)
    {
        string? dir = Path.GetDirectoryName(_bindingFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = _bindingFilePath + ".tmp";
        string json = JsonSerializer.Serialize(binding, JsonOptions);
        File.WriteAllText(tempPath, json, Encoding.UTF8);
        File.Move(tempPath, _bindingFilePath, overwrite: true);
    }

    /// <summary>
    /// So khớp một liên kết đã lưu với danh sách toàn bộ màn hình hiện có (bao gồm cả màn hình đang Active lẫn Inactive Connected).
    /// Tuyệt đối không chọn bừa khi có 2 màn hình trùng danh tính.
    /// </summary>
    public static DisplayIdentityMatchResult MatchBoundDisplay(
        DisplayIdentityBinding? binding,
        IReadOnlyList<ManagedDisplayInfo> allDisplays)
    {
        if (binding is null || !binding.UserConfirmed)
        {
            return new DisplayIdentityMatchResult(
                DisplayMatchConfidence.NotFound,
                null,
                Array.Empty<ManagedDisplayInfo>(),
                "Chưa có màn hình Dummy Plug nào được người dùng liên kết với WiredScreen.");
        }

        var connected = allDisplays
            .Where(d => d.ConnectionState is DisplayConnectionState.Active or DisplayConnectionState.InactiveConnected)
            .ToList();

        if (connected.Count == 0)
        {
            return new DisplayIdentityMatchResult(
                DisplayMatchConfidence.NotFound,
                null,
                Array.Empty<ManagedDisplayInfo>(),
                "Không phát hiện màn hình nào đang kết nối.");
        }

        // An toàn ưu tiên: Nếu có >= 2 màn hình đang trùng chính xác MonitorDevicePath thì LUÔN đánh dấu Ambiguous (không tự chọn bừa).
        if (!string.IsNullOrWhiteSpace(binding.MonitorDevicePath))
        {
            var dupPathCheck = connected
                .Where(d => !string.IsNullOrWhiteSpace(d.MonitorDevicePath) &&
                            string.Equals(d.MonitorDevicePath, binding.MonitorDevicePath, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (dupPathCheck.Count > 1)
            {
                return new DisplayIdentityMatchResult(
                    DisplayMatchConfidence.Ambiguous,
                    null,
                    dupPathCheck,
                    $"Phát hiện {dupPathCheck.Count} màn hình trùng lặp cùng đường dẫn thiết bị — không tự động chọn.");
            }
        }

        // Bậc 1: Exact fingerprint match
        var exactFp = connected
            .Where(d => string.Equals(d.ComputeFingerprintSha256(), binding.DisplayFingerprintSha256, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (exactFp.Count == 1)
        {
            ManagedDisplayInfo hit = exactFp[0];
            if (hit.IsPrimary)
            {
                return new DisplayIdentityMatchResult(
                    DisplayMatchConfidence.Ambiguous,
                    null,
                    exactFp,
                    $"Màn hình khớp danh tính '{hit.FriendlyName}' hiện đang là Primary Monitor. Đã khóa thao tác tự động để bảo vệ hệ thống.");
            }

            return new DisplayIdentityMatchResult(
                DisplayMatchConfidence.ExactMatch,
                hit,
                exactFp,
                $"Khớp chính xác 100% danh tính màn hình '{hit.FriendlyName}' ({hit.ConnectorTypeName}, {hit.StateLabelVi}).");
        }

        if (exactFp.Count > 1)
        {
            return new DisplayIdentityMatchResult(
                DisplayMatchConfidence.Ambiguous,
                null,
                exactFp,
                $"Phát hiện {exactFp.Count} màn hình có cùng mã định danh giống hệt nhau. Cần người dùng chọn và xác nhận lại thủ công.");
        }

        // Bậc 2: Exact MonitorDevicePath match
        if (!string.IsNullOrWhiteSpace(binding.MonitorDevicePath))
        {
            var exactPath = connected
                .Where(d => !string.IsNullOrWhiteSpace(d.MonitorDevicePath) &&
                            string.Equals(d.MonitorDevicePath, binding.MonitorDevicePath, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (exactPath.Count == 1)
            {
                ManagedDisplayInfo hit = exactPath[0];
                if (hit.IsPrimary)
                {
                    return new DisplayIdentityMatchResult(
                        DisplayMatchConfidence.Ambiguous,
                        null,
                        exactPath,
                        $"Màn hình khớp đường dẫn '{hit.FriendlyName}' hiện là Primary Monitor — không được tự động điều khiển.");
                }

                return new DisplayIdentityMatchResult(
                    DisplayMatchConfidence.ExactMatch,
                    hit,
                    exactPath,
                    $"Khớp chính xác đường dẫn thiết bị '{hit.FriendlyName}' ({hit.StateLabelVi}).");
            }

            if (exactPath.Count > 1)
            {
                return new DisplayIdentityMatchResult(
                    DisplayMatchConfidence.Ambiguous,
                    null,
                    exactPath,
                    $"Phát hiện {exactPath.Count} đường dẫn màn hình trùng lặp — cần xác nhận lại.");
            }
        }

        // Bậc 3: Chuyển cổng GPU (cùng EDID manufacturer + product + serial thật)
        bool hasEdidModel = !string.IsNullOrWhiteSpace(binding.EdidManufacturerCode) && binding.EdidProductCodeId != 0;
        if (hasEdidModel && !string.IsNullOrWhiteSpace(binding.EdidSerial))
        {
            var serialMatches = connected
                .Where(d => !d.IsPrimary &&
                            string.Equals(d.EdidManufacturerCode, binding.EdidManufacturerCode, StringComparison.OrdinalIgnoreCase) &&
                            d.EdidProductCodeId == binding.EdidProductCodeId &&
                            string.Equals(d.EdidSerial, binding.EdidSerial, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (serialMatches.Count == 1)
            {
                ManagedDisplayInfo hit = serialMatches[0];
                return new DisplayIdentityMatchResult(
                    DisplayMatchConfidence.HighConfidence,
                    hit,
                    serialMatches,
                    $"Khớp độ tin cậy cao qua EDID + Serial (có thể đã đổi cổng sang {hit.ConnectorTypeName}).");
            }

            if (serialMatches.Count > 1)
            {
                return new DisplayIdentityMatchResult(
                    DisplayMatchConfidence.Ambiguous,
                    null,
                    serialMatches,
                    $"Phát hiện {serialMatches.Count} màn hình trùng EDID/Serial — không tự chọn.");
            }
        }

        // Bậc 4: Chuyển cổng GPU không có EDID serial (chỉ cho phép HighConfidence nếu DUY NHẤT 1 màn hình không phải primary trùng EDID mfg+product)
        if (hasEdidModel)
        {
            var edidMatches = connected
                .Where(d => !d.IsPrimary &&
                            string.Equals(d.EdidManufacturerCode, binding.EdidManufacturerCode, StringComparison.OrdinalIgnoreCase) &&
                            d.EdidProductCodeId == binding.EdidProductCodeId)
                .ToList();

            if (edidMatches.Count == 1)
            {
                ManagedDisplayInfo hit = edidMatches[0];
                return new DisplayIdentityMatchResult(
                    DisplayMatchConfidence.HighConfidence,
                    hit,
                    edidMatches,
                    $"Khớp độ tin cậy cao qua EDID {hit.EdidManufacturerCode}-{hit.EdidProductCodeId:X4} duy nhất trên hệ thống (có thể đã đổi cổng GPU sang {hit.ConnectorTypeName}).");
            }

            if (edidMatches.Count > 1)
            {
                return new DisplayIdentityMatchResult(
                    DisplayMatchConfidence.Ambiguous,
                    null,
                    edidMatches,
                    $"Phát hiện {edidMatches.Count} màn hình có cùng EDID {binding.EdidManufacturerCode}-{binding.EdidProductCodeId:X4} (thiếu Serial phân biệt). Đã khóa tự động — vui lòng xác nhận lại.");
            }
        }

        return new DisplayIdentityMatchResult(
            DisplayMatchConfidence.NotFound,
            null,
            Array.Empty<ManagedDisplayInfo>(),
            $"Không tìm thấy màn hình đã liên kết '{binding.FriendlyName}' (có thể Dummy Plug đã được rút ra).");
    }

    public static bool HasSufficientIdentity(ManagedDisplayInfo display)
    {
        bool hasPath = !string.IsNullOrWhiteSpace(display.MonitorDevicePath);
        bool hasEdid = !string.IsNullOrWhiteSpace(display.EdidManufacturerCode) && display.EdidProductCodeId != 0;
        return hasPath || hasEdid;
    }

    public static string ComputeShortFingerprint(string fullSha256) =>
        string.IsNullOrWhiteSpace(fullSha256) ? "N/A" : fullSha256[..Math.Min(10, fullSha256.Length)];
}

/// <summary>
/// Tính toán vị trí đặt Dummy Plug không chồng lấn với bất kỳ màn hình vật lý hiện có nào
/// và luôn có cạnh tiếp giáp với màn hình tham chiếu (hỗ trợ đầy đủ tọa độ âm).
/// </summary>
public static class DisplayPositionCalculator
{
    public static (int X, int Y) ComputeTargetPosition(
        DisplayPositionPreset preset,
        int targetWidth,
        int targetHeight,
        ManagedDisplayInfo referenceDisplay,
        IReadOnlyList<ManagedDisplayInfo> existingOtherActiveDisplays,
        int? rememberedX = null,
        int? rememberedY = null)
    {
        int refX = referenceDisplay.PositionX;
        int refY = referenceDisplay.PositionY;
        int refW = Math.Max(1, referenceDisplay.Width);
        int refH = Math.Max(1, referenceDisplay.Height);

        int candX, candY;
        switch (preset)
        {
            case DisplayPositionPreset.RememberCurrent when rememberedX.HasValue && rememberedY.HasValue:
                candX = rememberedX.Value;
                candY = rememberedY.Value;
                break;

            case DisplayPositionPreset.LeftOfReference:
                candX = refX - targetWidth;
                candY = refY;
                break;

            case DisplayPositionPreset.AboveReference:
                candX = refX;
                candY = refY - targetHeight;
                break;

            case DisplayPositionPreset.CenteredAboveReference:
                candX = refX + ((refW - targetWidth) / 2);
                candY = refY - targetHeight;
                break;

            case DisplayPositionPreset.BelowReference:
                candX = refX;
                candY = refY + refH;
                break;

            case DisplayPositionPreset.CenteredBelowReference:
                candX = refX + ((refW - targetWidth) / 2);
                candY = refY + refH;
                break;

            case DisplayPositionPreset.RightOfReference:
            default:
                candX = refX + refW;
                candY = refY;
                break;
        }

        // Kiểm tra không chồng lấn lên màn hình vật lý khác
        if (!OverlapsAny(candX, candY, targetWidth, targetHeight, existingOtherActiveDisplays))
        {
            return (candX, candY);
        }

        // Thử lần lượt các vị trí tiếp giáp an toàn quanh toàn bộ bounding box của màn hình vật lý
        int minX = existingOtherActiveDisplays.Count > 0 ? existingOtherActiveDisplays.Min(d => d.PositionX) : refX;
        int maxX = existingOtherActiveDisplays.Count > 0 ? existingOtherActiveDisplays.Max(d => d.PositionX + d.Width) : refX + refW;
        int minY = existingOtherActiveDisplays.Count > 0 ? existingOtherActiveDisplays.Min(d => d.PositionY) : refY;
        int maxY = existingOtherActiveDisplays.Count > 0 ? existingOtherActiveDisplays.Max(d => d.PositionY + d.Height) : refY + refH;

        (int X, int Y)[] fallbacks =
        [
            (refX + ((refW - targetWidth) / 2), maxY),
            (maxX, refY),
            (minX - targetWidth, refY),
            (refX + ((refW - targetWidth) / 2), minY - targetHeight)
        ];

        foreach (var fb in fallbacks)
        {
            if (!OverlapsAny(fb.X, fb.Y, targetWidth, targetHeight, existingOtherActiveDisplays))
            {
                return fb;
            }
        }

        return (maxX, refY);
    }

    public static bool OverlapsAny(
        int x,
        int y,
        int w,
        int h,
        IReadOnlyList<ManagedDisplayInfo> others)
    {
        int r = x + w;
        int b = y + h;
        foreach (ManagedDisplayInfo o in others)
        {
            if (o.ConnectionState != DisplayConnectionState.Active || o.Width <= 0 || o.Height <= 0)
            {
                continue;
            }

            int oR = o.PositionX + o.Width;
            int oB = o.PositionY + o.Height;
            bool overlaps = x < oR && r > o.PositionX && y < oB && b > o.PositionY;
            if (overlaps)
            {
                return true;
            }
        }

        return false;
    }

    public static bool TouchesEdge(
        int x,
        int y,
        int w,
        int h,
        IReadOnlyList<ManagedDisplayInfo> others)
    {
        int r = x + w;
        int b = y + h;
        foreach (ManagedDisplayInfo o in others)
        {
            if (o.ConnectionState != DisplayConnectionState.Active || o.Width <= 0 || o.Height <= 0)
            {
                continue;
            }

            int oR = o.PositionX + o.Width;
            int oB = o.PositionY + o.Height;

            bool touchVertical = (r == o.PositionX || x == oR) && (y < oB && b > o.PositionY);
            bool touchHorizontal = (b == o.PositionY || y == oB) && (x < oR && r > o.PositionX);
            if (touchVertical || touchHorizontal)
            {
                return true;
            }
        }

        return false;
    }
}
