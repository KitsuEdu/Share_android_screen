using System.Windows;
using WiredScreen.Core.Models;
using WiredScreen.Display.Smart;

namespace WiredScreen.App.ViewModels;

public sealed record TabletPresetChoice(TabletRecommendation Recommendation)
{
    public string Label => (Recommendation.Preset switch
    {
        TabletPreset.Balanced => "Cân bằng · Khuyên dùng",
        TabletPreset.Sharp => "Sắc nét tối đa",
        _ => "Tiết kiệm tài nguyên"
    }) + $" · {Recommendation.Width} × {Recommendation.Height} · Tối đa {Recommendation.Fps} FPS";
}

public sealed partial class MainViewModel
{
    private readonly HashSet<string> _offeredTabletSetup = new(StringComparer.Ordinal);
    public IReadOnlyList<TabletPresetChoice> TabletPresetChoices { get; private set; } = [];
    public TabletPresetChoice? SelectedTabletPreset { get; set; }
    public string TabletSetupSummary { get; private set; } = "Kết nối và xác thực máy tính bảng để xem đề xuất.";
    public bool HasTabletPresets => TabletPresetChoices.Count > 0;
    public RelayCommand ReviewTabletPresetsCommand => new(() => { RefreshTabletPresets(); return Task.CompletedTask; });
    public RelayCommand RestoreTabletPresetCommand => new(() =>
    {
        var balanced = BuildTabletPresets().FirstOrDefault(p => p.Preset == TabletPreset.Balanced);
        if (balanced is not null && CanConfigureTablet() &&
            System.Windows.MessageBox.Show("Thay cấu hình hình ảnh hiện tại bằng đề xuất Cân bằng?",
                "Khôi phục cấu hình đề xuất", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            ApplyTabletRecommendation(balanced);
        return Task.CompletedTask;
    });
    public RelayCommand ApplyTabletPresetCommand => new(async () =>
    {
        if (SelectedTabletPreset is { } selected && ApplyTabletRecommendation(selected.Recommendation))
        {
            ActivePage = AppPage.Home;
            await StartPresentationAsync(PresentationTrigger.ManualButton);
        }
    });
    public RelayCommand DeferTabletPresetCommand => new(() =>
    {
        ActivePage = AppPage.Home;
        return Task.CompletedTask;
    });

    private bool CanConfigureTablet() => SelectedDevice is { } device &&
        _activeTabletKey == DeviceProfileStore.BuildDeviceProfileId(device.Model, device.Serial) &&
        VirtualActionsEnabled && _transport.IsAuthenticatedDevice(device.Serial);

    private void RestorePreferredTabletDisplayMethod()
    {
        if (CanConfigureTablet() && CurrentVirtualTabletPreferences.PreferredDisplayMethod is { } method &&
            ExperimentalDisplayMethod.Method != method && ExperimentalDisplayMethods.FirstOrDefault(o => o.Method == method) is { } option)
            ExperimentalDisplayMethod = option;
    }

    private IReadOnlyList<TabletRecommendation> BuildTabletPresets()
    {
        if (!CanConfigureTablet() || _transport.RemoteDeviceInfo is not { } tablet ||
            tablet.NativeWidth is not > 0 || tablet.NativeHeight is not > 0 ||
            _transport.RemoteCapabilities?.H264HardwareModes is not { Count: > 0 and <= 64 } modes ||
            _lastHwReport is not { } report || !report.Encoders.Any(e => e.CanEncodeTargetFrame && e.IsHardware))
            return [];

        IEnumerable<DisplayModeInfo> sources = IsVirtualDisplayMethod
            ? VirtualDisplayTargets.Where(t => t.Identity == _virtualBinding && (AutoManageVirtual || t.HasDxgiOutput))
                .SelectMany(t => AutoManageVirtual ? PublishedTabletSourceModes(t) :
                    [new(t.Display.Width, t.Display.Height, t.Display.RefreshRateHz)])
            : SelectedDisplaySource is { IsAvailable: true } source ? [new(source.Width, source.Height, source.RefreshRateHz)] : [];
        double refresh = tablet.SupportedRefreshRates is { Count: > 0 and <= 64 } rates ? rates.Max() : tablet.RefreshRateHz;
        return TabletRecommendations.Create(tablet.NativeWidth.Value, tablet.NativeHeight.Value, refresh, modes, sources,
            requireExactSourceMode: IsVirtualDisplayMethod);
    }

    private IReadOnlyList<DisplayModeInfo> PublishedTabletSourceModes(VirtualDisplayTarget target)
        => target.HasDxgiOutput ? target.Display.SupportedModes :
            _userSettings.Current.LastVirtualModesBinding == target.Identity ? _userSettings.Current.LastVirtualModes : [];

    private void RefreshTabletPresets(bool offerSetup = false)
    {
        var recommendations = BuildTabletPresets();
        TabletPresetChoices = recommendations.Select(p => new TabletPresetChoice(p)).ToArray();
        SelectedTabletPreset = TabletPresetChoices.FirstOrDefault();
        TabletSetupSummary = _transport.IsAuthenticatedDevice(SelectedDevice?.Serial) && _transport.RemoteDeviceInfo is { } tablet
            ? $"{tablet.Manufacturer} {tablet.DeviceName} · {tablet.NativeWidth ?? tablet.ScreenWidth} × {tablet.NativeHeight ?? tablet.ScreenHeight}\n" +
                (HasTabletPresets ? "Đề xuất theo khả năng phần cứng. Tốc độ thực tế chưa được đo."
                    : "Chưa đủ thông tin để đề xuất. Hãy kiểm tra nguồn hình và phiên bản ứng dụng Android.")
            : "Kết nối và xác thực máy tính bảng để xem đề xuất.";
        var preferences = CurrentVirtualTabletPreferences;
        if (HasTabletPresets && preferences.RecommendationVersion > 0 && !preferences.ManualOverride &&
            !recommendations.Any(p => p.Width == preferences.CustomWidth && p.Height == preferences.CustomHeight && p.Fps == preferences.Fps))
            TabletSetupSummary += "\nCấu hình đã lưu không còn trong danh sách phù hợp. Bạn có thể chọn cấu hình khác.";
        OnPropertyChanged(nameof(TabletPresetChoices));
        OnPropertyChanged(nameof(SelectedTabletPreset));
        OnPropertyChanged(nameof(TabletSetupSummary));
        OnPropertyChanged(nameof(HasTabletPresets));

        if (offerSetup && CanConfigureTablet() && HasTabletPresets && _activeTabletKey is { } key &&
            !CurrentVirtualTabletPreferences.SetupCompleted &&
            System.Windows.Application.Current.MainWindow is { IsActive: true, IsVisible: true } &&
            _offeredTabletSetup.Add(key))
        {
            ActiveSettingsSection = SettingsSection.Image;
            ActivePage = AppPage.Settings;
        }
    }

    private bool ApplyTabletRecommendation(TabletRecommendation recommendation)
    {
        if (!BuildTabletPresets().Contains(recommendation) || _activeTabletKey is not { } key)
        {
            RefreshTabletPresets();
            return false;
        }

        _userSettings.Update(_ =>
        {
            var preferences = _userSettings.GetOrCreateTabletPreferences(key);
            preferences.ProfileId = "AUTO_NATIVE";
            preferences.ResolutionMode = ResolutionSelectionMode.Custom;
            preferences.CustomWidth = recommendation.Width;
            preferences.CustomHeight = recommendation.Height;
            preferences.Fps = recommendation.Fps;
            preferences.BitrateBps = recommendation.BitrateBps;
            preferences.AdaptiveFps = true;
            preferences.SharpeningEnabled = false;
            preferences.SharpnessLevel = VideoSharpnessLevel.Off;
            preferences.QualityPreset = ImageQualityPreset.Custom;
            preferences.SetupCompleted = true;
            preferences.ManualOverride = false;
            preferences.RecommendationVersion = 1;
            preferences.RecommendedPreset = recommendation.Preset;
            preferences.PreferredDisplayMethod = ExperimentalDisplayMethod.Method;
            if (IsVirtualDisplayMethod && AutoManageVirtual)
            {
                var mode = PublishedTabletSourceModes(VirtualDisplayTargets.Single(t => t.Identity == _virtualBinding))
                    .Where(m => m.Width == recommendation.Width && m.Height == recommendation.Height && m.RefreshRateHz >= recommendation.Fps)
                    .OrderBy(m => Math.Abs(m.RefreshRateHz - 60)).FirstOrDefault();
                preferences.VirtualWidth = mode?.Width ?? 0;
                preferences.VirtualHeight = mode?.Height ?? 0;
                preferences.VirtualRefreshHz = mode is null ? 0 : (int)mode.RefreshRateHz;
            }
        }, immediate: true);
        RestoreUserSettingsIntoUi(key);
        return true;
    }
}
