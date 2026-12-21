using System.Diagnostics;
using System.IO;
using System.Windows;
using WiredScreen.Core.Models;
using WiredScreen.Core.Services;
using WiredScreen.Display.Smart;

namespace WiredScreen.App.ViewModels;

public enum AppUiState
{
    Disconnected,
    DeviceDetected,
    Connecting,
    Authenticating,
    Ready,
    Starting,
    Streaming,
    ReconnectingGracePeriod,
    Stopping,
    RestoringDisplay,
    RecoveryRequired,
    Error
}

public enum AppPage
{
    Home,
    Settings,
    Diagnostics
}

public enum SettingsSection
{
    General,
    Display,
    Image,
    Control,
    Connection,
    Advanced,
    About
}

public sealed partial class MainViewModel
{
    private readonly SemaphoreSlim _graceCleanupLock = new(1, 1);

    private AppUiState _uiState = AppUiState.Disconnected;
    private AppPage _activePage = AppPage.Home;
    private SettingsSection _activeSettingsSection = SettingsSection.Display;
    private AppThemePreference _selectedTheme = AppThemePreference.System;
    private int _graceCountdownSeconds;
    private string _lastSessionStatsNote = "Chưa có thống kê phiên gần nhất.";
    private string _liveHostFpsDisplay = "--";
    private string _liveBitrateDisplay = "--";
    private string _liveAndroidFpsDisplay = "--";
    private string _liveDecodeLatencyDisplay = "--";

    public RelayCommand PrimaryActionCommand { get; private set; } = null!;
    public RelayCommand OpenSettingsCommand { get; private set; } = null!;
    public RelayCommand OpenDiagnosticsCommand { get; private set; } = null!;
    public RelayCommand NavigateBackHomeCommand { get; private set; } = null!;
    public RelayCommand OpenDisplaySettingsRowCommand { get; private set; } = null!;
    public RelayCommand OpenImageSettingsRowCommand { get; private set; } = null!;
    public RelayCommand OpenControlSettingsRowCommand { get; private set; } = null!;
    public RelayCommand SelectThemeSystemCommand { get; private set; } = null!;
    public RelayCommand SelectThemeLightCommand { get; private set; } = null!;
    public RelayCommand SelectThemeDarkCommand { get; private set; } = null!;
    public RelayCommand SelectSettingsGeneralCommand { get; private set; } = null!;
    public RelayCommand SelectSettingsDisplayCommand { get; private set; } = null!;
    public RelayCommand SelectSettingsImageCommand { get; private set; } = null!;
    public RelayCommand SelectSettingsControlCommand { get; private set; } = null!;
    public RelayCommand SelectSettingsConnectionCommand { get; private set; } = null!;
    public RelayCommand SelectSettingsAdvancedCommand { get; private set; } = null!;
    public RelayCommand SelectSettingsAboutCommand { get; private set; } = null!;
    public RelayCommand CopySanitizedReportCommand { get; private set; } = null!;
    public RelayCommand OpenLogFolderCommand { get; private set; } = null!;

    private void InitializeTask09UiStateAndCommands()
    {
        _selectedTheme = ThemeManager.LoadSavedPreference();

        PrimaryActionCommand = new RelayCommand(ExecutePrimaryActionAsync, CanExecutePrimaryAction);
        OpenSettingsCommand = new RelayCommand(() => { ActivePage = AppPage.Settings; return Task.CompletedTask; });
        OpenDiagnosticsCommand = new RelayCommand(() => { ActivePage = AppPage.Diagnostics; return Task.CompletedTask; });
        NavigateBackHomeCommand = new RelayCommand(() => { ActivePage = AppPage.Home; return Task.CompletedTask; });

        OpenDisplaySettingsRowCommand = new RelayCommand(() => { ActiveSettingsSection = SettingsSection.Display; ActivePage = AppPage.Settings; return Task.CompletedTask; });
        OpenImageSettingsRowCommand = new RelayCommand(() => { ActiveSettingsSection = SettingsSection.Image; ActivePage = AppPage.Settings; return Task.CompletedTask; });
        OpenControlSettingsRowCommand = new RelayCommand(() => { ActiveSettingsSection = SettingsSection.Control; ActivePage = AppPage.Settings; return Task.CompletedTask; });

        SelectThemeSystemCommand = new RelayCommand(() => { ApplyThemePreference(AppThemePreference.System); return Task.CompletedTask; });
        SelectThemeLightCommand = new RelayCommand(() => { ApplyThemePreference(AppThemePreference.Light); return Task.CompletedTask; });
        SelectThemeDarkCommand = new RelayCommand(() => { ApplyThemePreference(AppThemePreference.Dark); return Task.CompletedTask; });

        SelectSettingsGeneralCommand = new RelayCommand(() => { ActiveSettingsSection = SettingsSection.General; return Task.CompletedTask; });
        SelectSettingsDisplayCommand = new RelayCommand(() => { ActiveSettingsSection = SettingsSection.Display; return Task.CompletedTask; });
        SelectSettingsImageCommand = new RelayCommand(() => { ActiveSettingsSection = SettingsSection.Image; return Task.CompletedTask; });
        SelectSettingsControlCommand = new RelayCommand(() => { ActiveSettingsSection = SettingsSection.Control; return Task.CompletedTask; });
        SelectSettingsConnectionCommand = new RelayCommand(() => { ActiveSettingsSection = SettingsSection.Connection; return Task.CompletedTask; });
        SelectSettingsAdvancedCommand = new RelayCommand(() => { ActiveSettingsSection = SettingsSection.Advanced; return Task.CompletedTask; });
        SelectSettingsAboutCommand = new RelayCommand(() => { ActiveSettingsSection = SettingsSection.About; return Task.CompletedTask; });

        CopySanitizedReportCommand = new RelayCommand(CopySanitizedReportAsync);
        OpenLogFolderCommand = new RelayCommand(OpenLogFolderAsync);

        ResetLiveMetricsToPlaceholder();
    }

    public AppUiState UiState
    {
        get => _uiState;
        private set
        {
            if (_uiState != value)
            {
                _uiState = value;
                OnPropertyChanged();
                RefreshDerivedUiProperties();
                PrimaryActionCommand?.RaiseCanExecuteChanged();
            }
        }
    }

    private void SetUiState(AppUiState next) => UiState = next;

    public AppPage ActivePage
    {
        get => _activePage;
        set
        {
            if (_activePage != value)
            {
                _activePage = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsHomePageVisible));
                OnPropertyChanged(nameof(IsSettingsPageVisible));
                OnPropertyChanged(nameof(IsDiagnosticsPageVisible));
            }
        }
    }

    public bool IsHomePageVisible => _activePage == AppPage.Home;
    public bool IsSettingsPageVisible => _activePage == AppPage.Settings;
    public bool IsDiagnosticsPageVisible => _activePage == AppPage.Diagnostics;

    public SettingsSection ActiveSettingsSection
    {
        get => _activeSettingsSection;
        set
        {
            if (_activeSettingsSection != value)
            {
                _activeSettingsSection = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsSettingsGeneral));
                OnPropertyChanged(nameof(IsSettingsDisplay));
                OnPropertyChanged(nameof(IsSettingsImage));
                OnPropertyChanged(nameof(IsSettingsControl));
                OnPropertyChanged(nameof(IsSettingsConnection));
                OnPropertyChanged(nameof(IsSettingsAdvanced));
                OnPropertyChanged(nameof(IsSettingsAbout));
            }
        }
    }

    public bool IsSettingsGeneral => _activeSettingsSection == SettingsSection.General;
    public bool IsSettingsDisplay => _activeSettingsSection == SettingsSection.Display;
    public bool IsSettingsImage => _activeSettingsSection == SettingsSection.Image;
    public bool IsSettingsControl => _activeSettingsSection == SettingsSection.Control;
    public bool IsSettingsConnection => _activeSettingsSection == SettingsSection.Connection;
    public bool IsSettingsAdvanced => _activeSettingsSection == SettingsSection.Advanced;
    public bool IsSettingsAbout => _activeSettingsSection == SettingsSection.About;

    public AppThemePreference SelectedTheme
    {
        get => _selectedTheme;
        private set
        {
            _selectedTheme = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsThemeSystem));
            OnPropertyChanged(nameof(IsThemeLight));
            OnPropertyChanged(nameof(IsThemeDark));
        }
    }

    public bool IsThemeSystem => _selectedTheme == AppThemePreference.System;
    public bool IsThemeLight => _selectedTheme == AppThemePreference.Light;
    public bool IsThemeDark => _selectedTheme == AppThemePreference.Dark;

    private void ApplyThemePreference(AppThemePreference pref)
    {
        ThemeManager.SavePreference(pref);
        ThemeManager.ApplyTheme(pref);
        SelectedTheme = pref;
    }

    public int GraceCountdownSeconds
    {
        get => _graceCountdownSeconds;
        private set
        {
            if (_graceCountdownSeconds != value)
            {
                _graceCountdownSeconds = value;
                OnPropertyChanged();
                RefreshDerivedUiProperties();
            }
        }
    }

    public string LastSessionStatsNote { get => _lastSessionStatsNote; private set { _lastSessionStatsNote = value; OnPropertyChanged(); } }
    public string LiveHostFpsDisplay { get => _liveHostFpsDisplay; private set { _liveHostFpsDisplay = value; OnPropertyChanged(); } }
    public string LiveBitrateDisplay { get => _liveBitrateDisplay; private set { _liveBitrateDisplay = value; OnPropertyChanged(); } }
    public string LiveAndroidFpsDisplay { get => _liveAndroidFpsDisplay; private set { _liveAndroidFpsDisplay = value; OnPropertyChanged(); } }
    public string LiveDecodeLatencyDisplay { get => _liveDecodeLatencyDisplay; private set { _liveDecodeLatencyDisplay = value; OnPropertyChanged(); } }

    public string FriendlyDeviceDisplayName
    {
        get
        {
            string raw = SelectedDevice?.Model ?? _transport.RemoteDeviceInfo?.DeviceName ?? string.Empty;
            if (raw.Contains("SM-X510", StringComparison.OrdinalIgnoreCase) || raw.Contains("SM_X510", StringComparison.OrdinalIgnoreCase) ||
                raw.Contains("SM-X516", StringComparison.OrdinalIgnoreCase) || raw.Contains("Tab S9 FE", StringComparison.OrdinalIgnoreCase))
            {
                return "Samsung Galaxy Tab S9 FE";
            }
            if (raw.Contains("SM-X110", StringComparison.OrdinalIgnoreCase) || raw.Contains("SM_X110", StringComparison.OrdinalIgnoreCase) ||
                raw.Contains("SM-X115", StringComparison.OrdinalIgnoreCase) || raw.Contains("Tab A9", StringComparison.OrdinalIgnoreCase))
            {
                return "Samsung Galaxy Tab A9";
            }
            return string.IsNullOrWhiteSpace(raw) ? "Chưa phát hiện thiết bị USB" : TabletNameText;
        }
    }

    public bool IsPreparingPresentation =>
        _uiState is AppUiState.Connecting or AppUiState.Authenticating or AppUiState.Starting or AppUiState.Stopping or AppUiState.RestoringDisplay
        || _autoStartCoordinator.IsPending;

    public string PrimaryActionLabel => _uiState switch
    {
        AppUiState.Disconnected => "Chờ kết nối USB",
        AppUiState.DeviceDetected => _autoStartCoordinator.IsPending ? "Đang chuẩn bị…" : "Bắt đầu trình chiếu",
        AppUiState.Connecting => "Đang chuẩn bị…",
        AppUiState.Authenticating => "Đang chuẩn bị…",
        AppUiState.Ready => _autoStartCoordinator.IsPending ? "Đang chuẩn bị…" : "Bắt đầu trình chiếu",
        AppUiState.Starting => "Đang chuẩn bị…",
        AppUiState.Streaming => "Dừng trình chiếu",
        AppUiState.ReconnectingGracePeriod => "Đang chờ kết nối lại…",
        AppUiState.Stopping => "Đang chuẩn bị…",
        AppUiState.RestoringDisplay => "Đang chuẩn bị…",
        AppUiState.RecoveryRequired => "Khôi phục màn hình",
        AppUiState.Error => "Thử lại",
        _ => "Chờ kết nối USB"
    };

    public bool IsPrimaryActionDanger => _uiState is AppUiState.Streaming or AppUiState.ReconnectingGracePeriod;

    public string StatusHeadline => _uiState switch
    {
        AppUiState.Disconnected => "Chưa kết nối qua USB",
        AppUiState.DeviceDetected => "Đã sẵn sàng kết nối",
        AppUiState.Connecting => !string.IsNullOrWhiteSpace(_autoStartStageStatus) ? _autoStartStageStatus : "Đang kết nối…",
        AppUiState.Authenticating => "Đang xác thực thiết bị…",
        AppUiState.Ready => !string.IsNullOrWhiteSpace(_autoStartStageStatus) ? _autoStartStageStatus : "Đã kết nối qua USB",
        AppUiState.Starting => !string.IsNullOrWhiteSpace(_autoStartStageStatus) ? _autoStartStageStatus : "Đang bắt đầu phát hình…",
        AppUiState.Streaming => "Đang phát hình",
        AppUiState.ReconnectingGracePeriod => $"Đang chờ kết nối lại ({Math.Max(0, _graceCountdownSeconds)} giây)",
        AppUiState.Stopping => "Đang dừng phát hình…",
        AppUiState.RestoringDisplay => "Đang khôi phục màn hình…",
        AppUiState.RecoveryRequired => "Cần khôi phục cấu hình màn hình",
        AppUiState.Error => "Đã xảy ra sự cố kết nối",
        _ => "Chưa kết nối"
    };

    public string StatusSubtext => _uiState switch
    {
        AppUiState.Disconnected => SelectedDevice is { IsUnauthorized: true }
            ? "Chờ xác nhận quyền USB Debugging trên máy tính bảng."
            : "Cắm cáp USB và bật USB Debugging trên máy tính bảng.",
        AppUiState.DeviceDetected => !string.IsNullOrWhiteSpace(_autoStartFailureReason)
            ? _autoStartFailureReason
            : "Nhấn 'Bắt đầu trình chiếu' để tự động kết nối và mở rộng màn hình.",
        AppUiState.Connecting => "Đang kết nối máy tính bảng…",
        AppUiState.Authenticating => "Đang xác thực thiết bị…",
        AppUiState.Ready => !string.IsNullOrWhiteSpace(_autoStartFailureReason)
            ? _autoStartFailureReason
            : !string.IsNullOrWhiteSpace(_autoStartStageStatus)
                ? _autoStartStageStatus
                : "Nhấn 'Bắt đầu trình chiếu' để mở rộng màn hình sang tablet.",
        AppUiState.Starting => "Đang bắt đầu trình chiếu…",
        AppUiState.Streaming => QuickDisplayValue,
        AppUiState.ReconnectingGracePeriod => "Cắm lại cáp USB trước khi hết thời gian chờ để tiếp tục.",
        AppUiState.Stopping => "Đang giải phóng bộ mã hóa và tài nguyên màn hình.",
        AppUiState.RestoringDisplay => "Đang thực thi chính sách khôi phục màn hình.",
        AppUiState.RecoveryRequired => "Nhấn 'Khôi phục màn hình' để kiểm tra an toàn.",
        AppUiState.Error => !string.IsNullOrWhiteSpace(_autoStartFailureReason) ? _autoStartFailureReason : StreamStatusText,
        _ => string.Empty
    };

    public bool IsDeviceConnectedVisual => _uiState is AppUiState.Ready or AppUiState.Starting or AppUiState.Streaming;
    public bool IsStreamingVisual => _uiState == AppUiState.Streaming;
    public bool IsErrorOrRecoveryVisual => _uiState is AppUiState.Error or AppUiState.RecoveryRequired;
    public bool IsReconnectingVisual => _uiState == AppUiState.ReconnectingGracePeriod;

    public string QuickDisplayValue
    {
        get
        {
            var binding = _displayIdentityService.LoadBinding();
            if (binding is not null)
            {
                return $"{binding.FriendlyName} · Màn hình mở rộng";
            }
            if (SelectedDisplaySource is { } src)
            {
                return src.IsPrimary ? $"{src.DisplayName.Split('—')[0].Trim()} · Màn hình chính" : src.DisplayName;
            }
            return "Chưa chọn nguồn";
        }
    }

    public string AppVersionDisplay
    {
        get
        {
            var attr = typeof(MainViewModel).Assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
                .FirstOrDefault()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(attr))
            {
                string clean = attr.Split('+')[0].Trim();
                return clean.StartsWith('v') ? clean : $"v{clean}";
            }
            var v = typeof(MainViewModel).Assembly.GetName().Version;
            return v is null ? "v1.0.0-rc1" : $"v{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    public string QuickQualityValue
    {
        get
        {
            if (SelectedResolution.Mode == ResolutionSelectionMode.NativeTablet && _transport.RemoteDeviceInfo is { } r)
            {
                return $"{r.ScreenWidth} × {r.ScreenHeight} · {SelectedFps.Fps} FPS";
            }
            if (SelectedResolution.Width > 0 && SelectedResolution.Height > 0)
            {
                return $"{SelectedResolution.Width} × {SelectedResolution.Height} · {SelectedFps.Fps} FPS";
            }
            string modeLabel = SelectedResolution.Mode switch
            {
                ResolutionSelectionMode.NativeTablet => "Theo máy tính bảng",
                ResolutionSelectionMode.AutoFit => "Tự động",
                ResolutionSelectionMode.OriginalSource => "Theo màn hình Windows",
                ResolutionSelectionMode.Custom => "Tùy chỉnh",
                _ => "Theo máy tính bảng"
            };
            return $"{modeLabel} · {SelectedFps.Fps} FPS";
        }
    }

    public string QuickControlValue
    {
        get
        {
            if (_streamingCoordinator.IsStreaming && !_isTabletInputAllowed && _preferredInputMode != RemoteInputMode.ViewOnly)
            {
                return "Chờ cấp quyền";
            }
            return _preferredInputMode switch
            {
                RemoteInputMode.DirectTouch => "Cảm ứng",
                RemoteInputMode.Trackpad => "Bàn di chuột",
                _ => "Chỉ xem"
            };
        }
    }

    public string UsbFooterStatusText => _uiState switch
    {
        AppUiState.Ready or AppUiState.Starting or AppUiState.Streaming => "USB · Đã kết nối",
        AppUiState.Connecting or AppUiState.Authenticating => "USB · Đang kết nối",
        AppUiState.ReconnectingGracePeriod => $"USB · Chờ lại ({_graceCountdownSeconds}s)",
        AppUiState.DeviceDetected => "USB · Đã nhận diện",
        AppUiState.RecoveryRequired => "USB · Cần khôi phục",
        AppUiState.Error => "USB · Lỗi kết nối",
        _ => "USB · Chưa kết nối"
    };

    private bool CanExecutePrimaryAction() => _uiState switch
    {
        AppUiState.Connecting or AppUiState.Authenticating or AppUiState.Starting or AppUiState.Stopping or AppUiState.RestoringDisplay => false,
        AppUiState.Disconnected => false,
        AppUiState.DeviceDetected => SelectedDevice is { IsAuthorized: true } && !IsBusy && !_autoStartCoordinator.IsPending,
        AppUiState.Ready => !_isShuttingDown && !IsBusy && !_autoStartCoordinator.IsPending && SelectedDisplaySource is { IsAvailable: true },
        AppUiState.Streaming => true,
        AppUiState.ReconnectingGracePeriod => true,
        AppUiState.RecoveryRequired => true,
        AppUiState.Error => true,
        _ => false
    };

    private async Task ExecutePrimaryActionAsync()
    {
        int click = Interlocked.Increment(ref _clickSequence);
        PresentationFlowLogger.Log("PRIMARY_ACTION_INVOKED", _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration,
            trigger: "ManualButton", clickSequence: click, prevState: _uiState.ToString(),
            detail: $"Label='{PrimaryActionLabel}' | {FormatFlowStateSnapshot()}");

        switch (_uiState)
        {
            case AppUiState.DeviceDetected:
            case AppUiState.Ready:
            case AppUiState.Error:
                await StartPresentationAsync(PresentationTrigger.ManualButton);
                break;

            case AppUiState.Streaming:
                MarkManualStop();
                SetUiState(AppUiState.Stopping);
                await StopStreamingUserAsync();
                break;

            case AppUiState.ReconnectingGracePeriod:
                await CancelGracePeriodAndEndSessionAsync("Người dùng hủy chờ kết nối");
                break;

            case AppUiState.RecoveryRequired:
                await RecoverDisplayAsync();
                break;
        }
    }

    private void OnGraceCountdownUpdated(long generation, int remainingSeconds)
    {
        if (generation != _displayLifecycle.CurrentGraceGeneration)
        {
            return; // Bỏ qua sự kiện từ timer cũ
        }

        GraceCountdownSeconds = remainingSeconds;
        if (UiState == AppUiState.ReconnectingGracePeriod)
        {
            UsbTransportStatusText = $"Mất kết nối USB — đang chờ kết nối lại ({remainingSeconds}s)...";
        }
    }

    private async Task OnGracePeriodExpiredAsync(long generation)
    {
        if (generation != _displayLifecycle.CurrentGraceGeneration || _transport.IsClientAuthenticated)
        {
            return;
        }

        await CancelGracePeriodAndEndSessionAsync("Hết thời gian chờ reconnect USB (15s)");
    }

    /// <summary>
    /// Kết thúc triệt để phiên phát hình cũ khi hết thời gian chờ reconnect USB hoặc người dùng nhấn "Hủy chờ kết nối":
    /// 1. Dừng input &amp; nhả toàn bộ contact/mouse button.
    /// 2. Cancel &amp; await toàn bộ video/capture/encoder/cursor worker.
    /// 3. Giải phóng encoder, DXGI duplication &amp; xóa sạch video queue.
    /// 4. Thực thi DisableDummyPlug / RestorePreSession &amp; xác minh màn hình.
    /// 5. Reset toàn bộ live metrics về "--" &amp; chuyển UI dứt khoát về Disconnected / Ready / RecoveryRequired.
    /// </summary>
    public async Task CancelGracePeriodAndEndSessionAsync(string reason)
    {
        await _graceCleanupLock.WaitAsync().ConfigureAwait(false);
        try
        {
            DisplayLifecycleFileLogger.Write("SESSION", $"EndingSessionAfterGrace Reason={reason}");
            _displayLifecycle.CancelGracePeriod();
            _wasStreamingBeforeDisconnect = false;
            ClearAutoStartOnDisconnect();
            RunOnUi(() =>
            {
                GraceCountdownSeconds = 0;
                SetUiState(AppUiState.Stopping);
            });

            // 1. Dừng nhận input & giải phóng mọi điểm chạm / nút chuột đang giữ
            try
            {
                await _inputController.EmergencyStopInputAsync(reason).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                DisplayLifecycleFileLogger.Write("SESSION", $"EmergencyStopInputErr={ex.Message}");
            }

            // 2 & 3. Dừng hẳn capture worker, encoder worker, cursor polling, release DXGI & MFT
            try
            {
                await _streamingCoordinator.StopStreamingAsync(reason).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                DisplayLifecycleFileLogger.Write("SESSION", $"StopStreamingErr={ex.Message}");
            }

            _transport.ClearVideoQueue();

            // 4. Thực thi chính sách màn hình (DisableDummyPlug / RestorePreSession) & xác minh
            DisplayLifecyclePolicy policy = GetEffectiveDisplayLifecyclePolicy();
            bool displayOk = !_streamingCoordinator.IsStreaming && await EndVirtualDisplaySessionAsync().ConfigureAwait(false);
            if (policy.AutoManageDisplay)
            {
                RunOnUi(() => SetUiState(AppUiState.RestoringDisplay));
                DisplayTopologyOpResult dispRes = await _displayLifecycle.HandleStopStreamingAsync(policy).ConfigureAwait(false);
                displayOk &= dispRes.Succeeded;
                DisplayLifecycleFileLogger.Write("DISPLAY", $"GraceTimeoutStopPolicy Ok={dispRes.Succeeded} Status={dispRes.StatusCode} Msg={dispRes.Message}");
            }

            // 5. Reset live metrics, xóa trạng thái nguồn đang phát & cập nhật UI dứt khoát
            RunOnUi(() =>
            {
                SaveLastSessionSummaryAndClearLiveMetrics();
                RefreshSmartDisplayStatus();
                RefreshDisplaySources();

                if (!displayOk)
                {
                    SetUiState(AppUiState.RecoveryRequired);
                    StreamStatusText = "Cần khôi phục cấu hình màn hình sau khi mất kết nối USB.";
                }
                else if (_transport.IsClientAuthenticated)
                {
                    CurrentState = ConnectionState.Connected;
                    SetUiState(AppUiState.Ready);
                    StreamStatusText = "Đã kết nối — sẵn sàng bắt đầu phiên mới.";
                }
                else
                {
                    CurrentState = ConnectionState.Disconnected;
                    SetUiState(AppUiState.Disconnected);
                    StreamStatusText = "Đã ngắt kết nối (cắm lại USB để tạo phiên mới).";
                    UsbTransportStatusText = "Đã ngắt kết nối sau khi hết thời gian chờ";
                }

                RefreshDerivedUiProperties();
                RefreshCommandStates();
            });
        }
        finally
        {
            _graceCleanupLock.Release();
        }
    }

    private void SaveLastSessionSummaryAndClearLiveMetrics()
    {
        if (_lastHostStats is not null || _lastClientStats is not null)
        {
            string hFps = _lastHostStats is not null ? $"{_lastHostStats.OutputFps:0.0}" : "--";
            string br = _lastHostStats is not null ? $"{_lastHostStats.ActualBitrateMbps:0.00}" : "--";
            string cFps = _lastClientStats is not null ? $"{_lastClientStats.RenderedFps:0.0}" : "--";
            LastSessionStatsNote = $"Phiên gần nhất ({DateTime.Now:HH:mm:ss}): Host {hFps} FPS · {br} Mbps · Android {cFps} FPS";
        }

        _lastHostStats = null;
        _lastClientStats = null;
        _activeStreamingDeviceName = null;
        ResetLiveMetricsToPlaceholder();
    }

    private void ResetLiveMetricsToPlaceholder()
    {
        LiveHostFpsDisplay = "--";
        LiveBitrateDisplay = "--";
        LiveAndroidFpsDisplay = "--";
        LiveDecodeLatencyDisplay = "--";
        HostPerfStatsText = "Host: -- FPS | Capture/Encode: -- ms | Bitrate: -- Mbps | Queue: 0";
        ClientPerfStatsText = "Android: -- FPS | Decode: -- ms";
    }

    public void RefreshDerivedUiProperties()
    {
        OnPropertyChanged(nameof(FriendlyDeviceDisplayName));
        OnPropertyChanged(nameof(IsPreparingPresentation));
        OnPropertyChanged(nameof(PrimaryActionLabel));
        OnPropertyChanged(nameof(IsPrimaryActionDanger));
        OnPropertyChanged(nameof(StatusHeadline));
        OnPropertyChanged(nameof(StatusSubtext));
        OnPropertyChanged(nameof(IsDeviceConnectedVisual));
        OnPropertyChanged(nameof(IsStreamingVisual));
        OnPropertyChanged(nameof(IsErrorOrRecoveryVisual));
        OnPropertyChanged(nameof(IsReconnectingVisual));
        OnPropertyChanged(nameof(QuickDisplayValue));
        OnPropertyChanged(nameof(QuickQualityValue));
        OnPropertyChanged(nameof(QuickControlValue));
        OnPropertyChanged(nameof(UsbFooterStatusText));
        PrimaryActionCommand?.RaiseCanExecuteChanged();
    }

    private Task CopySanitizedReportAsync()
    {
        try
        {
            var exePath = Environment.ProcessPath ?? "-";
            var infoVer = System.Reflection.Assembly.GetExecutingAssembly()
                .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
                .FirstOrDefault()?.InformationalVersion ?? AppVersionDisplay;
            string report =
                $"WiredScreen Diagnostic Report ({AppVersionDisplay})\n" +
                $"ProductVersion: {infoVer}\n" +
                $"ExecutablePath: {exePath}\n" +
                $"State: {UiState}\n" +
                $"Device: {FriendlyDeviceDisplayName} ({TabletResolutionText})\n" +
                $"Display: {SmartDisplayBadgeText} | {SmartDisplayDetailsText}\n" +
                $"Image Quality: {ImageQualityDiagnosticsText}\n" +
                $"GPU/Encoder: {GpuInfoText} | {EncoderInfoText}\n" +
                $"USB: {UsbTransportStatusText} | Ping: {PingRttText}\n" +
                $"Host Stats: {HostPerfStatsText}\n" +
                $"Drops: StaleRawOverwrites={_lastHostStats?.StaleRawOverwrites ?? 0}, TransportBackpressureDrops={_lastHostStats?.TransportBackpressureDrops ?? 0}, EncoderDrops=NOT_MEASURED, AndroidDecoderDrops={_lastClientStats?.DroppedFrames ?? 0}\n" +
                $"Android Stats: {ClientPerfStatsText}\n" +
                $"Last Session: {LastSessionStatsNote}\n";
            Clipboard.SetText(report);
            AppendLog("Đã sao chép báo cáo chẩn đoán (đã loại bỏ dữ liệu nhạy cảm) vào clipboard.");
        }
        catch (Exception ex)
        {
            AppendLog($"Không thể sao chép báo cáo: {ex.Message}");
        }
        return Task.CompletedTask;
    }

    private Task OpenLogFolderAsync()
    {
        try
        {
            string? dir = Path.GetDirectoryName(DisplayLifecycleFileLogger.LogFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            AppendLog($"Không thể mở thư mục log: {ex.Message}");
        }
        return Task.CompletedTask;
    }
}
