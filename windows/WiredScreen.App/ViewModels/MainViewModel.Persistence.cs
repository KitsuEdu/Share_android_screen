using System.Collections.ObjectModel;
using System.Windows;
using WiredScreen.Core.Models;

namespace WiredScreen.App.ViewModels;

public sealed record FriendlyDisplayOption(
    string Id,
    string DisplayName,
    string DetailsText,
    DisplaySourceDescriptor Source);

public sealed partial class MainViewModel
{
    private readonly UserSettingsService _userSettings = new();
    private bool _suppressAutoSave;
    private string? _activeTabletKey;
    private ImageQualityPreset _qualityPreset = ImageQualityPreset.Balanced;
    private bool _adaptiveFpsEnabled = true;
    private bool _sharpeningEnabled;
    private RemoteInputMode _preferredInputMode = RemoteInputMode.DirectTouch;
    private FriendlyDisplayOption? _selectedFriendlyDisplay;

    public ObservableCollection<FriendlyDisplayOption> UserDisplaySources { get; } = [];

    public FriendlyDisplayOption? SelectedFriendlyDisplay
    {
        get => _selectedFriendlyDisplay;
        set
        {
            if (Equals(_selectedFriendlyDisplay, value)) return;
            _selectedFriendlyDisplay = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedDisplayDetailsText));
            if (value is not null)
            {
                SelectedDisplaySource = value.Source;
                if (!_suppressAutoSave)
                {
                    _userSettings.Update(s => s.LastSelectedDisplayId = value.Id);
                }
            }
        }
    }

    public string SelectedDisplayDetailsText =>
        _selectedFriendlyDisplay?.DetailsText ?? "Chọn một màn hình để bắt đầu.";

    public string ProfileSummaryText
    {
        get
        {
            string res = SelectedResolution?.DisplayName ?? "Theo máy tính bảng";
            if (SelectedProfile is { Width: > 0, Height: > 0 })
                res = $"{SelectedProfile.Width} × {SelectedProfile.Height}";
            int fps = SelectedFps?.Fps ?? 60;
            int mbps = (SelectedBitrate?.BitrateBps ?? 20_000_000) / 1_000_000;
            return $"{res} · {fps} FPS · {mbps} Mbps";
        }
    }

    public ImageQualityPreset QualityPreset
    {
        get => _qualityPreset;
        private set
        {
            if (_qualityPreset == value) return;
            _qualityPreset = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsPresetEconomy));
            OnPropertyChanged(nameof(IsPresetBalanced));
            OnPropertyChanged(nameof(IsPresetSharp));
            OnPropertyChanged(nameof(IsPresetCustom));
            OnPropertyChanged(nameof(QualityPresetDescription));
        }
    }

    public bool IsPresetEconomy => _qualityPreset == ImageQualityPreset.Economy;
    public bool IsPresetBalanced => _qualityPreset == ImageQualityPreset.Balanced;
    public bool IsPresetSharp => _qualityPreset == ImageQualityPreset.Sharp;
    public bool IsPresetCustom => _qualityPreset == ImageQualityPreset.Custom;

    public string QualityPresetDescription => _qualityPreset switch
    {
        ImageQualityPreset.Economy => "Giảm mức sử dụng tài nguyên máy tính.",
        ImageQualityPreset.Balanced => "Phù hợp cho nhu cầu sử dụng hằng ngày.",
        ImageQualityPreset.Sharp => "Ưu tiên độ chi tiết của hình ảnh và văn bản.",
        _ => "Tự thiết lập chất lượng hiển thị."
    };

    public bool AdaptiveFpsEnabled
    {
        get => _adaptiveFpsEnabled;
        set
        {
            if (_adaptiveFpsEnabled == value) return;
            _adaptiveFpsEnabled = value;
            SelectedFramePacingOption = FramePacingOptions.FirstOrDefault(o =>
                o.Mode == (value ? FramePacingMode.Adaptive : FramePacingMode.Fixed)) ?? FramePacingOptions[0];
            OnPropertyChanged();
            SaveActiveTabletPrefs(t => t.AdaptiveFps = value);
        }
    }

    public bool SharpeningEnabled
    {
        get => _sharpeningEnabled;
        set
        {
            if (_sharpeningEnabled == value) return;
            _sharpeningEnabled = value;
            OnPropertyChanged();
            var targetLevel = value
                ? (SelectedSharpnessOption?.Level is VideoSharpnessLevel.Off or null ? VideoSharpnessLevel.Low : SelectedSharpnessOption.Level)
                : VideoSharpnessLevel.Off;
            SelectedSharpnessOption = SharpnessOptions.FirstOrDefault(o => o.Level == targetLevel) ?? SharpnessOptions[0];
            SaveActiveTabletPrefs(t =>
            {
                t.SharpeningEnabled = value;
                t.SharpnessLevel = value ? targetLevel : VideoSharpnessLevel.Low;
            });
        }
    }

    public RemoteInputMode PreferredInputMode => _preferredInputMode;

    public RelayCommand SelectPresetEconomyCommand { get; private set; } = null!;
    public RelayCommand SelectPresetBalancedCommand { get; private set; } = null!;
    public RelayCommand SelectPresetSharpCommand { get; private set; } = null!;

    private void InitializeTask09JPersistence()
    {
        SelectPresetEconomyCommand = new RelayCommand(() => { ApplyQualityPreset(ImageQualityPreset.Economy); return Task.CompletedTask; });
        SelectPresetBalancedCommand = new RelayCommand(() => { ApplyQualityPreset(ImageQualityPreset.Balanced); return Task.CompletedTask; });
        SelectPresetSharpCommand = new RelayCommand(() => { ApplyQualityPreset(ImageQualityPreset.Sharp); return Task.CompletedTask; });

        RestoreUserSettingsIntoUi();
    }

    public void ApplyQualityPreset(ImageQualityPreset preset)
    {
        QualityPreset = preset;
        switch (preset)
        {
            case ImageQualityPreset.Economy:
                SelectedFps = FpsOptions.FirstOrDefault(f => f.Fps == 30) ?? FpsOptions[1];
                SelectedBitrate = BitrateOptions.FirstOrDefault(b => b.BitrateBps == 10_000_000) ?? BitrateOptions[1];
                SelectedScalingOption = ScalingAlgorithmOptions.FirstOrDefault(s => s.Algorithm == VideoScalingAlgorithm.BilinearFast) ?? ScalingAlgorithmOptions[0];
                AdaptiveFpsEnabled = true;
                SharpeningEnabled = false;
                break;

            case ImageQualityPreset.Balanced:
                SelectedFps = FpsOptions.FirstOrDefault(f => f.Fps == 60) ?? FpsOptions[2];
                SelectedBitrate = BitrateOptions.FirstOrDefault(b => b.BitrateBps == 20_000_000) ?? BitrateOptions[3];
                SelectedScalingOption = ScalingAlgorithmOptions.FirstOrDefault(s => s.Algorithm == VideoScalingAlgorithm.AutoAdaptive) ?? ScalingAlgorithmOptions[0];
                AdaptiveFpsEnabled = true;
                SharpeningEnabled = false;
                break;

            case ImageQualityPreset.Sharp:
                SelectedFps = FpsOptions.FirstOrDefault(f => f.Fps == 60) ?? FpsOptions[2];
                SelectedBitrate = BitrateOptions.FirstOrDefault(b => b.BitrateBps == 30_000_000) ?? BitrateOptions[5];
                SelectedScalingOption = ScalingAlgorithmOptions.FirstOrDefault(s => s.Algorithm == VideoScalingAlgorithm.BicubicCatmullRom) ?? ScalingAlgorithmOptions[1];
                AdaptiveFpsEnabled = true;
                SharpeningEnabled = true;
                SelectedSharpnessOption = SharpnessOptions.FirstOrDefault(s => s.Level == VideoSharpnessLevel.Low) ?? SharpnessOptions[1];
                break;
        }

        SaveActiveTabletPrefs(t =>
        {
            t.QualityPreset = preset;
            t.Fps = SelectedFps?.Fps ?? 60;
            t.BitrateBps = SelectedBitrate?.BitrateBps ?? 20_000_000;
            t.ScalingAlgorithm = SelectedScalingOption?.Algorithm ?? VideoScalingAlgorithm.AutoAdaptive;
            t.AdaptiveFps = _adaptiveFpsEnabled;
            t.SharpeningEnabled = _sharpeningEnabled;
            t.SharpnessLevel = SelectedSharpnessOption?.Level ?? VideoSharpnessLevel.Off;
        });
        OnPropertyChanged(nameof(ProfileSummaryText));
    }

    private void RestoreUserSettingsIntoUi(string? deviceKey = null)
    {
        _suppressAutoSave = true;
        try
        {
            var s = _userSettings.Current;
            _activeTabletKey = deviceKey;
            OnPropertyChanged(nameof(SelectedVirtualResolution));
            OnPropertyChanged(nameof(SelectedVirtualRefresh));
            var t = _userSettings.GetOrCreateTabletPreferences(deviceKey);

            // PC-scoped display preferences
            _isAutoManageDisplayEnabled = s.AutoManageDisplay;
            OnPropertyChanged(nameof(IsAutoManageDisplayEnabled));
            _selectedDisplayStopPolicy = DisplayStopPolicyOptions.FirstOrDefault(o => o.Policy == s.StopPolicy) ?? DisplayStopPolicyOptions[0];
            OnPropertyChanged(nameof(SelectedDisplayStopPolicy));
            _selectedDisplayPosition = DisplayPositionOptions.FirstOrDefault(o => o.Preset == s.PositionPreset) ?? DisplayPositionOptions[0];
            OnPropertyChanged(nameof(SelectedDisplayPosition));

            // Tablet-scoped image preferences
            _suppressProfileManualFlag = true;
            try
            {
                _selectedProfile = Profiles.FirstOrDefault(p => string.Equals(p.Id, t.ProfileId, StringComparison.OrdinalIgnoreCase)) ?? Profiles[2];
                OnPropertyChanged(nameof(SelectedProfile));
            }
            finally { _suppressProfileManualFlag = false; }

            _selectedResolution = ResolutionOptions.FirstOrDefault(r =>
                r.Mode == t.ResolutionMode && (t.ResolutionMode != ResolutionSelectionMode.Custom || (r.Width == t.CustomWidth && r.Height == t.CustomHeight)))
                ?? ResolutionOptions[0];
            OnPropertyChanged(nameof(SelectedResolution));

            _selectedFps = FpsOptions.FirstOrDefault(f => f.Fps == t.Fps) ?? FpsOptions[2];
            OnPropertyChanged(nameof(SelectedFps));

            _selectedBitrate = BitrateOptions.FirstOrDefault(b => b.BitrateBps == t.BitrateBps) ?? BitrateOptions[3];
            OnPropertyChanged(nameof(SelectedBitrate));

            _selectedScalingOption = ScalingAlgorithmOptions.FirstOrDefault(o => o.Algorithm == t.ScalingAlgorithm) ?? ScalingAlgorithmOptions[0];
            OnPropertyChanged(nameof(SelectedScalingOption));

            _adaptiveFpsEnabled = t.AdaptiveFps;
            _selectedFramePacingOption = FramePacingOptions.FirstOrDefault(o => o.Mode == (t.AdaptiveFps ? FramePacingMode.Adaptive : FramePacingMode.Fixed)) ?? FramePacingOptions[0];
            OnPropertyChanged(nameof(AdaptiveFpsEnabled));
            OnPropertyChanged(nameof(SelectedFramePacingOption));

            _sharpeningEnabled = t.SharpeningEnabled;
            _selectedSharpnessOption = SharpnessOptions.FirstOrDefault(o => o.Level == (t.SharpeningEnabled ? t.SharpnessLevel : VideoSharpnessLevel.Off)) ?? SharpnessOptions[0];
            OnPropertyChanged(nameof(SharpeningEnabled));
            OnPropertyChanged(nameof(SelectedSharpnessOption));

            _selectedCursorModeOption = CursorModeOptions.FirstOrDefault(o => o.Mode == t.CursorMode) ?? CursorModeOptions[0];
            OnPropertyChanged(nameof(SelectedCursorModeOption));

            QualityPreset = t.QualityPreset;

            // Default touch mode: DirectTouch for touch-capable tablets, preserving explicit user ViewOnly/Trackpad choices!
            _preferredInputMode = t.PreferredInputMode;
            _selectedInputModeOption = InputModeOptions.FirstOrDefault(o => o.Mode == _preferredInputMode) ?? InputModeOptions[1];
            OnPropertyChanged(nameof(SelectedInputModeOption));
            OnPropertyChanged(nameof(ProfileSummaryText));
            OnPropertyChanged(nameof(IsViewOnlySelected));
            OnPropertyChanged(nameof(IsDirectTouchSelected));
            OnPropertyChanged(nameof(IsTrackpadSelected));
            OnPropertyChanged(nameof(QuickControlValue));
        }
        finally
        {
            _suppressAutoSave = false;
        }
    }

    private void RebuildUserDisplaySources()
    {
        string? wantedId = _selectedFriendlyDisplay?.Id;
        if (string.IsNullOrWhiteSpace(wantedId)) wantedId = _userSettings.Current.LastSelectedDisplayId;

        UserDisplaySources.Clear();
        foreach (var src in DisplaySources)
        {
            // Hide legacy VDD, Test Pattern (Level 1), and Synthetic Test Window (Level 2) from everyday dropdown.
            if (src.Kind is DisplaySourceKind.SyntheticTestPattern or DisplaySourceKind.SyntheticTestWindow)
                continue;
            if (src.Kind == DisplaySourceKind.VirtualDisplay &&
                (src.DisplayName.Contains("PackageMissing", StringComparison.OrdinalIgnoreCase) || !src.IsAvailable))
                continue;

            string shortName = BuildFriendlyDisplayName(src);
            string status = src.IsAvailable ? "Đang hoạt động" : "Sẵn sàng kích hoạt";
            string details = $"{src.Width} × {src.Height} · {src.RefreshRateHz:0.#} Hz · {status}";
            UserDisplaySources.Add(new FriendlyDisplayOption(src.Id, shortName, details, src));
        }

        _suppressAutoSave = true;
        try
        {
            SelectedFriendlyDisplay =
                UserDisplaySources.FirstOrDefault(o => string.Equals(o.Id, wantedId, StringComparison.OrdinalIgnoreCase)) ??
                UserDisplaySources.FirstOrDefault(o => o.Source.Id == SelectedDisplaySource?.Id) ??
                UserDisplaySources.FirstOrDefault();
        }
        finally { _suppressAutoSave = false; }
    }

    private static string BuildFriendlyDisplayName(DisplaySourceDescriptor src)
    {
        string name = src.DisplayName;
        int dashIdx = name.IndexOf(" — ", StringComparison.Ordinal);
        if (dashIdx > 0) name = name[..dashIdx].Trim();
        int parenIdx = name.IndexOf(" (", StringComparison.Ordinal);
        if (parenIdx > 0 && name.Contains("Hz", StringComparison.OrdinalIgnoreCase)) name = name[..parenIdx].Trim();

        string role = src.IsPrimary ? "Màn hình chính"
            : src.DisplayName.Contains("liên kết", StringComparison.OrdinalIgnoreCase) ? "Màn hình mở rộng"
            : "Màn hình phụ";
        return $"{name} · {role}";
    }

    private void SaveActiveTabletPrefs(Action<TabletUserPreferences> mutate)
    {
        if (_suppressAutoSave) return;
        string? key = _activeTabletKey;
        _userSettings.Update(s =>
        {
            var prefs = string.IsNullOrWhiteSpace(key) ? s.DefaultTablet : _userSettings.GetOrCreateTabletPreferences(key);
            mutate(prefs);
            if (!string.IsNullOrWhiteSpace(key))
            {
                // Keep DefaultTablet in sync for pre-connection UI preview if user hasn't switched devices yet.
                s.DefaultTablet.ProfileId = prefs.ProfileId;
                s.DefaultTablet.ResolutionMode = prefs.ResolutionMode;
                s.DefaultTablet.CustomWidth = prefs.CustomWidth;
                s.DefaultTablet.CustomHeight = prefs.CustomHeight;
                s.DefaultTablet.Fps = prefs.Fps;
                s.DefaultTablet.BitrateBps = prefs.BitrateBps;
                s.DefaultTablet.QualityPreset = prefs.QualityPreset;
                s.DefaultTablet.ScalingAlgorithm = prefs.ScalingAlgorithm;
                s.DefaultTablet.SharpeningEnabled = prefs.SharpeningEnabled;
                s.DefaultTablet.SharpnessLevel = prefs.SharpnessLevel;
                s.DefaultTablet.AdaptiveFps = prefs.AdaptiveFps;
                s.DefaultTablet.CursorMode = prefs.CursorMode;
                s.DefaultTablet.PreferredInputMode = prefs.PreferredInputMode;
            }
        });
    }

    public async Task ApplyPreferredInputModeAsync(string reason)
    {
        if (!_transport.IsClientAuthenticated || !_streamingCoordinator.IsStreaming)
        {
            AppendLog($"[Input Activation] Hoãn kích hoạt Preferred={_preferredInputMode} (Reason='{reason}', Auth={_transport.IsClientAuthenticated}, Streaming={_streamingCoordinator.IsStreaming}).");
            return;
        }

        AppendLog($"[Input Activation] Áp dụng Preferred={_preferredInputMode} (Reason='{reason}').");
        await _inputController.SelectControlModeUnifiedAsync(_preferredInputMode, reason);
        var snap = _inputController.GetSnapshot();
        AppendLog($"[Input Activation] Kết quả: Effective={snap.ActiveMode}, Authorized={snap.IsHostInputAllowed}, Summary='{snap.StatusSummary}'.");
    }

    public void SavePreferredInputMode(RemoteInputMode mode)
    {
        _preferredInputMode = mode;
        var match = InputModeOptions.FirstOrDefault(o => o.Mode == mode);
        if (match is not null)
        {
            _selectedInputModeOption = match;
            OnPropertyChanged(nameof(SelectedInputModeOption));
        }
        SaveActiveTabletPrefs(t => t.PreferredInputMode = mode);
        OnPropertyChanged(nameof(PreferredInputMode));
        OnPropertyChanged(nameof(IsViewOnlySelected));
        OnPropertyChanged(nameof(IsDirectTouchSelected));
        OnPropertyChanged(nameof(IsTrackpadSelected));
        OnPropertyChanged(nameof(QuickControlValue));
        if (!_isTabletInputAllowed && mode != RemoteInputMode.ViewOnly)
        {
            InputStatusText = "Sẽ kích hoạt khi bắt đầu phát hình.";
        }
    }

    public void SaveWindowBounds(double left, double top, double width, double height)
    {
        if (_suppressAutoSave || width < 380 || height < 420) return;
        _userSettings.Update(s =>
        {
            s.WindowLeft = left;
            s.WindowTop = top;
            s.WindowWidth = width;
            s.WindowHeight = height;
        });
    }

    public void RestoreWindowBounds(Window window)
    {
        var s = _userSettings.Current;
        if (!s.WindowLeft.HasValue || !s.WindowTop.HasValue || !s.WindowWidth.HasValue || !s.WindowHeight.HasValue)
            return;

        double vl = SystemParameters.VirtualScreenLeft;
        double vt = SystemParameters.VirtualScreenTop;
        double vw = SystemParameters.VirtualScreenWidth;
        double vh = SystemParameters.VirtualScreenHeight;
        double w = Math.Clamp(s.WindowWidth.Value, 420, vw);
        double h = Math.Clamp(s.WindowHeight.Value, 480, vh);
        double l = Math.Clamp(s.WindowLeft.Value, vl, vl + vw - 120);
        double t = Math.Clamp(s.WindowTop.Value, vt, vt + vh - 120);

        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = l;
        window.Top = t;
        window.Width = w;
        window.Height = h;
    }

    public void SaveThemePreference(AppThemePreference theme)
    {
        _userSettings.Update(s => s.Theme = theme, immediate: true);
    }

    public void FlushUserSettings() => _userSettings.FlushPending();
}
