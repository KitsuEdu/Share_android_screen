using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WiredScreen.Core.Models;

namespace WiredScreen.Display.Smart;

/// <summary>
/// Lưu trữ hồ sơ cấu hình riêng cho từng máy tính bảng Android (Tab S9 FE, Tab A9, hoặc nhiều máy cùng model).
/// - Phân biệt 2 tablet cùng model bằng SHA-256 rút gọn của serial (không lưu serial thô trong cấu hình).
/// - Ghi file atomic (`.tmp` -> `Move overwrite`).
/// - Không bao giờ ghi đè hồ sơ đã được người dùng tùy chỉnh.
/// - Không tự nâng quyền điều khiển (`IsHostInputAllowed`) từ profile.
/// </summary>
public sealed class DeviceProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _profilesFilePath;
    private readonly Dictionary<string, TabletProfile> _profiles = new(StringComparer.OrdinalIgnoreCase);

    public string ProfilesFilePath => _profilesFilePath;

    public DeviceProfileStore(string? profilesFilePath = null)
    {
        _profilesFilePath = string.IsNullOrWhiteSpace(profilesFilePath)
            ? ResolveDefaultProfilesPath()
            : profilesFilePath;
        LoadFromDisk();
    }

    public static string ResolveDefaultProfilesPath()
    {
        string localDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WiredScreen",
            "display-profiles");
        string localPath = Path.Combine(localDir, "tablet-profiles.json");

        // One-time safe migration from legacy repo-local path (never overwrites existing LocalAppData profiles).
        if (!File.Exists(localPath) && OperatingSystem.IsWindows())
        {
            string? repoRoot = DisplayTopologySnapshotService.TryFindRepoRoot();
            if (!string.IsNullOrWhiteSpace(repoRoot))
            {
                string legacyPath = Path.Combine(repoRoot, ".local", "display-profiles", "tablet-profiles.json");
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

    public static string BuildDeviceProfileId(string model, string? serial)
    {
        string cleanModel = string.IsNullOrWhiteSpace(model) ? "ANDROID_TABLET" : model.Trim().ToUpperInvariant().Replace(' ', '_');
        if (string.IsNullOrWhiteSpace(serial))
        {
            return cleanModel;
        }

        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"WiredScreen.Tab.{serial.Trim()}"))).ToLowerInvariant()[..8];
        return $"{cleanModel}_{hash}";
    }

    public IReadOnlyList<TabletProfile> GetAllProfiles() =>
        _profiles.Values.OrderBy(p => p.CustomName, StringComparer.OrdinalIgnoreCase).ToList();

    public TabletProfile GetOrCreateProfile(
        string model,
        string? serial,
        int nativeWidth,
        int nativeHeight,
        double nativeRefreshRateHz)
    {
        string id = BuildDeviceProfileId(model, serial);
        if (_profiles.TryGetValue(id, out TabletProfile? existing))
        {
            // Nếu thiết bị đã tồn tại và có độ phân giải vật lý mới từ Android, cập nhật riêng thông số phần cứng native (không đụng cấu hình tùy chỉnh của người dùng!)
            if (existing.NativeWidth != nativeWidth || existing.NativeHeight != nativeHeight || Math.Abs(existing.NativeRefreshRateHz - nativeRefreshRateHz) > 0.5)
            {
                existing = existing with
                {
                    NativeWidth = nativeWidth > 0 ? nativeWidth : existing.NativeWidth,
                    NativeHeight = nativeHeight > 0 ? nativeHeight : existing.NativeHeight,
                    NativeRefreshRateHz = nativeRefreshRateHz > 0 ? nativeRefreshRateHz : existing.NativeRefreshRateHz
                };
                _profiles[id] = existing;
                SaveToDiskAtomic();
            }

            return existing;
        }

        TabletProfile created = CreateDefaultTemplate(id, model, nativeWidth, nativeHeight, nativeRefreshRateHz);
        _profiles[id] = created;
        SaveToDiskAtomic();
        return created;
    }

    public void SaveCustomizedProfile(TabletProfile profile)
    {
        TabletProfile updated = profile with
        {
            IsUserCustomized = true,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        _profiles[updated.DeviceProfileId] = updated;
        SaveToDiskAtomic();
    }

    public static TabletProfile CreateDefaultTemplate(
        string profileId,
        string model,
        int nativeWidth,
        int nativeHeight,
        double nativeRefreshRateHz)
    {
        string norm = (model ?? string.Empty).Trim();
        bool isTabS9Fe = norm.Contains("SM-X510", StringComparison.OrdinalIgnoreCase) ||
                         norm.Contains("SM_X510", StringComparison.OrdinalIgnoreCase) ||
                         norm.Contains("SM-X516", StringComparison.OrdinalIgnoreCase) ||
                         norm.Contains("SM_X516", StringComparison.OrdinalIgnoreCase) ||
                         norm.Contains("Tab S9 FE", StringComparison.OrdinalIgnoreCase);

        bool isTabA9 = norm.Contains("SM-X110", StringComparison.OrdinalIgnoreCase) ||
                       norm.Contains("SM_X110", StringComparison.OrdinalIgnoreCase) ||
                       norm.Contains("SM-X115", StringComparison.OrdinalIgnoreCase) ||
                       norm.Contains("SM_X115", StringComparison.OrdinalIgnoreCase) ||
                       norm.Contains("Tab A9", StringComparison.OrdinalIgnoreCase);

        if (isTabS9Fe)
        {
            return new TabletProfile(
                DeviceProfileId: profileId,
                CustomName: "Samsung Galaxy Tab S9 FE",
                Model: norm,
                NativeWidth: nativeWidth > 0 ? nativeWidth : 2304,
                NativeHeight: nativeHeight > 0 ? nativeHeight : 1440,
                NativeRefreshRateHz: nativeRefreshRateHz > 0 ? nativeRefreshRateHz : 90.0,
                LinkedDisplayFingerprint: null,
                Display: new DisplayProfile(
                    PreferredWindowsWidth: 1920,
                    PreferredWindowsHeight: 1200,
                    PreferredRefreshRateHz: 60.0,
                    PreferredPosition: DisplayPositionPreset.CenteredBelowReference),
                Streaming: new StreamingProfile(
                    StreamWidth: 1920,
                    StreamHeight: 1200,
                    Fps: 60,
                    BitrateBps: 20_000_000,
                    AdaptiveFps: true,
                    CursorMode: CursorTransportMode.Auto,
                    ImageQualityMode: ResolutionSelectionMode.NativeTablet,
                    SharpnessLevel: VideoSharpnessLevel.Off),
                Input: new InputProfile(RemoteInputMode.ViewOnly),
                Lifecycle: new DisplayLifecyclePolicy(
                    AutoManageDisplay: false,
                    StopPolicy: DisplayStopPolicy.RestorePreSession,
                    DisconnectGracePeriodSeconds: 15,
                    DisablePolicyConfirmedByUser: false),
                IsUserCustomized: false,
                UpdatedAtUtc: DateTimeOffset.UtcNow);
        }

        if (isTabA9)
        {
            return new TabletProfile(
                DeviceProfileId: profileId,
                CustomName: "Samsung Galaxy Tab A9",
                Model: norm,
                NativeWidth: nativeWidth > 0 ? nativeWidth : 1340,
                NativeHeight: nativeHeight > 0 ? nativeHeight : 800,
                NativeRefreshRateHz: nativeRefreshRateHz > 0 ? nativeRefreshRateHz : 60.0,
                LinkedDisplayFingerprint: null,
                Display: new DisplayProfile(
                    PreferredWindowsWidth: 1340,
                    PreferredWindowsHeight: 800,
                    PreferredRefreshRateHz: 60.0,
                    PreferredPosition: DisplayPositionPreset.CenteredBelowReference),
                Streaming: new StreamingProfile(
                    StreamWidth: 1340,
                    StreamHeight: 800,
                    Fps: 60,
                    BitrateBps: 15_000_000,
                    AdaptiveFps: true,
                    CursorMode: CursorTransportMode.Auto,
                    ImageQualityMode: ResolutionSelectionMode.NativeTablet,
                    SharpnessLevel: VideoSharpnessLevel.Off),
                Input: new InputProfile(RemoteInputMode.ViewOnly),
                Lifecycle: new DisplayLifecyclePolicy(
                    AutoManageDisplay: false,
                    StopPolicy: DisplayStopPolicy.RestorePreSession,
                    DisconnectGracePeriodSeconds: 15,
                    DisablePolicyConfirmedByUser: false),
                IsUserCustomized: false,
                UpdatedAtUtc: DateTimeOffset.UtcNow);
        }

        int landW = Math.Max(nativeWidth, nativeHeight);
        int landH = Math.Min(nativeWidth, nativeHeight);
        if (landW <= 0 || landH <= 0)
        {
            landW = 1920;
            landH = 1080;
        }

        return new TabletProfile(
            DeviceProfileId: profileId,
            CustomName: string.IsNullOrWhiteSpace(norm) ? "Android Tablet" : norm,
            Model: norm,
            NativeWidth: landW,
            NativeHeight: landH,
            NativeRefreshRateHz: nativeRefreshRateHz > 0 ? nativeRefreshRateHz : 60.0,
            LinkedDisplayFingerprint: null,
            Display: new DisplayProfile(
                PreferredWindowsWidth: landW,
                PreferredWindowsHeight: landH,
                PreferredRefreshRateHz: 60.0,
                PreferredPosition: DisplayPositionPreset.RightOfReference),
            Streaming: new StreamingProfile(
                StreamWidth: landW,
                StreamHeight: landH,
                Fps: 60,
                BitrateBps: 15_000_000,
                AdaptiveFps: true,
                CursorMode: CursorTransportMode.Auto,
                ImageQualityMode: ResolutionSelectionMode.NativeTablet,
                SharpnessLevel: VideoSharpnessLevel.Off),
            Input: new InputProfile(RemoteInputMode.ViewOnly),
            Lifecycle: new DisplayLifecyclePolicy(
                AutoManageDisplay: false,
                StopPolicy: DisplayStopPolicy.RestorePreSession,
                DisconnectGracePeriodSeconds: 15,
                DisablePolicyConfirmedByUser: false),
            IsUserCustomized: false,
            UpdatedAtUtc: DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Chọn chế độ Windows gần nhất khi Dummy Plug không hỗ trợ chính xác độ phân giải / tần số quét mong muốn.
    /// Ưu tiên tỷ lệ khung hình gần nhất và độ phân giải gần nhất; tuyệt đối không tự bịa custom resolution.
    /// </summary>
    public static DisplayModeFallbackResult SelectBestSupportedMode(
        int preferredWidth,
        int preferredHeight,
        double preferredRefreshHz,
        IReadOnlyList<DisplayModeInfo> supportedModes)
    {
        if (supportedModes.Count == 0)
        {
            var fallback = new DisplayModeInfo(preferredWidth > 0 ? preferredWidth : 1280, preferredHeight > 0 ? preferredHeight : 800, 60.0);
            return new DisplayModeFallbackResult(fallback, IsExactMatch: false, "Không đọc được danh sách mode từ màn hình — giữ thông số mặc định.");
        }

        DisplayModeInfo? exact = supportedModes.FirstOrDefault(m =>
            m.Width == preferredWidth &&
            m.Height == preferredHeight &&
            Math.Abs(m.RefreshRateHz - preferredRefreshHz) <= 1.5);

        if (exact is not null)
        {
            return new DisplayModeFallbackResult(exact, IsExactMatch: true, $"Hỗ trợ chính xác {exact.DisplayText}.");
        }

        DisplayModeInfo? sameResDifferentHz = supportedModes
            .Where(m => m.Width == preferredWidth && m.Height == preferredHeight)
            .OrderBy(m => Math.Abs(m.RefreshRateHz - preferredRefreshHz))
            .FirstOrDefault();

        if (sameResDifferentHz is not null)
        {
            return new DisplayModeFallbackResult(
                sameResDifferentHz,
                IsExactMatch: false,
                $"Không hỗ trợ {preferredWidth}x{preferredHeight} @ {preferredRefreshHz:0.#}Hz -> đề xuất gần nhất {sameResDifferentHz.DisplayText}.");
        }

        double prefAspect = preferredHeight > 0 ? (double)preferredWidth / preferredHeight : 1.6;
        double prefPixels = Math.Max(1, preferredWidth * preferredHeight);

        DisplayModeInfo best = supportedModes
            .OrderBy(m =>
            {
                double aspect = m.Height > 0 ? (double)m.Width / m.Height : 1.6;
                return Math.Abs(aspect - prefAspect);
            })
            .ThenBy(m => Math.Abs(Math.Log((m.Width * m.Height) / prefPixels)))
            .ThenBy(m => Math.Abs(m.RefreshRateHz - preferredRefreshHz))
            .First();

        return new DisplayModeFallbackResult(
            best,
            IsExactMatch: false,
            $"Dummy Plug không hỗ trợ {preferredWidth}x{preferredHeight} @ {preferredRefreshHz:0.#}Hz -> đề xuất tỷ lệ gần nhất {best.DisplayText}.");
    }

    private void LoadFromDisk()
    {
        _profiles.Clear();
        if (!File.Exists(_profilesFilePath))
        {
            return;
        }

        try
        {
            string json = File.ReadAllText(_profilesFilePath, Encoding.UTF8);
            var list = JsonSerializer.Deserialize<List<TabletProfile>>(json, JsonOptions);
            if (list is null) return;
            foreach (var p in list)
            {
                if (!string.IsNullOrWhiteSpace(p.DeviceProfileId))
                {
                    _profiles[p.DeviceProfileId] = p;
                }
            }
        }
        catch
        {
            // Bỏ qua file hỏng, không làm crash ứng dụng
        }
    }

    private void SaveToDiskAtomic()
    {
        string? dir = Path.GetDirectoryName(_profilesFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = _profilesFilePath + ".tmp";
        string json = JsonSerializer.Serialize(_profiles.Values.ToList(), JsonOptions);
        File.WriteAllText(tempPath, json, Encoding.UTF8);
        File.Move(tempPath, _profilesFilePath, overwrite: true);
    }
}
