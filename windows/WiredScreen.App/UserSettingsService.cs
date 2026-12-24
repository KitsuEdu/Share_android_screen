using System.IO;
using System.Text.Json;
using WiredScreen.Core.Models;
using WiredScreen.Display.Smart;

namespace WiredScreen.App;

public enum ImageQualityPreset
{
    Economy,
    Balanced,
    Sharp,
    Custom
}

public sealed class TabletUserPreferences
{
    public bool SetupCompleted { get; set; }
    public int RecommendationVersion { get; set; }
    public bool ManualOverride { get; set; }
    public TabletPreset? RecommendedPreset { get; set; }
    public ViewModels.DisplayMethod? PreferredDisplayMethod { get; set; }
    public string ProfileId { get; set; } = "AUTO_NATIVE";
    public ResolutionSelectionMode ResolutionMode { get; set; } = ResolutionSelectionMode.NativeTablet;
    public int CustomWidth { get; set; }
    public int CustomHeight { get; set; }
    public int VirtualWidth { get; set; }
    public int VirtualHeight { get; set; }
    public int? VirtualRefreshHz { get; set; }
    public int Fps { get; set; } = 60;
    public int BitrateBps { get; set; } = 20_000_000;
    public ImageQualityPreset QualityPreset { get; set; } = ImageQualityPreset.Balanced;
    public VideoScalingAlgorithm ScalingAlgorithm { get; set; } = VideoScalingAlgorithm.AutoAdaptive;
    public bool SharpeningEnabled { get; set; }
    public VideoSharpnessLevel SharpnessLevel { get; set; } = VideoSharpnessLevel.Low;
    public bool AdaptiveFps { get; set; } = true;
    public CursorTransportMode CursorMode { get; set; } = CursorTransportMode.Auto;
    public RemoteInputMode PreferredInputMode { get; set; } = RemoteInputMode.DirectTouch;
}

public sealed class TrustedDeviceEntry
{
    public string DeviceHash { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public DateTimeOffset LastConnectedUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class AppUserSettings
{
    public int SchemaVersion { get; set; } = 4;
    public bool OnboardingCompleted { get; set; }
    public AppThemePreference Theme { get; set; } = AppThemePreference.System;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }

    // Task 10 / 10.2 Smart Automation & System Tray preferences
    public bool LaunchAtStartup { get; set; }
    public bool StartMinimized { get; set; } = true;
    public bool MinimizeToTrayOnClose { get; set; }
    public bool NotificationsEnabled { get; set; } = true;
    public bool AutoPresentOnUsb { get; set; }
    // Legacy v2 fields kept only for safe one-time migration into AutoPresentOnUsb.
    public bool AutoConnectUsb { get; set; }
    public bool AutoLaunchAndroidClient { get; set; }
    public bool AutoStartStreaming { get; set; }
    public int ReconnectGracePeriodSeconds { get; set; } = 15;
    public List<TrustedDeviceEntry> TrustedDevices { get; set; } = [];

    // PC-scoped display & encoder preferences
    public bool AutoManageDisplay { get; set; }
    public ViewModels.DisplayMethod DisplayMethod { get; set; } = ViewModels.DisplayMethod.DummyPlugExtend;
    public bool AutoManageVirtualDisplay { get; set; }
    public bool VirtualAutoEnableOnStream { get; set; } = true;
    public bool VirtualAutoDisableOnStop { get; set; } = true;
    public bool VirtualAutoDisableOnUsbLost { get; set; } = true;
    public bool VirtualAutoCleanupOnExit { get; set; } = true;
    public bool VirtualCheckStaleOnStartup { get; set; } = true;
    public bool VirtualAutoRecoverOnWindowsLogin { get; set; }
    public VirtualDisplayStopPolicy? VirtualDisplayStopPolicy { get; set; }
    public int PreferredVirtualRefreshHz { get; set; }
    public ViewModels.VirtualDisplayObservation? LastKnownVirtualDisplay { get; set; }
    public VirtualDisplayBinding? LastVirtualModesBinding { get; set; }
    public List<DisplayModeInfo> LastVirtualModes { get; set; } = [];
    public DisplayStopPolicy StopPolicy { get; set; } = DisplayStopPolicy.RestorePreSession;
    public DisplayPositionPreset PositionPreset { get; set; } = DisplayPositionPreset.RememberCurrent;
    public string PreferredEncoderId { get; set; } = "AUTO";
    public string LastSelectedDisplayId { get; set; } = string.Empty;

    // Default / fallback tablet preferences before a device connects + per-device overrides
    public TabletUserPreferences DefaultTablet { get; set; } = new();
    public Dictionary<string, TabletUserPreferences> TabletProfiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Unified persistent settings store under %LOCALAPPDATA%\WiredScreen\settings.json
/// (independent of working directory, Debug/Release folder, or shortcuts).
/// Supports schema versioning, atomic write + backup, safe defaults, migration from legacy
/// .local/ui-settings.json, debounced auto-save, and synchronous flush on app exit.
/// </summary>
public sealed class UserSettingsService : IDisposable
{
    private const int DebounceMs = 350;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly object _gate = new();
    private readonly string _settingsPath;
    private readonly string _backupPath;
    private readonly System.Threading.Timer _debounceTimer;
    private AppUserSettings _current;
    private bool _dirty;
    private long _version;
    private long _savedVersion;
    private bool _disposed;

    public string SettingsFilePath => _settingsPath;
    public AppUserSettings Current
    {
        get { lock (_gate) return _current; }
    }

    public UserSettingsService(string? customSettingsPath = null)
    {
        _settingsPath = !string.IsNullOrWhiteSpace(customSettingsPath)
            ? customSettingsPath
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), WiredScreen.Core.Services.AppDataPaths.DirectoryName, "settings.json");
        _backupPath = _settingsPath + ".bak";
        _debounceTimer = new System.Threading.Timer(_ => FlushPending(), null, Timeout.Infinite, Timeout.Infinite);
        _current = LoadOrMigrate();
    }

    public TabletUserPreferences GetOrCreateTabletPreferences(string? deviceKey)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(deviceKey))
                return _current.DefaultTablet;

            if (!_current.TabletProfiles.TryGetValue(deviceKey, out var prefs))
            {
                prefs = CloneTablet(_current.DefaultTablet);
                _current.TabletProfiles[deviceKey] = prefs;
            }
            return prefs;
        }
    }

    public void Update(Action<AppUserSettings> mutator, bool immediate = false)
    {
        lock (_gate)
        {
            if (_disposed) return;
            mutator(_current);
            _dirty = true;
            _version++;
            if (immediate)
            {
                _debounceTimer.Change(Timeout.Infinite, Timeout.Infinite);
            }
            else
            {
                _debounceTimer.Change(DebounceMs, Timeout.Infinite);
                return;
            }
        }
        FlushPending();
    }

    public void FlushPending()
    {
        string json;
        long versionToSave;
        lock (_gate)
        {
            if (!_dirty || _version == _savedVersion) return;
            versionToSave = _version;
            json = JsonSerializer.Serialize(_current, JsonOptions);
        }

        try
        {
            string? dir = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

            string tmp = _settingsPath + ".tmp";
            File.WriteAllText(tmp, json);

            lock (_gate)
            {
                // Ensure an older async save never overwrites a newer save.
                if (versionToSave < _savedVersion)
                {
                    try { File.Delete(tmp); } catch { }
                    return;
                }
                if (File.Exists(_settingsPath))
                {
                    try { File.Copy(_settingsPath, _backupPath, overwrite: true); } catch { }
                }
                File.Move(tmp, _settingsPath, overwrite: true);
                _savedVersion = versionToSave;
                if (_savedVersion == _version) _dirty = false;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private AppUserSettings LoadOrMigrate()
    {
        var loaded = TryDeserializeFile(_settingsPath) ?? TryDeserializeFile(_backupPath);
        if (loaded is not null)
        {
            Sanitize(loaded);
            return loaded;
        }

        return new AppUserSettings();
    }

    private static AppUserSettings? TryDeserializeFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<AppUserSettings>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static void Sanitize(AppUserSettings s)
    {
        if (s.SchemaVersion < 3)
        {
            // Safe migration: only enable unified AutoPresentOnUsb if BOTH legacy flags were explicitly enabled.
            // If they differed (or either was false), never silently elevate permissions.
            s.AutoPresentOnUsb = s.AutoConnectUsb && s.AutoStartStreaming;
            s.SchemaVersion = 3;
        }
        if (s.SchemaVersion < 4)
        {
            // Existing users upgrading from v0.x/RC should not be interrupted by first-run onboarding.
            s.OnboardingCompleted = true;
            s.SchemaVersion = 4;
        }
        s.DefaultTablet ??= new TabletUserPreferences();
        s.TabletProfiles ??= new Dictionary<string, TabletUserPreferences>(StringComparer.OrdinalIgnoreCase);
        s.TrustedDevices ??= [];
        if (s.ReconnectGracePeriodSeconds is not (5 or 10 or 15 or 30 or 60)) s.ReconnectGracePeriodSeconds = 15;
        if (string.IsNullOrWhiteSpace(s.PreferredEncoderId)) s.PreferredEncoderId = "AUTO";
        SanitizeTablet(s.DefaultTablet);
        foreach (var kv in s.TabletProfiles.Values) SanitizeTablet(kv);
    }

    private static void SanitizeTablet(TabletUserPreferences t)
    {
        if (string.IsNullOrWhiteSpace(t.ProfileId)) t.ProfileId = "AUTO_NATIVE";
        if (t.Fps is not (15 or 30 or 60)) t.Fps = 60;
        if (t.BitrateBps is < 5_000_000 or > 50_000_000) t.BitrateBps = 20_000_000;
        if (t.SharpnessLevel == VideoSharpnessLevel.Off && t.SharpeningEnabled) t.SharpnessLevel = VideoSharpnessLevel.Low;
    }

    private static TabletUserPreferences CloneTablet(TabletUserPreferences src) => new()
    {
        ProfileId = src.ProfileId,
        ResolutionMode = src.ResolutionMode,
        CustomWidth = src.CustomWidth,
        CustomHeight = src.CustomHeight,
        VirtualWidth = src.VirtualWidth,
        VirtualHeight = src.VirtualHeight,
        VirtualRefreshHz = src.VirtualRefreshHz,
        Fps = src.Fps,
        BitrateBps = src.BitrateBps,
        QualityPreset = src.QualityPreset,
        ScalingAlgorithm = src.ScalingAlgorithm,
        SharpeningEnabled = src.SharpeningEnabled,
        SharpnessLevel = src.SharpnessLevel,
        AdaptiveFps = src.AdaptiveFps,
        CursorMode = src.CursorMode,
        PreferredInputMode = src.PreferredInputMode
    };

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _debounceTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }
        FlushPending();
        _debounceTimer.Dispose();
    }
}
