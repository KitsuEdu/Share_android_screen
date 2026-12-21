using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using WiredScreen.Capture;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;
using WiredScreen.Core.Protocol;
using WiredScreen.Core.Services;
using WiredScreen.Display;
using WiredScreen.Display.Smart;
using WiredScreen.Encoder;
using WiredScreen.Encoder.Streaming;
using WiredScreen.Input;
using WiredScreen.Transport.Adb;
using WiredScreen.Transport.Usb;

namespace WiredScreen.App.ViewModels;

public sealed record FpsOption(string DisplayName, int Fps);
public sealed record BitrateOption(string DisplayName, int BitrateBps);
public sealed record InputModeOption(string DisplayName, RemoteInputMode Mode);
public sealed record DisplayStopPolicyOption(string DisplayName, DisplayStopPolicy Policy);
public sealed record DisplayPositionOption(string DisplayName, DisplayPositionPreset Preset);

public sealed class RelayCommand : ICommand
{
    private readonly Func<Task> _executeAsync;
    private readonly Func<bool>? _canExecute;
    private bool _isExecuting;

    public RelayCommand(Func<Task> executeAsync, Func<bool>? canExecute = null)
    {
        _executeAsync = executeAsync;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => !_isExecuting && (_canExecute?.Invoke() ?? true);

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter))
        {
            return;
        }

        _isExecuting = true;
        RaiseCanExecuteChanged();
        try
        {
            await _executeAsync();
        }
        catch (Exception ex)
        {
            CrashDiagnosticsService.RecordException("RelayCommand.Execute", ex);
        }
        finally
        {
            _isExecuting = false;
            RaiseCanExecuteChanged();
        }
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public sealed partial class MainViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private const int MaxLogLines = 300;

    private readonly Dispatcher _dispatcher;
    private readonly AdbClient _adbClient;
    private readonly IVideoEncoderProbe _encoderProbe;
    private readonly AdbReverseLoopbackTransport _transport;
    private readonly IPerformanceMonitor _perfMonitor;
    private readonly DisplaySourceCatalog _displayCatalog;
    private readonly IDisplayConfigurationBackend _displayBackend;
    private readonly DisplayIdentityService _displayIdentityService;
    private readonly DeviceProfileStore _deviceProfileStore;
    private readonly SmartSnapshotAndRecoveryService _smartSnapshotService;
    private readonly SmartDisplayLifecycleManager _displayLifecycle;
    private readonly VideoStreamingCoordinator _streamingCoordinator;
    private readonly InputController _inputController;
    private readonly Queue<string> _logRing = new(MaxLogLines);
    private readonly SemaphoreSlim _shutdownLock = new(1, 1);

    private AppShutdownPhase _shutdownPhase = AppShutdownPhase.Running;
    private bool _shutdownCompleted;
    private bool _isShuttingDown;
    private TabletProfile? _activeTabletProfile;
    private DisplayStopPolicyOption _selectedDisplayStopPolicy;
    private DisplayPositionOption _selectedDisplayPosition;
    private bool _isAutoManageDisplayEnabled;
    private bool _suppressSmartDisplayFeedback;
    private string _smartDisplayBadgeText = "Chưa liên kết";
    private string _smartDisplayDetailsText = "Nhấn 'Liên kết màn hình' để chọn đúng DisplayPort Dummy Plug.";
    private string _tabletProfileSummaryText = "Hồ sơ thiết bị: Chưa kết nối tablet";

    private SyntheticTestWindow? _testWindow;
    private ImageQualityTestWindow? _imageQualityTestWindow;
    private ConnectionState _currentState = ConnectionState.Initializing;
    private AndroidDeviceInfo? _selectedDevice;
    private StreamProfile _selectedProfile;
    private DisplaySourceDescriptor? _selectedDisplaySource;
    private ResolutionOption _selectedResolution;
    private FpsOption _selectedFps;
    private BitrateOption _selectedBitrate;
    private EncoderSelectionOption _selectedEncoderOption;
    private CursorModeOption _selectedCursorModeOption;
    private FramePacingOption _selectedFramePacingOption;
    private ScalingAlgorithmOption _selectedScalingOption;
    private SharpnessLevelOption _selectedSharpnessOption;
    private InputModeOption _selectedInputModeOption;
    private bool _isTabletInputAllowed;
    private bool _isInputDiagnosticsEnabled;
    private bool _suppressInputControlFeedback;
    private bool _userManuallySelectedProfile;
    private int _isStartingSession;
    private volatile bool _isUiWindowHidden;

    public void SetUiWindowHidden(bool hidden)
    {
        _isUiWindowHidden = hidden;
        if (!hidden && _streamingCoordinator.IsStreaming)
        {
            RunOnUi(RefreshImageQualityDiagnosticsText);
        }
    }
    private bool _suppressProfileManualFlag;
    private bool _userManuallySelectedBitrate;
    private bool _suppressBitrateManualFlag;
    private string? _activeStreamingDeviceName;
    private StreamStatsPayload? _lastClientStats;
    private HostStreamStatistics? _lastHostStats;

    private string _adbStatusText = "Đang kiểm tra ADB...";
    private string _gpuInfoText = "Đang kiểm tra GPU...";
    private string _encoderInfoText = "Đang kiểm thử H.264 encoder...";
    private string _tabletNameText = "Chưa chọn thiết bị";
    private string _tabletResolutionText = "Chưa xác định";
    private string _usbTransportStatusText = "Chưa khởi tạo";
    private string _pingRttText = "—";
    private string _benchmarkSummaryText = "Chưa chạy kiểm thử USB";
    private string _streamStatusText = "Chưa phát hình (Chọn nguồn & nhấn Bắt đầu phát hình)";
    private string _hostPerfStatsText = "Host: — FPS | Capture/Encode: — ms | Bitrate: — Mbps | Queue: 0 | CPU/RAM: —";
    private string _clientPerfStatsText = "Android: Chưa nhận luồng video";
    private string _imageQualityDiagnosticsText = "Chưa phát hình — Chọn 'Native Tablet' hoặc 'Original Source 1:1' để giữ tối đa độ nét chữ & icon.";
    private string _virtualDriverStatusText = "Đang kiểm tra trạng thái Virtual Display Driver...";
    private string _level5ReadinessBadgeText = "Chưa có driver";
    private string _level5DetailsText = "Đang kiểm tra gói khóa phiên bản 26.12.3...";
    private string _inputControllingDeviceText = "Chưa cấp quyền";
    private string _inputStatusText = "Chế độ Chỉ xem (Tablet không điều khiển máy tính)";
    private string _logText = string.Empty;
    private bool _isBusy;
    private HardwareDiagnosticsReport? _lastHwReport;

    public ObservableCollection<AndroidDeviceInfo> Devices { get; } = [];
    public ObservableCollection<StreamProfile> Profiles { get; } =
    [
        StreamProfile.TabS9FeRecommended,
        StreamProfile.TabA9Target,
        StreamProfile.AutoNative
    ];

    public ObservableCollection<DisplaySourceDescriptor> DisplaySources { get; } = [];
    public ObservableCollection<ResolutionOption> ResolutionOptions { get; } =
    [
        new("Native Tablet (Khớp màn Tablet — Khuyên dùng)", 0, 0, ResolutionSelectionMode.NativeTablet),
        new("Original Source (Giữ nguyên 1:1 nguồn Windows)", 0, 0, ResolutionSelectionMode.OriginalSource),
        new("Auto Fit (Tự động khớp tỷ lệ tối ưu)", 0, 0, ResolutionSelectionMode.AutoFit),
        new("2560 x 1600 (WQXGA 16:10)", 2560, 1600, ResolutionSelectionMode.Custom),
        new("2304 x 1440 (Gốc Galaxy Tab S9 FE 16:10)", 2304, 1440, ResolutionSelectionMode.Custom),
        new("1920 x 1200 (WUXGA 16:10)", 1920, 1200, ResolutionSelectionMode.Custom),
        new("1920 x 1080 (Full HD 16:9)", 1920, 1080, ResolutionSelectionMode.Custom),
        new("1680 x 1050 (WSXGA+ 16:10)", 1680, 1050, ResolutionSelectionMode.Custom),
        new("1600 x 900 (HD+ 16:9)", 1600, 900, ResolutionSelectionMode.Custom),
        new("1340 x 800 (Gốc Galaxy Tab A9)", 1340, 800, ResolutionSelectionMode.Custom),
        new("1280 x 800 (WXGA 16:10)", 1280, 800, ResolutionSelectionMode.Custom),
        new("1280 x 720 (HD 16:9)", 1280, 720, ResolutionSelectionMode.Custom)
    ];

    public ObservableCollection<FpsOption> FpsOptions { get; } =
    [
        new("15 FPS", 15),
        new("30 FPS", 30),
        new("60 FPS", 60)
    ];

    public ObservableCollection<BitrateOption> BitrateOptions { get; } =
    [
        new("5 Mbps", 5_000_000),
        new("10 Mbps", 10_000_000),
        new("15 Mbps", 15_000_000),
        new("20 Mbps", 20_000_000),
        new("25 Mbps", 25_000_000),
        new("30 Mbps", 30_000_000),
        new("35 Mbps", 35_000_000),
        new("40 Mbps", 40_000_000),
        new("50 Mbps", 50_000_000)
    ];

    public ObservableCollection<ScalingAlgorithmOption> ScalingAlgorithmOptions { get; } =
    [
        new("Tự động (Khuyên dùng)", VideoScalingAlgorithm.AutoAdaptive),
        new("Ưu tiên độ nét", VideoScalingAlgorithm.BicubicCatmullRom),
        new("Thu nhỏ sâu", VideoScalingAlgorithm.AreaBox),
        new("Chi tiết cao", VideoScalingAlgorithm.Lanczos2),
        new("Ưu tiên hiệu năng", VideoScalingAlgorithm.BilinearFast)
    ];

    public ObservableCollection<SharpnessLevelOption> SharpnessOptions { get; } =
    [
        new("Tắt", VideoSharpnessLevel.Off),
        new("Nhẹ", VideoSharpnessLevel.Low),
        new("Vừa", VideoSharpnessLevel.Medium),
        new("Mạnh", VideoSharpnessLevel.High)
    ];

    public ObservableCollection<EncoderSelectionOption> EncoderOptions { get; } =
    [
        new("AUTO", "Tự động (Ưu tiên phần cứng)", IsAuto: true, IsHardware: true, EncoderVendor.Unavailable)
    ];

    public ObservableCollection<CursorModeOption> CursorModeOptions { get; } =
    [
        new("Tự động (Khuyên dùng)", CursorTransportMode.Auto),
        new("Ưu tiên độ mượt", CursorTransportMode.Independent),
        new("Ưu tiên tương thích", CursorTransportMode.Embedded)
    ];

    public ObservableCollection<FramePacingOption> FramePacingOptions { get; } =
    [
        new("Tự điều chỉnh tốc độ khung hình", FramePacingMode.Adaptive),
        new("Giữ tốc độ khung hình cố định", FramePacingMode.Fixed)
    ];

    public ObservableCollection<InputModeOption> InputModeOptions { get; } =
    [
        new("Chỉ xem", RemoteInputMode.ViewOnly),
        new("Cảm ứng trực tiếp", RemoteInputMode.DirectTouch),
        new("Bàn di chuột", RemoteInputMode.Trackpad)
    ];

    public ObservableCollection<DisplayStopPolicyOption> DisplayStopPolicyOptions { get; } =
    [
        new("Khôi phục trước phiên (Mặc định)", DisplayStopPolicy.RestorePreSession),
        new("Tắt riêng Dummy Plug", DisplayStopPolicy.DisableDummyPlug),
        new("Giữ màn hình luôn hoạt động", DisplayStopPolicy.KeepAlwaysActive)
    ];

    public ObservableCollection<DisplayPositionOption> DisplayPositionOptions { get; } =
    [
        new("Ghi nhớ vị trí hiện tại", DisplayPositionPreset.RememberCurrent),
        new("Phía dưới (Căn giữa)", DisplayPositionPreset.CenteredBelowReference),
        new("Phía dưới", DisplayPositionPreset.BelowReference),
        new("Bên phải", DisplayPositionPreset.RightOfReference),
        new("Bên trái", DisplayPositionPreset.LeftOfReference),
        new("Phía trên (Căn giữa)", DisplayPositionPreset.CenteredAboveReference),
        new("Phía trên", DisplayPositionPreset.AboveReference)
    ];

    public RelayCommand SelectViewOnlyModeCommand { get; }
    public RelayCommand SelectDirectTouchModeCommand { get; }
    public RelayCommand SelectTrackpadModeCommand { get; }

    public RelayCommand RefreshDevicesCommand { get; }
    public RelayCommand RefreshDisplaysCommand { get; }
    public RelayCommand OpenTestWindowCommand { get; }
    public RelayCommand OpenImageQualityTestWindowCommand { get; }
    public RelayCommand ConnectCommand { get; }
    public RelayCommand DisconnectCommand { get; }
    public RelayCommand StartStreamingCommand { get; }
    public RelayCommand StopStreamingCommand { get; }
    public RelayCommand DiagnosticsCommand { get; }
    public RelayCommand PingTestCommand { get; }
    public RelayCommand BindDisplayCommand { get; }
    public RelayCommand UnbindDisplayCommand { get; }
    public RelayCommand SavePreferredWorkspaceCommand { get; }
    public RelayCommand PreviewDisplayChangesCommand { get; }
    public RelayCommand RecoverDisplayCommand { get; }
    public RelayCommand OpenWindowsDisplaySettingsCommand { get; }
    public RelayCommand VerifyVddPackageCommand { get; }
    public RelayCommand SaveDisplaySnapshotCommand { get; }
    public RelayCommand DryRunDisplayRecoveryCommand { get; }
    public RelayCommand OpenLevel5SetupGuideCommand { get; }
    public RelayCommand EmergencyStopInputCommand { get; }
    public RelayCommand ClearLogsCommand { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public MainViewModel()
    {
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _adbClient = new AdbClient();
        _encoderProbe = new WindowsHardwareEncoderProbe();
        _transport = new AdbReverseLoopbackTransport(_adbClient);
        _perfMonitor = new PerformanceMonitor();
        _displayCatalog = new DisplaySourceCatalog();
        _displayBackend = new WindowsDisplayConfigurationBackend();
        _displayIdentityService = new DisplayIdentityService();
        _deviceProfileStore = new DeviceProfileStore();
        _smartSnapshotService = new SmartSnapshotAndRecoveryService();
        _displayLifecycle = new SmartDisplayLifecycleManager(_displayBackend, _displayIdentityService, _smartSnapshotService);
        _displayLifecycle.LogEmitted += (_, msg) => AppendLog(msg);
        _displayLifecycle.GraceCountdownUpdated += (_, args) => RunOnUi(() => OnGraceCountdownUpdated(args.Generation, args.RemainingSeconds));
        _displayLifecycle.GracePeriodExpired += (_, gen) => _ = OnGracePeriodExpiredAsync(gen);
        InitializeTask09UiStateAndCommands();
        _selectedDisplayStopPolicy = DisplayStopPolicyOptions[0];
        _selectedDisplayPosition = DisplayPositionOptions[0];
        _streamingCoordinator = new VideoStreamingCoordinator(_transport, _perfMonitor);
        _inputController = new InputController(_transport);

        _selectedProfile = Profiles[2];
        _selectedResolution = ResolutionOptions[0];
        _selectedFps = FpsOptions[2];
        _selectedBitrate = BitrateOptions[3];
        _selectedEncoderOption = EncoderOptions[0];
        _selectedCursorModeOption = CursorModeOptions[0];
        _selectedFramePacingOption = FramePacingOptions[0];
        _selectedScalingOption = ScalingAlgorithmOptions[0];
        _selectedSharpnessOption = SharpnessOptions[0];
        _selectedInputModeOption = InputModeOptions[1]; // DirectTouch default preference
        _isTabletInputAllowed = false; // Never grant PC control before authenticated connection!
        InitializeTask09JPersistence();
        InitializeTask10Automation();

        _transport.LogEmitted += (_, msg) => AppendLog(msg);
        _transport.StateChanged += (_, st) => RunOnUi(() => ApplyTransportState(st));
        _transport.PingUpdated += (_, rtt) =>
        {
            _perfMonitor.RecordPing(rtt);
            RunOnUi(() => PingRttText = $"{rtt:0.00} ms");
        };
        _transport.RemoteDeviceInfoReceived += (_, remoteInfo) =>
        {
            RunOnUi(() =>
            {
                TabletNameText = $"{remoteInfo.Manufacturer} {remoteInfo.DeviceName}".Trim();
                TabletResolutionText = $"{remoteInfo.ScreenWidth} x {remoteInfo.ScreenHeight} @ {remoteInfo.RefreshRateHz:0.#} Hz ({remoteInfo.DensityDpi} dpi)";
                AutoSelectRecommendedProfileIfNotManual(remoteInfo.DeviceName, remoteInfo.ScreenWidth, remoteInfo.ScreenHeight);
                LoadOrCreateTabletProfileForDevice(remoteInfo.DeviceName, SelectedDevice?.Serial, remoteInfo.ScreenWidth, remoteInfo.ScreenHeight, remoteInfo.RefreshRateHz);
                RefreshImageQualityDiagnosticsText();
            });
        };
        _transport.RemoteCapabilitiesReceived += (_, remoteCaps) =>
        {
            RunOnUi(() =>
            {
                UsbTransportStatusText = $"127.0.0.1:{_transport.BoundLoopbackPort} (Đã xác thực | Android HW H.264: {(remoteCaps.SupportsHardwareH264 ? "Có" : "Không")} | Max {remoteCaps.MaxSupportedWidth}x{remoteCaps.MaxSupportedHeight})";
                RefreshImageQualityDiagnosticsText();
            });
        };
        _transport.ClientStatsReceived += (_, cStats) =>
        {
            RunOnUi(() =>
            {
                if (!_streamingCoordinator.IsStreaming)
                {
                    return; // Bỏ qua gói stats cũ đến muộn sau khi phiên phát đã kết thúc
                }
                _lastClientStats = cStats;
                if (!_flowLoggedFirstDecoded && cStats.RenderedFps > 0)
                {
                    _flowLoggedFirstDecoded = true;
                    PresentationFlowLogger.Log("FIRST_FRAME_DECODED", _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration,
                        elapsedMs: ActiveElapsedMs, detail: $"DecFps={cStats.DecodedFps:0.0} RenderFps={cStats.RenderedFps:0.0} Decoder={cStats.DecoderName}");
                }
                if (_isUiWindowHidden) return;
                LiveAndroidFpsDisplay = $"{cStats.RenderedFps:0.0} FPS";
                LiveDecodeLatencyDisplay = $"{cStats.AverageDecodeMs:0.00} ms";
                string decKind = cStats.IsHardwareDecoder ? "HW" : "SW";
                ClientPerfStatsText =
                    $"Android: Nhận {cStats.ReceivedFps:0.0} | Giải mã {cStats.DecodedFps:0.0} | Hiển thị {cStats.RenderedFps:0.0} FPS (P95 {cStats.FrameIntervalP95Ms:0.0} ms @ {cStats.DisplayRefreshHz:0.#}Hz) | " +
                    $"{cStats.DecoderName} [{decKind}] ({cStats.AverageDecodeMs:0.00} ms) | Q {cStats.QueueDepth} / Drop {cStats.DroppedFrames} | " +
                    $"RAM {cStats.AppMemoryMb:0.0} MB | Pin {cStats.BatteryPercent}% ({cStats.BatteryTempCelsius:0.0}°C)";
                RefreshImageQualityDiagnosticsText();
            });
        };

        _streamingCoordinator.LogEmitted += (_, msg) => AppendLog(msg);
        _inputController.LogEmitted += (_, msg) => AppendLog(msg);
        _inputController.StateChanged += (_, snap) =>
        {
            RunOnUi(() => ApplyInputRuntimeSnapshotToUi(snap));
        };
        _streamingCoordinator.StreamingStateChanged += (_, streaming) =>
        {
            RunOnUi(() =>
            {
                if (streaming && _streamingCoordinator.ActiveConfiguration is { } cfg)
                {
                    CurrentState = ConnectionState.Streaming;
                    SetUiState(AppUiState.Streaming);
                    string kind = cfg.IsHardwareEncoder ? "Phần cứng" : "Phần mềm";
                    StreamStatusText = $"Đang phát: {cfg.SourceName} -> {cfg.StreamWidth}x{cfg.StreamHeight} [{cfg.H264ProfileLevelSummary}] @ {cfg.Fps} FPS ({cfg.EncoderName} [{kind}])";
                }
                else
                {
                    SaveLastSessionSummaryAndClearLiveMetrics();
                    _ = _inputController.NotifyStreamStoppedAsync("Streaming state became inactive");
                    if (_transport.IsClientAuthenticated)
                    {
                        CurrentState = ConnectionState.Connected;
                        SetUiState(AppUiState.Ready);
                    }
                    else if (UiState != AppUiState.ReconnectingGracePeriod && UiState != AppUiState.RecoveryRequired)
                    {
                        SetUiState(AppUiState.Disconnected);
                    }

                    StreamStatusText = "Chưa phát hình";
                }

                RefreshImageQualityDiagnosticsText();
                RefreshDerivedUiProperties();
                RefreshCommandStates();
                NotifyTrayStateChanged();
            });
        };
        _streamingCoordinator.StatisticsUpdated += (_, hStats) =>
        {
            RunOnUi(() =>
            {
                if (!_streamingCoordinator.IsStreaming)
                {
                    return; // Bỏ qua metrics đến muộn sau khi phiên phát đã kết thúc
                }
                _lastHostStats = hStats;
                if (!_flowLoggedFirstSent && hStats.TotalFramesSent > 0)
                {
                    _flowLoggedFirstSent = true;
                    PresentationFlowLogger.Log("FIRST_FRAME_SENT", _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration,
                        elapsedMs: ActiveElapsedMs, detail: $"OutFps={hStats.OutputFps:0.0} TotalSent={hStats.TotalFramesSent} Bitrate={hStats.ActualBitrateMbps:0.00}Mbps");
                }
                if (_isUiWindowHidden) return;
                LiveHostFpsDisplay = $"{hStats.OutputFps:0.0} FPS";
                LiveBitrateDisplay = $"{hStats.ActualBitrateMbps:0.00} Mbps";
                string encTag = hStats.IsHardwareEncoder
                    ? (hStats.IsGpuPipelineActive ? "HW+GPU-ZeroReadback" : "HW")
                    : "SW";
                HostPerfStatsText =
                    $"Host: Cap {hStats.CaptureFps:0.0} | Enc {hStats.EncoderFps:0.0} | Out {hStats.OutputFps:0.0} FPS (P95 {hStats.FrameIntervalP95Ms:0.0} ms) | " +
                    $"Cap {hStats.AverageCaptureMs:0.00} / CSC {hStats.AverageScaleConvertMs:0.00} / Enc {hStats.AverageEncodeMs:0.00} ms | " +
                    $"Cursor {hStats.CursorUpdatesPerSec:0.0} Hz [{hStats.ActiveCursorMode}] | {hStats.ActualBitrateMbps:0.00} Mbps | " +
                    $"Q {hStats.QueueDepth} | Bỏ khung thô {hStats.StaleRawOverwrites} · Nghẽn truyền {hStats.TransportBackpressureDrops} · Drop encoder: chưa đo | CPU {hStats.CpuUsagePercent:0.0}% | RAM {hStats.ProcessMemoryMb:0.0} MB | {hStats.ActiveEncoderName} [{encTag}]";
                RefreshImageQualityDiagnosticsText();
            });
        };
        _streamingCoordinator.StreamingFaulted += (_, errMsg) =>
        {
            RunOnUi(async () =>
            {
                try
                {
                    await _streamingCoordinator.StopStreamingAsync("Dừng do lỗi thu/phát hình");
                    await EndVirtualDisplaySessionAsync(rollbackOnly: true);
                    CurrentState = ConnectionState.Error;
                    StreamStatusText = $"Lỗi phát hình thực tế: {errMsg}";
                    AppendLog($"LỖI PHÁT HÌNH: {errMsg}");
                }
                catch (Exception ex)
                {
                    CrashDiagnosticsService.RecordException("StreamingFaultedUiHandler", ex);
                }
            });
        };

        SystemEvents.DisplaySettingsChanged += OnSystemDisplaySettingsChanged;

        RefreshDevicesCommand = new RelayCommand(RefreshDevicesAsync, () => !IsBusy);
        RefreshDisplaysCommand = new RelayCommand(() => { RefreshDisplaySources(); return Task.CompletedTask; }, () => !IsBusy);
        OpenTestWindowCommand = new RelayCommand(
            () => { EnsureTestWindowVisible(); return Task.CompletedTask; },
            () => !IsBusy && SelectedDisplaySource?.Kind == DisplaySourceKind.SyntheticTestWindow);
        OpenImageQualityTestWindowCommand = new RelayCommand(
            () => { OpenImageQualityTestWindow(); return Task.CompletedTask; },
            () => !IsBusy);
        ConnectCommand = new RelayCommand(() => { _manualDisconnectSuppressAutoConnect = false; return ConnectAsync(); }, CanConnect);
        DisconnectCommand = new RelayCommand(() => { MarkManualDisconnect(); return DisconnectSessionAsync(); }, () => _transport.IsRunning && !IsBusy);
        StartStreamingCommand = new RelayCommand(() => { _manualStopSuppressAutoStart = false; return StartStreamingAsync(); }, CanStartStreaming);
        StopStreamingCommand = new RelayCommand(() => { MarkManualStop(); return StopStreamingUserAsync(); }, () => _streamingCoordinator.IsStreaming && !IsBusy);
        DiagnosticsCommand = new RelayCommand(RunDiagnosticsAndBenchmarkAsync, () => !IsBusy && !_streamingCoordinator.IsStreaming);
        PingTestCommand = new RelayCommand(RunQuickPingAsync, () => _transport.IsClientAuthenticated && !IsBusy);
        BindDisplayCommand = new RelayCommand(BindDisplayAsync, () => !IsBusy);
        UnbindDisplayCommand = new RelayCommand(UnbindDisplayAsync, () => !IsBusy && _displayIdentityService.LoadBinding() is not null);
        SavePreferredWorkspaceCommand = new RelayCommand(SavePreferredWorkspaceAsync, () => !IsBusy);
        PreviewDisplayChangesCommand = new RelayCommand(PreviewDisplayChangesAsync, () => !IsBusy);
        RecoverDisplayCommand = new RelayCommand(RecoverDisplayAsync, () => !IsBusy);
        OpenWindowsDisplaySettingsCommand = new RelayCommand(OpenWindowsDisplaySettingsAsync, () => !IsBusy);
        VerifyVddPackageCommand = new RelayCommand(RunVddVerificationAsync, () => !IsBusy);
        SaveDisplaySnapshotCommand = new RelayCommand(SaveBaselineDisplaySnapshotAsync, () => !IsBusy);
        DryRunDisplayRecoveryCommand = new RelayCommand(RunDryRunDisplayRecoveryAsync, () => !IsBusy);
        OpenLevel5SetupGuideCommand = new RelayCommand(OpenLevel5SetupGuideAsync, () => !IsBusy);
        SelectViewOnlyModeCommand = new RelayCommand(
            () => { SavePreferredInputMode(RemoteInputMode.ViewOnly); return _inputController.SelectControlModeUnifiedAsync(RemoteInputMode.ViewOnly, "Người dùng chọn 'Chỉ xem' trên Windows"); },
            () => !IsBusy);
        SelectDirectTouchModeCommand = new RelayCommand(
            () => { SavePreferredInputMode(RemoteInputMode.DirectTouch); return _inputController.SelectControlModeUnifiedAsync(RemoteInputMode.DirectTouch, "Người dùng chọn 'Cảm ứng trực tiếp' trên Windows"); },
            () => !IsBusy);
        SelectTrackpadModeCommand = new RelayCommand(
            () => { SavePreferredInputMode(RemoteInputMode.Trackpad); return _inputController.SelectControlModeUnifiedAsync(RemoteInputMode.Trackpad, "Người dùng chọn 'Bàn di chuột' trên Windows"); },
            () => !IsBusy);
        EmergencyStopInputCommand = new RelayCommand(
            () => _inputController.EmergencyStopInputAsync("Người dùng chuyển nhanh về 'Chỉ xem' trên Windows"),
            () => IsTabletInputAllowed || _inputController.GetSnapshot().ActiveTouchContacts > 0 || _inputController.GetSnapshot().HeldMouseButtonsMask != 0);
        ClearLogsCommand = new RelayCommand(() =>
        {
            _logRing.Clear();
            LogText = string.Empty;
            return Task.CompletedTask;
        });
    }

    private void OnSystemDisplaySettingsChanged(object? sender, EventArgs e)
    {
        RunOnUi(async () =>
        {
            if (_displayLifecycle.IsLikelySelfTriggeredDisplayChange())
            {
                AppendLog("Nhận WM_DISPLAYCHANGE do chính WiredScreen vừa cập nhật Dummy Plug — đang đồng bộ lại nguồn DXGI và tọa độ...");
            }
            else
            {
                AppendLog("Phát hiện thay đổi cấu hình màn hình Windows từ bên ngoài (WM_DISPLAYCHANGE). Đang làm mới biên màn hình và đồng bộ tọa độ...");
            }
            RefreshDisplaySources();

            if (_streamingCoordinator.IsStreaming &&
                _streamingCoordinator.ActiveConfiguration is { } activeCfg &&
                !string.IsNullOrWhiteSpace(_activeStreamingDeviceName))
            {
                ulong generation = _streamingCoordinator.CurrentStreamGeneration;
                DisplaySourceDescriptor? matched = IsVirtualDisplayMethod
                    ? await ResolveVirtualCaptureAsync(allowActivation: false)
                    : DisplaySources.FirstOrDefault(d => string.Equals(d.DeviceName, _activeStreamingDeviceName, StringComparison.OrdinalIgnoreCase));
                if (generation != _streamingCoordinator.CurrentStreamGeneration || !_streamingCoordinator.IsStreaming) return;

                if (matched is not null && matched.IsAvailable &&
                    string.Equals(matched.DeviceName, _activeStreamingDeviceName, StringComparison.OrdinalIgnoreCase))
                {
                    var updatedGeom = new DisplayInputGeometry(
                        DisplayGeneration: _streamingCoordinator.CurrentStreamGeneration,
                        SourceId: matched.Id,
                        SourceName: matched.DisplayName,
                        SourceKind: matched.Kind,
                        VirtualDesktopLeft: matched.DesktopLeft,
                        VirtualDesktopTop: matched.DesktopTop,
                        SourceWidth: matched.Width,
                        SourceHeight: matched.Height,
                        StreamWidth: activeCfg.StreamWidth,
                        StreamHeight: activeCfg.StreamHeight,
                        CodedWidth: activeCfg.CodedWidth,
                        CodedHeight: activeCfg.CodedHeight,
                        DpiScalePercent: matched.DpiScalePercent,
                        Orientation: matched.Orientation);

                    await _inputController.NotifyDisplayGeometryChangedAsync(updatedGeom, "WM_DISPLAYCHANGE");
                }
                else
                {
                    await _inputController.NotifyStreamStoppedAsync("Selected display source unavailable after WM_DISPLAYCHANGE");
                    if (IsVirtualDisplayMethod && generation == _streamingCoordinator.CurrentStreamGeneration)
                    {
                        await _streamingCoordinator.StopStreamingAsync("Màn hình ảo đã liên kết không còn đúng output.");
                        await EndVirtualDisplaySessionAsync(rollbackOnly: true);
                        await RefreshVirtualDisplayCommandAsync();
                    }
                }
            }
            else
            {
                await _inputController.NotifyStreamStoppedAsync("Windows display topology changed while idle");
            }
        });
    }

    public ConnectionState CurrentState
    {
        get => _currentState;
        private set
        {
            if (_currentState != value)
            {
                _currentState = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StateDisplayText));
                RefreshCommandStates();
            }
        }
    }

    public string StateDisplayText => UiPresentationMapper.FriendlyState(CurrentState);

    public AndroidDeviceInfo? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (!Equals(_selectedDevice, value))
            {
                _selectedDevice = value;
                OnPropertyChanged();
                UpdateSelectedDeviceSummary();
                RefreshCommandStates();
                OnPropertyChanged(nameof(IsCurrentDeviceTrusted));
                NotifyTrayStateChanged();
            }
        }
    }

    public StreamProfile SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (!Equals(_selectedProfile, value))
            {
                _selectedProfile = value;
                if (!_suppressProfileManualFlag)
                {
                    _userManuallySelectedProfile = true;
                }
                OnPropertyChanged();
                OnPropertyChanged(nameof(ProfileSummaryText));
                SaveActiveTabletPrefs(t => t.ProfileId = value.Id);
                AppendLog($"Đã chọn cấu hình: {value.DisplayName}");
                NotifyTrayStateChanged();
            }
        }
    }

    private void AutoSelectRecommendedProfileIfNotManual(string? modelOrName, int? width, int? height)
    {
        StreamProfile recommended = StreamProfile.RecommendForDevice(modelOrName, width, height);

        if (!_userManuallySelectedProfile)
        {
            StreamProfile? match = Profiles.FirstOrDefault(p => string.Equals(p.Id, recommended.Id, StringComparison.OrdinalIgnoreCase));
            if (match is not null && !Equals(_selectedProfile, match))
            {
                _suppressProfileManualFlag = true;
                try
                {
                    SelectedProfile = match;
                    AppendLog($"Tự động đề xuất profile phù hợp với thiết bị '{modelOrName}': {match.DisplayName} (không thay đổi độ phân giải màn hình Windows).");
                }
                finally
                {
                    _suppressProfileManualFlag = false;
                }
            }
        }

        if (!_userManuallySelectedBitrate && recommended.InitialBitrateBps > 0)
        {
            BitrateOption? brMatch = BitrateOptions.FirstOrDefault(b => b.BitrateBps == recommended.InitialBitrateBps);
            if (brMatch is not null && !Equals(_selectedBitrate, brMatch))
            {
                _suppressBitrateManualFlag = true;
                try
                {
                    SelectedBitrate = brMatch;
                    AppendLog($"Tự động đề xuất Bitrate tối ưu cho '{modelOrName}': {brMatch.DisplayName}.");
                }
                finally
                {
                    _suppressBitrateManualFlag = false;
                }
            }
        }
    }

    public DisplaySourceDescriptor? SelectedDisplaySource
    {
        get => _selectedDisplaySource;
        set
        {
            if (!Equals(_selectedDisplaySource, value))
            {
                _selectedDisplaySource = value;
                OnPropertyChanged();
                if (value is not null)
                {
                    if (value.Kind != DisplaySourceKind.SyntheticTestWindow && _testWindow is not null)
                    {
                        CloseTestWindowIfOpen();
                    }

                    if (!value.IsAvailable)
                    {
                        StreamStatusText = $"Nguồn '{value.DisplayName}' chưa khả dụng: {value.StatusReason}";
                    }
                    else if (!_streamingCoordinator.IsStreaming)
                    {
                        StreamStatusText = $"Đã chọn nguồn: {value.DisplayName}";
                    }
                }
                RefreshImageQualityDiagnosticsText();
                RefreshDerivedUiProperties();
                RefreshCommandStates();
                NotifyTrayStateChanged();
                EvaluatePendingAutoStart("DisplaySourceChanged");
            }
        }
    }

    public ResolutionOption SelectedResolution
    {
        get => _selectedResolution;
        set
        {
            if (!Equals(_selectedResolution, value) && value is not null)
            {
                _selectedResolution = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ProfileSummaryText));
                SaveActiveTabletPrefs(t => { t.ResolutionMode = value.Mode; t.CustomWidth = value.Width; t.CustomHeight = value.Height; t.QualityPreset = ImageQualityPreset.Custom; });
                if (!_suppressAutoSave) QualityPreset = ImageQualityPreset.Custom;
                RefreshImageQualityDiagnosticsText();
                RefreshDerivedUiProperties();
            }
        }
    }

    public FpsOption SelectedFps
    {
        get => _selectedFps;
        set
        {
            if (Equals(_selectedFps, value) || value is null) return;
            _selectedFps = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ProfileSummaryText));
            SaveActiveTabletPrefs(t => { t.Fps = value.Fps; t.QualityPreset = ImageQualityPreset.Custom; });
            if (!_suppressAutoSave) QualityPreset = ImageQualityPreset.Custom;
            RefreshDerivedUiProperties();
        }
    }

    public BitrateOption SelectedBitrate
    {
        get => _selectedBitrate;
        set
        {
            if (!Equals(_selectedBitrate, value) && value is not null)
            {
                _selectedBitrate = value;
                if (!_suppressBitrateManualFlag)
                {
                    _userManuallySelectedBitrate = true;
                }
                OnPropertyChanged();
                OnPropertyChanged(nameof(ProfileSummaryText));
                SaveActiveTabletPrefs(t => { t.BitrateBps = value.BitrateBps; t.QualityPreset = ImageQualityPreset.Custom; });
                if (!_suppressAutoSave) QualityPreset = ImageQualityPreset.Custom;
            }
        }
    }

    public ScalingAlgorithmOption SelectedScalingOption
    {
        get => _selectedScalingOption;
        set
        {
            if (!Equals(_selectedScalingOption, value) && value is not null)
            {
                _selectedScalingOption = value;
                OnPropertyChanged();
                SaveActiveTabletPrefs(t => { t.ScalingAlgorithm = value.Algorithm; t.QualityPreset = ImageQualityPreset.Custom; });
                if (!_suppressAutoSave) QualityPreset = ImageQualityPreset.Custom;
                _streamingCoordinator.UpdateLiveImageQualityOptions(value.Algorithm, _selectedSharpnessOption.Level);
                RefreshImageQualityDiagnosticsText();
            }
        }
    }

    public SharpnessLevelOption SelectedSharpnessOption
    {
        get => _selectedSharpnessOption;
        set
        {
            if (!Equals(_selectedSharpnessOption, value) && value is not null)
            {
                _selectedSharpnessOption = value;
                OnPropertyChanged();
                SaveActiveTabletPrefs(t => { t.SharpnessLevel = value.Level; t.SharpeningEnabled = value.Level != VideoSharpnessLevel.Off; });
                _streamingCoordinator.UpdateLiveImageQualityOptions(_selectedScalingOption.Algorithm, value.Level);
                RefreshImageQualityDiagnosticsText();
            }
        }
    }

    public EncoderSelectionOption SelectedEncoderOption
    {
        get => _selectedEncoderOption;
        set
        {
            if (Equals(_selectedEncoderOption, value) || value is null) return;
            _selectedEncoderOption = value;
            OnPropertyChanged();
            if (!_suppressAutoSave) _userSettings.Update(s => s.PreferredEncoderId = value.Id);
        }
    }

    public CursorModeOption SelectedCursorModeOption
    {
        get => _selectedCursorModeOption;
        set
        {
            if (Equals(_selectedCursorModeOption, value) || value is null) return;
            _selectedCursorModeOption = value;
            OnPropertyChanged();
            SaveActiveTabletPrefs(t => t.CursorMode = value.Mode);
        }
    }

    public FramePacingOption SelectedFramePacingOption
    {
        get => _selectedFramePacingOption;
        set
        {
            if (Equals(_selectedFramePacingOption, value) || value is null) return;
            _selectedFramePacingOption = value;
            OnPropertyChanged();
            SaveActiveTabletPrefs(t => t.AdaptiveFps = value.Mode == FramePacingMode.Adaptive);
        }
    }

    // BUG 01/02 FIX (Task 09J.1): UI selection reflects PreferredInputMode (persisted user choice),
    // never runtime authorization (_isTabletInputAllowed). Runtime security still blocks actual input
    // until an authenticated streaming session is active.
    public bool IsViewOnlySelected => _preferredInputMode == RemoteInputMode.ViewOnly;
    public bool IsDirectTouchSelected => _preferredInputMode == RemoteInputMode.DirectTouch;
    public bool IsTrackpadSelected => _preferredInputMode == RemoteInputMode.Trackpad;

    public bool IsInputDiagnosticsEnabled
    {
        get => _isInputDiagnosticsEnabled;
        set
        {
            if (_isInputDiagnosticsEnabled != value)
            {
                _isInputDiagnosticsEnabled = value;
                _inputController.IsDiagnosticsEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsTabletInputAllowed
    {
        get => _isTabletInputAllowed;
        set
        {
            if (_isTabletInputAllowed != value)
            {
                _isTabletInputAllowed = value;
                OnPropertyChanged();
                RaiseSegmentedModePropertiesChanged();
                RefreshCommandStates();
                if (!_suppressInputControlFeedback)
                {
                    _ = _inputController.SetHostInputPermissionAsync(value, "Thay đổi quyền điều khiển");
                }
            }
        }
    }

    public InputModeOption SelectedInputModeOption
    {
        get => _selectedInputModeOption;
        set
        {
            if (!Equals(_selectedInputModeOption, value) && value is not null)
            {
                _selectedInputModeOption = value;
                OnPropertyChanged();
                RaiseSegmentedModePropertiesChanged();
                if (!_suppressInputControlFeedback)
                {
                    _ = _inputController.SelectControlModeUnifiedAsync(value.Mode, "Người dùng chọn chế độ trên Windows");
                }
            }
        }
    }

    private void RaiseSegmentedModePropertiesChanged()
    {
        OnPropertyChanged(nameof(IsViewOnlySelected));
        OnPropertyChanged(nameof(IsDirectTouchSelected));
        OnPropertyChanged(nameof(IsTrackpadSelected));
        OnPropertyChanged(nameof(QuickControlValue));
    }

    public string InputControllingDeviceText { get => _inputControllingDeviceText; private set { _inputControllingDeviceText = value; OnPropertyChanged(); } }
    public string InputStatusText { get => _inputStatusText; private set { _inputStatusText = value; OnPropertyChanged(); } }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (_isBusy != value)
            {
                _isBusy = value;
                OnPropertyChanged();
                RefreshCommandStates();
            }
        }
    }

    public string AdbStatusText { get => _adbStatusText; private set { _adbStatusText = value; OnPropertyChanged(); } }
    public string GpuInfoText { get => _gpuInfoText; private set { _gpuInfoText = value; OnPropertyChanged(); } }
    public string EncoderInfoText { get => _encoderInfoText; private set { _encoderInfoText = value; OnPropertyChanged(); } }
    public string TabletNameText { get => _tabletNameText; private set { _tabletNameText = value; OnPropertyChanged(); } }
    public string TabletResolutionText { get => _tabletResolutionText; private set { _tabletResolutionText = value; OnPropertyChanged(); } }
    public string UsbTransportStatusText { get => _usbTransportStatusText; private set { _usbTransportStatusText = value; OnPropertyChanged(); } }
    public string PingRttText { get => _pingRttText; private set { _pingRttText = value; OnPropertyChanged(); } }
    public string BenchmarkSummaryText { get => _benchmarkSummaryText; private set { _benchmarkSummaryText = value; OnPropertyChanged(); } }
    public string StreamStatusText { get => _streamStatusText; private set { _streamStatusText = value; OnPropertyChanged(); } }
    public string HostPerfStatsText { get => _hostPerfStatsText; private set { _hostPerfStatsText = value; OnPropertyChanged(); } }
    public string ClientPerfStatsText { get => _clientPerfStatsText; private set { _clientPerfStatsText = value; OnPropertyChanged(); } }
    public string ImageQualityDiagnosticsText { get => _imageQualityDiagnosticsText; private set { _imageQualityDiagnosticsText = value; OnPropertyChanged(); } }
    public string VirtualDriverStatusText { get => _virtualDriverStatusText; private set { _virtualDriverStatusText = value; OnPropertyChanged(); } }
    public string Level5ReadinessBadgeText { get => _level5ReadinessBadgeText; private set { _level5ReadinessBadgeText = value; OnPropertyChanged(); } }
    public string Level5DetailsText { get => _level5DetailsText; private set { _level5DetailsText = value; OnPropertyChanged(); } }
    public string SmartDisplayBadgeText { get => _smartDisplayBadgeText; private set { _smartDisplayBadgeText = value; OnPropertyChanged(); } }
    public string SmartDisplayDetailsText { get => _smartDisplayDetailsText; private set { _smartDisplayDetailsText = value; OnPropertyChanged(); } }
    public string TabletProfileSummaryText { get => _tabletProfileSummaryText; private set { _tabletProfileSummaryText = value; OnPropertyChanged(); } }

    public bool IsAutoManageDisplayEnabled
    {
        get => _isAutoManageDisplayEnabled;
        set
        {
            if (_isAutoManageDisplayEnabled == value) return;
            if (_suppressSmartDisplayFeedback)
            {
                _isAutoManageDisplayEnabled = value;
                OnPropertyChanged();
                return;
            }

            if (value)
            {
                DisplayIdentityBinding? binding = _displayIdentityService.LoadBinding();
                if (binding is null)
                {
                    AppendLog("[Quản lý màn hình] Chưa thể bật 'Quản lý tự động': hãy nhấn 'Liên kết màn hình' để xác nhận đúng Dummy Plug trước.");
                    OnPropertyChanged();
                    return;
                }

                SmartDisplaySnapshot? snap = _smartSnapshotService.LoadSnapshot(DisplaySnapshotKind.PreSession)
                    ?? _smartSnapshotService.LoadSnapshot(DisplaySnapshotKind.NormalWorkspace);
                if (snap is null || !_smartSnapshotService.ValidateSnapshot(snap, out _))
                {
                    var freshSnap = _displayBackend.CaptureSnapshot(DisplaySnapshotKind.NormalWorkspace, _smartSnapshotService.MachineFingerprint);
                    if (!_smartSnapshotService.TrySaveSnapshotAtomic(freshSnap, out _, out string snapMsg))
                    {
                        AppendLog($"[Quản lý màn hình] Chưa thể bật 'Quản lý tự động': {snapMsg}");
                        OnPropertyChanged();
                        return;
                    }
                    AppendLog($"[Quản lý màn hình] {snapMsg}");
                }

                DisplayActivationPlan val = _displayLifecycle.BuildActivationPlan(enableTarget: true, _activeTabletProfile, _selectedDisplayPosition.Preset);
                if (!val.ValidationPassed)
                {
                    AppendLog($"[Quản lý màn hình] Validation thất bại — chưa thể bật 'Quản lý tự động': {val.Summary}");
                    OnPropertyChanged();
                    return;
                }
            }

            _isAutoManageDisplayEnabled = value;
            OnPropertyChanged();
            PersistActiveTabletProfileDisplayPrefs();
            if (!_suppressAutoSave) _userSettings.Update(s => s.AutoManageDisplay = value);
            AppendLog(value
                ? "[Quản lý màn hình] Đã BẬT 'Quản lý tự động' cho Dummy Plug đã liên kết (chỉ áp dụng khi Start/Stop Streaming)."
                : "[Quản lý màn hình] Đã TẮT 'Quản lý tự động' — WiredScreen sẽ giữ nguyên cấu hình màn hình Windows.");
        }
    }

    public DisplayStopPolicyOption SelectedDisplayStopPolicy
    {
        get => _selectedDisplayStopPolicy;
        set
        {
            if (Equals(_selectedDisplayStopPolicy, value) || value is null) return;
            if (!_suppressSmartDisplayFeedback && value.Policy == DisplayStopPolicy.DisableDummyPlug)
            {
                var confirm = MessageBox.Show(
                    "Chính sách 'Tắt riêng Dummy Plug' sẽ ngắt màn hình Dummy Plug khỏi desktop Windows sau mỗi lần dừng phát hình (kể cả nếu nó đang bật trước khi mở app).\n\n" +
                    "Màn hình chính và màn hình phụ vật lý còn lại tuyệt đối KHÔNG bị ảnh hưởng.\n\nBạn có xác nhận dùng chính sách này?",
                    "Xác nhận chính sách tắt Dummy Plug",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.Yes)
                {
                    OnPropertyChanged();
                    return;
                }
            }

            _selectedDisplayStopPolicy = value;
            OnPropertyChanged();
            PersistActiveTabletProfileDisplayPrefs(disableConfirmed: value.Policy == DisplayStopPolicy.DisableDummyPlug);
            if (!_suppressAutoSave) _userSettings.Update(s => s.StopPolicy = value.Policy);
        }
    }

    public DisplayPositionOption SelectedDisplayPosition
    {
        get => _selectedDisplayPosition;
        set
        {
            if (Equals(_selectedDisplayPosition, value) || value is null) return;
            _selectedDisplayPosition = value;
            OnPropertyChanged();
            PersistActiveTabletProfileDisplayPrefs();
            if (!_suppressAutoSave) _userSettings.Update(s => s.PositionPreset = value.Preset);
        }
    }

    public string LogText { get => _logText; private set { _logText = value; OnPropertyChanged(); } }

    private CancellationTokenSource? _startupCts;

    public async Task InitializeAsync(bool autoConnectUsb = false)
    {
        // UI-First Startup (Task 09I): keep UI interactive (do NOT set IsBusy=true) while background tasks run.
        _startupCts?.Cancel();
        _startupCts = new CancellationTokenSource();
        var ct = _startupCts.Token;

        CurrentState = ConnectionState.Initializing;
        StartupPerformanceLogger.Mark("INIT_ASYNC_START");
        string exePath = Environment.ProcessPath ?? AppContext.BaseDirectory;
        string buildStamp = File.Exists(exePath)
            ? File.GetLastWriteTime(exePath).ToString("yyyy-MM-dd HH:mm:ss")
            : "N/A";
        string asmVer = typeof(MainViewModel).Assembly.GetName().Version?.ToString() ?? "0.9.0.0";
        AppendLog($"Khởi động WiredScreen Host v0.9.0 (Asm={asmVer}, Built={buildStamp}, PID={Environment.ProcessId})...");

        // Load lightweight local policy & recovery marker off the heavy probe path.
        PreloadSavedDisplayLifecyclePolicyAtStartup();
        DisplayIdentityBinding? startupBinding = _displayIdentityService.LoadBinding();
        DisplayLifecycleFileLogger.Write("STARTUP", $"Version=0.9.0 BindingLoaded={startupBinding is not null} AutoManagement={_isAutoManageDisplayEnabled} StopPolicy={_selectedDisplayStopPolicy.Policy}");
        CrashRecoveryMarker? pendingMarker = _smartSnapshotService.LoadPendingCrashRecoveryMarker();
        if (pendingMarker is not null && !SmartSnapshotAndRecoveryService.IsMarkerProcessStillAlive(pendingMarker))
        {
            AppendLog($"[Khôi phục màn hình] Phiên trước kết thúc bất thường ({pendingMarker.Reason}). Nhấn 'Khôi phục màn hình' để kiểm tra an toàn.");
        }
        StartupPerformanceLogger.Mark("LOCAL_SETTINGS_LOADED");

        if (CrashDiagnosticsService.WasPreviousSessionAbortedDuringStreamInit)
        {
            AppendLog($"[Khôi phục an toàn] Phiên trước dừng đột ngột tại [{CrashDiagnosticsService.PreviousAbortedStageSummary}]. Đã bật chế độ an toàn.");
        }

        // Run independent discovery tasks in parallel off the UI thread so the user can open Settings immediately.
        var displayTask = Task.Run(() =>
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var sources = _displayCatalog.RefreshSources();
                var displays = _displayBackend.QueryAllDisplays();
                StartupPerformanceLogger.Mark("DISPLAY_DISCOVERY_DONE", $"{sw.ElapsedMilliseconds}ms, sources={sources.Count}");
                return (sources, displays);
            }
            catch
            {
                return ((IReadOnlyList<DisplaySourceDescriptor>)[], (IReadOnlyList<ManagedDisplayInfo>)[]);
            }
        }, ct);

        var virtualDisplayTask = RefreshVirtualDisplayCommandAsync();
        var adbAndDeviceTask = Task.Run(async () =>
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                string adbVer = await _adbClient.GetAdbVersionAsync(ct).ConfigureAwait(false);
                StartupPerformanceLogger.Mark("ADB_CHECK_DONE", $"{sw.ElapsedMilliseconds}ms");
                RunOnUi(() =>
                {
                    AdbStatusText = string.IsNullOrWhiteSpace(_adbClient.ResolvedAdbPath)
                        ? "Không tìm thấy công cụ kết nối USB"
                        : $"Sẵn sàng ({adbVer})";
                });
                if (!ct.IsCancellationRequested)
                {
                    await RefreshDevicesAsync().ConfigureAwait(false);
                    StartupPerformanceLogger.Mark("DEVICE_DISCOVERY_DONE", $"{sw.ElapsedMilliseconds}ms");
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { AppendLog($"Không kiểm tra được kết nối USB: {ex.Message}"); }
        }, ct);

        var encoderTask = Task.Run(async () =>
        {
            try
            {
                var cached = EncoderProbeCache.TryLoadFresh();
                if (cached is not null)
                {
                    StartupPerformanceLogger.Mark("ENCODER_CACHE_HIT", cached.RecommendedEncoder?.Name ?? "none");
                    ApplyHardwareProbeReport(cached);
                    return;
                }

                var sw = System.Diagnostics.Stopwatch.StartNew();
                var report = await _encoderProbe.ProbeSystemAsync(1340, 800, ct).ConfigureAwait(false);
                EncoderProbeCache.Save(report);
                StartupPerformanceLogger.Mark("ENCODER_PROBE_DONE", $"{sw.ElapsedMilliseconds}ms, rec={report.RecommendedEncoder?.Name}");
                if (!ct.IsCancellationRequested)
                {
                    ApplyHardwareProbeReport(report);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { AppendLog($"Không kiểm tra được bộ mã hóa video: {ex.Message}"); }
        }, ct);

        try
        {
            await displayTask.ConfigureAwait(true);
            if (!ct.IsCancellationRequested)
            {
                if (IsVirtualDisplayMethod)
                    await virtualDisplayTask;
                else
                    RefreshDisplaySources();
                _displayDiscoveryCompleted = true;
                PresentationFlowLogger.Log("DISPLAY_DISCOVERY_COMPLETED", _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration,
                    detail: $"Sources={DisplaySources.Count} Selected='{SelectedDisplaySource?.DisplayName}' Avail={SelectedDisplaySource?.IsAvailable}");
                EvaluatePendingAutoStart("DisplayDiscoveryDone");
            }
            await Task.WhenAll(adbAndDeviceTask, encoderTask, virtualDisplayTask).ConfigureAwait(true);
            StartupPerformanceLogger.FlushSession("OK");
        }
        catch (OperationCanceledException)
        {
            StartupPerformanceLogger.FlushSession("CANCELLED");
        }
        catch (Exception ex)
        {
            CurrentState = ConnectionState.Error;
            AppendLog($"Lỗi khởi tạo hệ thống: {ex.Message}");
            StartupPerformanceLogger.FlushSession($"ERROR:{ex.GetType().Name}");
        }

        if (!ct.IsCancellationRequested && (autoConnectUsb || AutoPresentOnUsb))
        {
            await HandleUsbTopologyEventAsync(PresentationTrigger.ApplicationStartup);
        }
        else if (!ct.IsCancellationRequested)
        {
            EvaluatePendingAutoStart("StartupInitDone");
        }
    }

    private void ApplyHardwareProbeReport(HardwareDiagnosticsReport report)
    {
        RunOnUi(() =>
        {
            _lastHwReport = report;
            if (report.Gpus.Count > 0)
            {
                GpuAdapterInfo primaryGpu = report.Gpus[0];
                GpuInfoText = $"{primaryGpu.Name} ({primaryGpu.DedicatedMemoryMb} MB)";
            }
            else
            {
                GpuInfoText = "Không phát hiện GPU phần cứng";
            }

            while (EncoderOptions.Count > 1)
            {
                EncoderOptions.RemoveAt(EncoderOptions.Count - 1);
            }

            foreach (EncoderProbeItem enc in report.Encoders.Where(e => e.CanEncodeTargetFrame))
            {
                string tag = enc.IsHardware ? "Phần cứng" : "Phần mềm dự phòng";
                EncoderOptions.Add(new EncoderSelectionOption(enc.Name, $"{enc.Name} ({tag})", IsAuto: false, enc.IsHardware, enc.Vendor));
            }

            if (report.RecommendedEncoder is not null)
            {
                EncoderProbeItem rec = report.RecommendedEncoder;
                string kind = rec.IsHardware ? "Phần cứng" : "Phần mềm";
                EncoderInfoText = $"{rec.Name} ({kind}) — {rec.AverageFrameEncodeMs:0.00} ms/khung";
            }
            else
            {
                EncoderInfoText = "Chưa có bộ mã hóa khả dụng";
            }
        });
    }

    public void RefreshDisplaySources()
    {
        string? prevId = SelectedDisplaySource?.Id;
        IReadOnlyList<DisplaySourceDescriptor> sources = _displayCatalog.RefreshSources();

        if (IsVirtualDisplayMethod)
        {
            // Capture refresh must not select an unrelated output while the target is switching.
            if (!_isShuttingDown)
                _ = RefreshVirtualDisplayCommandAsync();
            return;
        }

        if (ExperimentalDisplayMethod.Method == DisplayMethod.PhysicalMirror)
            sources = sources.Where(s => s.Kind == DisplaySourceKind.PhysicalMonitor ||
                s.Kind is DisplaySourceKind.SyntheticTestPattern or DisplaySourceKind.SyntheticTestWindow).ToArray();

        DisplaySources.Clear();
        foreach (DisplaySourceDescriptor s in sources)
        {
            DisplaySources.Add(s);
        }
        RebuildUserDisplaySources();

        // Task 08 (Phase 09): KHÔNG chạy kiểm tra legacy Virtual Display Driver 26.12.3 trên giao diện chính khi khởi động.
        RefreshSmartDisplayStatus();

        // Task 08B (BUG B): Khi đã liên kết Dummy Plug, TUYỆT ĐỐI ưu tiên chọn đúng màn hình đã liên kết
        // (hoặc mục chờ kích hoạt khi Inactive / mục khóa an toàn khi NotFound), KHÔNG tự fallback sang Primary Monitor!
        DisplayIdentityBinding? bound = _displayIdentityService.LoadBinding();
        DisplayIdentityMatchResult boundMatch = DisplayIdentityService.MatchBoundDisplay(bound, _displayBackend.QueryAllDisplays());
        DisplaySourceDescriptor? preferredLinkedSource = null;

        if (bound is not null && IsDummyPlugMethod)
        {
            if (boundMatch.IsSafeForAutomation && boundMatch.MatchedDisplay is { } matchedDisp)
            {
                if (matchedDisp.ConnectionState == DisplayConnectionState.Active && !string.IsNullOrWhiteSpace(matchedDisp.GdiDeviceName))
                {
                    // Đổi nhãn thành tên thân thiện rõ ràng: "UGREEN — Màn hình mở rộng đã liên kết"
                    int idx = -1;
                    for (int i = 0; i < DisplaySources.Count; i++)
                    {
                        if (string.Equals(DisplaySources[i].DeviceName, matchedDisp.GdiDeviceName, StringComparison.OrdinalIgnoreCase))
                        {
                            idx = i;
                            break;
                        }
                    }

                    if (idx >= 0)
                    {
                        DisplaySourceDescriptor existing = DisplaySources[idx];
                        string linkedLabel = $"{matchedDisp.FriendlyName} — Màn hình mở rộng đã liên kết ({matchedDisp.Width}x{matchedDisp.Height} · {matchedDisp.RefreshRateHz:0.#} Hz)";
                        DisplaySourceDescriptor renamed = existing with { DisplayName = linkedLabel };
                        DisplaySources[idx] = renamed;
                        preferredLinkedSource = renamed;
                    }
                }
                else if (matchedDisp.ConnectionState == DisplayConnectionState.InactiveConnected)
                {
                    int w = matchedDisp.NativeWidth > 0 ? matchedDisp.NativeWidth : Math.Max(1280, bound.LastKnownWidth);
                    int h = matchedDisp.NativeHeight > 0 ? matchedDisp.NativeHeight : Math.Max(800, bound.LastKnownHeight);
                    double hz = bound.LastKnownRefreshRateHz > 0 ? bound.LastKnownRefreshRateHz : 60.0;
                    var inactiveItem = new DisplaySourceDescriptor(
                        Id: $"LINKED_DUMMY:{bound.DisplayFingerprintSha256[..Math.Min(10, bound.DisplayFingerprintSha256.Length)]}",
                        DisplayName: $"{matchedDisp.FriendlyName} — Đã liên kết (Sẵn sàng kích hoạt)",
                        Kind: DisplaySourceKind.PhysicalMonitor,
                        DeviceName: string.Empty,
                        IsPrimary: false,
                        IsAvailable: true,
                        Width: w,
                        Height: h,
                        DesktopLeft: bound.LastKnownPositionX,
                        DesktopTop: bound.LastKnownPositionY,
                        RefreshRateHz: (int)Math.Round(hz),
                        DpiScalePercent: 100,
                        Orientation: DisplayOrientationKind.Landscape,
                        StatusReason: "Đang tắt (Inactive) — Sẽ tự động kích hoạt khi nhấn Bắt đầu phát hình.");
                    DisplaySources.Insert(0, inactiveItem);
                    preferredLinkedSource = inactiveItem;
                }
            }
            else if (_isAutoManageDisplayEnabled)
            {
                var missingItem = new DisplaySourceDescriptor(
                    Id: "LINKED_DUMMY:UNAVAILABLE",
                    DisplayName: $"Không tìm thấy màn hình '{bound.FriendlyName}' đã liên kết",
                    Kind: DisplaySourceKind.PhysicalMonitor,
                    DeviceName: string.Empty,
                    IsPrimary: false,
                    IsAvailable: false,
                    Width: Math.Max(1280, bound.LastKnownWidth),
                    Height: Math.Max(800, bound.LastKnownHeight),
                    DesktopLeft: 0,
                    DesktopTop: 0,
                    RefreshRateHz: 60,
                    DpiScalePercent: 100,
                    Orientation: DisplayOrientationKind.Landscape,
                    StatusReason: boundMatch.Reason);
                DisplaySources.Insert(0, missingItem);
                preferredLinkedSource = missingItem;
            }
        }

        if (_isAutoManageDisplayEnabled && preferredLinkedSource is not null)
        {
            SelectedDisplaySource = preferredLinkedSource;
        }
        else
        {
            SelectedDisplaySource = preferredLinkedSource
                ?? DisplaySources.FirstOrDefault(s => s.Id == prevId && s.IsAvailable)
                ?? DisplaySources.FirstOrDefault(s => s.Kind == DisplaySourceKind.PhysicalMonitor && s.IsPrimary && s.IsAvailable)
                ?? DisplaySources.FirstOrDefault(s => s.IsAvailable);
        }

        AppendLog($"Đã cập nhật {DisplaySources.Count} nguồn hiển thị (Đang chọn: {SelectedDisplaySource?.DisplayName ?? "N/A"}).");
    }

    private void CloseTestWindowIfOpen()
    {
        if (_testWindow is not null)
        {
            SyntheticTestWindow win = _testWindow;
            _testWindow = null;
            win.Close();
        }
    }

    private nint EnsureTestWindowVisible()
    {
        if (_testWindow is null || !_testWindow.IsLoaded)
        {
            _testWindow = new SyntheticTestWindow();
            _testWindow.Closed += (_, _) => _testWindow = null;
            _testWindow.Show();
        }
        else
        {
            if (_testWindow.WindowState == WindowState.Minimized)
            {
                _testWindow.WindowState = WindowState.Normal;
            }

            _testWindow.Activate();
        }

        return _testWindow.Hwnd;
    }

    private void OpenImageQualityTestWindow()
    {
        if (_imageQualityTestWindow is null || !_imageQualityTestWindow.IsLoaded)
        {
            _imageQualityTestWindow = new ImageQualityTestWindow
            {
                TargetMonitorHint = SelectedDisplaySource
            };
            _imageQualityTestWindow.Closed += (_, _) => _imageQualityTestWindow = null;
            _imageQualityTestWindow.Show();
            AppendLog("Đã mở Bảng kiểm thử Chất lượng Hình ảnh & Độ nét văn bản (Phase 08). Nhấn 'Đưa sang Dummy Plug' trong cửa sổ test để so sánh trực tiếp trên Tablet.");
        }
        else
        {
            _imageQualityTestWindow.TargetMonitorHint = SelectedDisplaySource;
            if (_imageQualityTestWindow.WindowState == WindowState.Minimized)
            {
                _imageQualityTestWindow.WindowState = WindowState.Normal;
            }
            _imageQualityTestWindow.Activate();
        }
    }

    public async Task RefreshDevicesAsync()
    {
        if (_transport.IsRunning)
        {
            AppendLog("Đang duy trì phiên kết nối hiện tại. Hãy Ngắt kết nối trước khi đổi thiết bị.");
            return;
        }

        await RunOnUiActionAsync(() => IsBusy = true).ConfigureAwait(false);
        try
        {
            IReadOnlyList<AndroidDeviceInfo> found = await _adbClient.GetConnectedUsbDevicesAsync().ConfigureAwait(false);
            await RunOnUiActionAsync(() =>
            {
                string? prevSerial = SelectedDevice?.Serial;
                Devices.Clear();
                foreach (AndroidDeviceInfo d in found)
                {
                    Devices.Add(d);
                }

                if (Devices.Count == 0)
                {
                    SelectedDevice = null;
                    TabletNameText = "Không phát hiện thiết bị USB";
                    TabletResolutionText = "—";
                    UsbTransportStatusText = "Đang chờ cắm cáp USB & bật USB Debugging";
                    CurrentState = ConnectionState.WaitingForDevice;
                    if (!_transport.IsRunning && UiState != AppUiState.ReconnectingGracePeriod && UiState != AppUiState.RecoveryRequired)
                    {
                        SetUiState(AppUiState.Disconnected);
                    }
                    return;
                }

                AndroidDeviceInfo? preferred = Devices.FirstOrDefault(d => d.Serial == prevSerial)
                    ?? Devices.FirstOrDefault(d =>
                        d.Model.Contains("Tab", StringComparison.OrdinalIgnoreCase) ||
                        d.Model.Contains("SM-X", StringComparison.OrdinalIgnoreCase) ||
                        d.Model.Contains("Samsung", StringComparison.OrdinalIgnoreCase));

                if (preferred is null && Devices.Count == 1)
                {
                    preferred = Devices[0];
                }

                SelectedDevice = preferred;

                if (SelectedDevice is null)
                {
                    TabletNameText = $"Phát hiện {Devices.Count} thiết bị — Hãy chọn thủ công đúng máy tính bảng";
                    CurrentState = ConnectionState.DeviceDetected;
                    if (!_transport.IsRunning) SetUiState(AppUiState.Disconnected);
                }
                else if (SelectedDevice.IsUnauthorized)
                {
                    CurrentState = ConnectionState.DeviceUnauthorized;
                    UsbTransportStatusText = "Chờ xác nhận hộp thoại RSA USB Debugging trên màn hình tablet";
                    if (!_transport.IsRunning) SetUiState(AppUiState.Disconnected);
                }
                else
                {
                    CurrentState = ConnectionState.DeviceDetected;
                    UsbTransportStatusText = "Sẵn sàng thiết lập ADB Reverse Loopback (127.0.0.1)";
                    if (!_transport.IsRunning) SetUiState(AppUiState.DeviceDetected);
                    AppendLog($"Đã sẵn sàng với thiết bị: {SelectedDevice.DisplayName} | Màn hình: {SelectedDevice.ResolutionText}.");
                }
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await RunOnUiActionAsync(() =>
            {
                CurrentState = ConnectionState.Error;
                AppendLog($"Lỗi khi quét thiết bị USB: {ex.Message}");
            }).ConfigureAwait(false);
        }
        finally
        {
            await RunOnUiActionAsync(() => IsBusy = false).ConfigureAwait(false);
            EvaluatePendingAutoStart("RefreshDevicesDone");
        }
    }

    private bool CanConnect() =>
        !IsBusy &&
        !_transport.IsRunning &&
        SelectedDevice is not null &&
        SelectedDevice.IsAuthorized;

    private bool CanStartStreaming() =>
        !IsBusy &&
        !_isShuttingDown &&
        _transport.IsClientAuthenticated &&
        !_streamingCoordinator.IsStreaming &&
        SelectedDisplaySource is not null &&
        SelectedDisplaySource.IsAvailable;

    private async Task ConnectAsync()
    {
        if (SelectedDevice is null || !SelectedDevice.IsAuthorized)
        {
            return;
        }

        IsBusy = true;
        Interlocked.Exchange(ref _isStartingSession, 1);
        PresentationFlowLogger.Log("CONNECT_BEGIN", _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration, elapsedMs: ActiveElapsedMs);
        try
        {
            PingRttText = "—";
            UsbTransportStatusText = $"Đang mở tunnel 127.0.0.1:{WireProtocolConstants.DefaultLoopbackPort}...";
            await _transport.StartSessionAsync(SelectedDevice.Serial, SelectedProfile);
            UsbTransportStatusText = $"Đang lắng nghe tại 127.0.0.1:{_transport.BoundLoopbackPort} (Chờ ứng dụng Android kết nối)";
            PresentationFlowLogger.Log("CONNECT_RETURNED", _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration, elapsedMs: ActiveElapsedMs, detail: $"Port={_transport.BoundLoopbackPort}");
        }
        catch (Exception ex)
        {
            PresentationFlowLogger.LogException("PRESENTATION_FAILED", ex, _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration);
            CurrentState = ConnectionState.Error;
            UsbTransportStatusText = "Lỗi khởi tạo tunnel USB";
            AppendLog($"Không thể bắt đầu phiên kết nối: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _isStartingSession, 0);
            IsBusy = false;
            EvaluatePendingAutoStart("ConnectAsyncDone");
        }
    }

    private async Task StartStreamingAsync()
    {
        if (_isShuttingDown || SelectedDisplaySource is null || !SelectedDisplaySource.IsAvailable || !_transport.IsClientAuthenticated)
        {
            string? reason = SelectedDisplaySource is { IsAvailable: false } src
                ? src.StatusReason
                : !_transport.IsClientAuthenticated
                    ? "Máy tính bảng chưa kết nối và xác thực USB."
                    : "Chưa chọn nguồn màn hình hợp lệ.";
            NotifyAutoStartStreamAttemptCompleted(false, reason);
            return;
        }

        bool startedOk = false;
        string? startFailReason = null;
        IsBusy = true;
        CurrentState = ConnectionState.PreparingStream;
        PresentationFlowLogger.Log("START_STREAMING_ENTER", _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration,
            elapsedMs: ActiveElapsedMs, detail: FormatFlowStateSnapshot());
        try
        {
            DisplaySourceDescriptor chosenSource = SelectedDisplaySource;
            VirtualDisplayBinding? virtualBinding = null;
            _virtualModeNote = null;

            if (IsVirtualDisplayMethod)
            {
                virtualBinding = ReadVirtualBinding();
                var source = await ResolveVirtualCaptureAsync();
                if (source is null)
                {
                    CurrentState = ConnectionState.Error;
                    StreamStatusText = "Màn hình ảo đã liên kết chưa Active hoặc không còn output DXGI.";
                    return;
                }
                chosenSource = source;
            }

            // Task 08B (BUG B): Khi người dùng đã bật 'Quản lý tự động', LUÔN xác minh & khóa cứng nguồn capture
            // theo đúng danh tính Dummy Plug đã liên kết (kể cả khi đã Active sẵn — tuyệt đối KHÔNG fallback sang Primary!).
            bool requiresLinkedDummy = _isAutoManageDisplayEnabled &&
                chosenSource.Kind is DisplaySourceKind.PhysicalMonitor or DisplaySourceKind.VirtualDisplay &&
                !chosenSource.IsPrimary;

            if (_isAutoManageDisplayEnabled &&
                (chosenSource.Id.StartsWith("LINKED_DUMMY:", StringComparison.OrdinalIgnoreCase) || requiresLinkedDummy))
            {
                DisplayIdentityBinding? binding = _displayIdentityService.LoadBinding();
                if (binding is null)
                {
                    CurrentState = ConnectionState.Error;
                    StreamStatusText = "Chưa có màn hình Dummy Plug nào được liên kết. Vui lòng nhấn 'Liên kết màn hình'.";
                    DisplayLifecycleFileLogger.Write("CAPTURE", "Blocked=NoBinding");
                    return;
                }

                // Bước 1: Đảm bảo có effective TabletProfile mang đúng AutoManageDisplay & StopPolicy
                TabletProfile effectiveProfile = _activeTabletProfile ?? _deviceProfileStore.GetOrCreateProfile(
                    SelectedDevice?.Model ?? "SM-X510", SelectedDevice?.Serial, 2304, 1440, 90);
                effectiveProfile = effectiveProfile with
                {
                    LinkedDisplayFingerprint = binding.DisplayFingerprintSha256,
                    Lifecycle = effectiveProfile.Lifecycle with
                    {
                        AutoManageDisplay = true,
                        StopPolicy = _selectedDisplayStopPolicy.Policy,
                        DisablePolicyConfirmedByUser = _selectedDisplayStopPolicy.Policy == DisplayStopPolicy.DisableDummyPlug || effectiveProfile.Lifecycle.DisablePolicyConfirmedByUser
                    }
                };

                // Bước 2: Kích hoạt Dummy Plug nếu đang Inactive (và chờ topology ổn định trong ActivateForStreamingAsync)
                DisplayTopologyOpResult actRes = await _displayLifecycle.ActivateForStreamingAsync(effectiveProfile);
                AppendLog($"[Display Lifecycle] {actRes.StatusCode}: {actRes.Message}");
                DisplayLifecycleFileLogger.Write("DISPLAY", $"PreStreamActivate Status={actRes.StatusCode} Ok={actRes.Succeeded}");
                if (!actRes.Succeeded)
                {
                    CurrentState = ConnectionState.Error;
                    StreamStatusText = $"Không tìm thấy hoặc không thể kích hoạt màn hình '{binding.FriendlyName}' đã liên kết: {actRes.Message}";
                    return;
                }

                // Bước 3: LUÔN re-query active topology & refresh DXGI outputs theo đúng Identity (dù vừa bật hay đã Active sẵn!)
                RefreshDisplaySources();
                DisplayIdentityMatchResult postMatch = _displayLifecycle.ResolveBoundDisplay(out _);
                if (!postMatch.IsSafeForAutomation || postMatch.MatchedDisplay is null ||
                    postMatch.MatchedDisplay.ConnectionState != DisplayConnectionState.Active ||
                    string.IsNullOrWhiteSpace(postMatch.MatchedDisplay.GdiDeviceName))
                {
                    CurrentState = ConnectionState.Error;
                    StreamStatusText = $"Không tìm thấy màn hình '{binding.FriendlyName}' đã liên kết ở trạng thái Active. Đã chặn phát hình để bảo vệ màn hình khác.";
                    DisplayLifecycleFileLogger.Write("CAPTURE", $"IdentityVerified=False Reason={postMatch.Reason}");
                    return;
                }

                ManagedDisplayInfo verifiedDummy = postMatch.MatchedDisplay;
                DisplaySourceDescriptor? dxgiMatched = DisplaySources.FirstOrDefault(s =>
                    !s.IsPrimary &&
                    s.IsAvailable &&
                    string.Equals(s.DeviceName, verifiedDummy.GdiDeviceName, StringComparison.OrdinalIgnoreCase));

                if (dxgiMatched is null)
                {
                    CurrentState = ConnectionState.Error;
                    StreamStatusText = $"Không ánh xạ được màn hình '{verifiedDummy.FriendlyName}' sang đầu ra DXGI. Đã chặn phát hình.";
                    DisplayLifecycleFileLogger.Write("CAPTURE", $"DXGIOutputResolved=False Gdi={verifiedDummy.ShortGdiName}");
                    return;
                }

                // Xóa mọi frame cũ trong hàng đợi trước khi bắt đầu nguồn đã xác minh
                _transport.ClearVideoQueue();
                chosenSource = dxgiMatched;
                SelectedDisplaySource = dxgiMatched;
                DisplayLifecycleFileLogger.Write("CAPTURE", $"IdentityVerified=True DXGIOutputResolved=True Target={verifiedDummy.FriendlyName} Gdi={verifiedDummy.ShortGdiName} Res={dxgiMatched.Width}x{dxgiMatched.Height}");
            }

            if (chosenSource.Kind == DisplaySourceKind.SyntheticTestWindow)
            {
                nint hwnd = EnsureTestWindowVisible();
                chosenSource = chosenSource with { WindowHandle = hwnd };
            }
            else
            {
                // Đảm bảo cửa sổ thử nghiệm Level 2 không bao giờ tự mở hay nằm chắn trên màn hình khi phát Level 3
                CloseTestWindowIfOpen();
            }

            int? tabletW = _transport.RemoteDeviceInfo?.ScreenWidth ?? SelectedDevice?.Width;
            int? tabletH = _transport.RemoteDeviceInfo?.ScreenHeight ?? SelectedDevice?.Height;
            int? decMaxW = _transport.RemoteCapabilities?.MaxSupportedWidth;
            int? decMaxH = _transport.RemoteCapabilities?.MaxSupportedHeight;

            ResolvedStreamDimensions resolved = StreamResolutionPlanner.ResolveTargetStreamDimensions(
                option: SelectedResolution,
                sourceWidth: chosenSource.Width,
                sourceHeight: chosenSource.Height,
                tabletWidth: tabletW,
                tabletHeight: tabletH,
                decoderMaxWidth: decMaxW,
                decoderMaxHeight: decMaxH);

            int streamW = resolved.Width;
            int streamH = resolved.Height;
            string? fallbackReason = resolved.FallbackOrNoteReason;
            int fps = SelectedFps.Fps;
            int bitrate = SelectedBitrate.BitrateBps;
            string encoderId = SelectedEncoderOption.Id;
            VideoScalingAlgorithm scalingAlgo = SelectedScalingOption.Algorithm;
            VideoSharpnessLevel sharpLevel = SelectedSharpnessOption.Level;

            if (!string.IsNullOrWhiteSpace(fallbackReason))
            {
                AppendLog($"[Chế độ độ phân giải: {SelectedResolution.Mode}] {fallbackReason}");
            }

            try
            {
                _verifiedPresentationSource = chosenSource;
                await _streamingCoordinator.StartStreamingAsync(
                    source: chosenSource,
                    captureFactory: CreateCapture,
                    targetWidth: streamW,
                    targetHeight: streamH,
                    fps: fps,
                    bitrateBps: bitrate,
                    preferredEncoderId: encoderId,
                    cursorMode: SelectedCursorModeOption.Mode,
                    pacingMode: SelectedFramePacingOption.Mode,
                    scalingAlgorithm: scalingAlgo,
                    sharpnessLevel: sharpLevel,
                    resolutionFallbackReason: fallbackReason ?? string.Empty);
            }
            catch (Exception encEx) when (streamW > 1920 || streamH > 1200)
            {
                // Fallback rõ ràng khi phần cứng Encoder không khởi tạo được ở độ phân giải > 1920x1200
                (int fbW, int fbH) = StreamResolutionPlanner.FitWithinBoundsEven(streamW, streamH, 1920, 1200);
                string encFallbackNote = $"Encoder không hỗ trợ {streamW}x{streamH} ({encEx.Message}) -> Fallback về {fbW}x{fbH}";
                AppendLog($"[FALLBACK ENCODER] {encFallbackNote}");
                streamW = fbW;
                streamH = fbH;
                fallbackReason = encFallbackNote;

                await _streamingCoordinator.StartStreamingAsync(
                    source: chosenSource,
                    captureFactory: CreateCapture,
                    targetWidth: streamW,
                    targetHeight: streamH,
                    fps: fps,
                    bitrateBps: bitrate,
                    preferredEncoderId: encoderId,
                    cursorMode: SelectedCursorModeOption.Mode,
                    pacingMode: SelectedFramePacingOption.Mode,
                    scalingAlgorithm: scalingAlgo,
                    sharpnessLevel: sharpLevel,
                    resolutionFallbackReason: fallbackReason ?? string.Empty);
            }

            IScreenCapture CreateCapture() => ScreenCaptureFactory.Create(chosenSource, streamW, streamH,
                virtualBinding is null ? null : () => VirtualOutputStillMatches(virtualBinding, chosenSource));

            if (_streamingCoordinator.ActiveConfiguration is { } activeCfg)
            {
                _activeStreamingDeviceName = chosenSource.DeviceName;
                (int targetLeft, int targetTop, int targetSrcW, int targetSrcH) = ResolveTargetDesktopBounds(chosenSource, activeCfg.SourceWidth, activeCfg.SourceHeight);
                var inputGeom = new DisplayInputGeometry(
                    DisplayGeneration: _streamingCoordinator.CurrentStreamGeneration,
                    SourceId: chosenSource.Id,
                    SourceName: chosenSource.DisplayName,
                    SourceKind: chosenSource.Kind,
                    VirtualDesktopLeft: targetLeft,
                    VirtualDesktopTop: targetTop,
                    SourceWidth: targetSrcW,
                    SourceHeight: targetSrcH,
                    StreamWidth: activeCfg.StreamWidth,
                    StreamHeight: activeCfg.StreamHeight,
                    CodedWidth: activeCfg.CodedWidth,
                    CodedHeight: activeCfg.CodedHeight,
                    DpiScalePercent: chosenSource.DpiScalePercent,
                    Orientation: chosenSource.Orientation);

                await _inputController.NotifyStreamStartedAsync(inputGeom, TabletNameText);
                // Task 09J.2 FIX (FLOW A == FLOW B): Apply persisted PreferredInputMode to the new authenticated streaming session immediately.
                await ApplyPreferredInputModeAsync("StartStreaming");
                PresentationFlowLogger.Log("INPUT_MODE_APPLIED", _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration,
                    elapsedMs: ActiveElapsedMs, detail: $"Preferred={_preferredInputMode} Allowed={_isTabletInputAllowed}");
                startedOk = _streamingCoordinator.IsStreaming;
                if (startedOk)
                {
                    PresentationFlowLogger.Log("PRESENTATION_COMPLETED", _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration,
                        elapsedMs: ActiveElapsedMs, detail: $"StreamGen={_streamingCoordinator.CurrentStreamGeneration}");
                }
            }
        }
        catch (Exception ex)
        {
            startFailReason = $"Không thể bắt đầu phát hình: {ex.Message}";
            PresentationFlowLogger.LogException("PRESENTATION_FAILED", ex, _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration);
            if (_displayLifecycle.DidModifyTopologyInCurrentSession)
            {
                var rb = await _displayLifecycle.NotifyStreamingStartupFailedAsync();
                AppendLog($"[Display Rollback] {rb.StatusCode}: {rb.Message}");
            }
            CrashDiagnosticsService.RecordException("StartStreamingAsync", ex);
            CurrentState = ConnectionState.Error;
            StreamStatusText = startFailReason;
            AppendLog($"Lỗi khởi chạy phát hình: {ex.Message}");
        }
        finally
        {
            if (!startedOk && IsVirtualDisplayMethod && !_streamingCoordinator.IsStreaming)
                await EndVirtualDisplaySessionAsync(rollbackOnly: true);
            IsBusy = false;
            PresentationFlowLogger.Log("START_STREAMING_RETURNED", _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration,
                elapsedMs: ActiveElapsedMs, detail: $"Succeeded={startedOk} Reason='{startFailReason}'");
            if (!startedOk && string.IsNullOrWhiteSpace(startFailReason))
            {
                startFailReason = StreamStatusText;
            }
            NotifyAutoStartStreamAttemptCompleted(startedOk, startFailReason);
        }
    }

    private void RefreshImageQualityDiagnosticsText()
    {
        OnPropertyChanged(nameof(QuickQualityValue));
        OnPropertyChanged(nameof(VerifiedPresentationDetails));
        if (!_streamingCoordinator.IsStreaming || _streamingCoordinator.ActiveConfiguration is not { } cfg)
        {
            DisplaySourceDescriptor? src = SelectedDisplaySource;
            int? tabW = _transport.RemoteDeviceInfo?.ScreenWidth ?? SelectedDevice?.Width;
            int? tabH = _transport.RemoteDeviceInfo?.ScreenHeight ?? SelectedDevice?.Height;
            if (src is not null && src.IsAvailable)
            {
                ResolvedStreamDimensions preview = StreamResolutionPlanner.ResolveTargetStreamDimensions(
                    SelectedResolution,
                    src.Width,
                    src.Height,
                    tabW,
                    tabH,
                    _transport.RemoteCapabilities?.MaxSupportedWidth,
                    _transport.RemoteCapabilities?.MaxSupportedHeight);

                string tabText = (tabW is > 0 && tabH is > 0)
                    ? $"{Math.Max(tabW.Value, tabH.Value)}x{Math.Min(tabW.Value, tabH.Value)}"
                    : "Chưa kết nối";
                ImageQualityDiagnosticsText =
                    $"Dự kiến: SOURCE {src.Width}x{src.Height} -> ENCODE {preview.Width}x{preview.Height} -> TABLET {tabText} | Filter: {SelectedScalingOption.Algorithm} | Sharpness: {SelectedSharpnessOption.Level}" +
                    (string.IsNullOrWhiteSpace(preview.FallbackOrNoteReason) ? string.Empty : $" | Ghi chú: {preview.FallbackOrNoteReason}");
            }
            else
            {
                ImageQualityDiagnosticsText = "Chưa phát hình — Chọn nguồn hiển thị và chế độ độ phân giải.";
            }
            return;
        }

        int srcW = cfg.SourceWidth;
        int srcH = cfg.SourceHeight;
        int encW = cfg.StreamWidth;
        int encH = cfg.StreamHeight;
        int codedW = cfg.CodedWidth;
        int codedH = cfg.CodedHeight;

        int decW = _lastClientStats?.DecodedCropWidth is > 0 ? _lastClientStats.DecodedCropWidth : encW;
        int decH = _lastClientStats?.DecodedCropHeight is > 0 ? _lastClientStats.DecodedCropHeight : encH;
        int dispW = _lastClientStats?.SurfaceLayoutWidthPx is > 0 ? _lastClientStats.SurfaceLayoutWidthPx : 0;
        int dispH = _lastClientStats?.SurfaceLayoutHeightPx is > 0 ? _lastClientStats.SurfaceLayoutHeightPx : 0;

        int? rawTabW = _transport.RemoteDeviceInfo?.ScreenWidth ?? SelectedDevice?.Width;
        int? rawTabH = _transport.RemoteDeviceInfo?.ScreenHeight ?? SelectedDevice?.Height;
        int tabLandW = (rawTabW is > 0 && rawTabH is > 0) ? Math.Max(rawTabW.Value, rawTabH.Value) : 0;
        int tabLandH = (rawTabW is > 0 && rawTabH is > 0) ? Math.Min(rawTabW.Value, rawTabH.Value) : 0;

        if (dispW <= 0 || dispH <= 0)
        {
            if (tabLandW > 0 && tabLandH > 0)
            {
                double scale = Math.Min((double)tabLandW / Math.Max(1, decW), (double)tabLandH / Math.Max(1, decH));
                dispW = (int)Math.Round(decW * scale);
                dispH = (int)Math.Round(decH * scale);
            }
            else
            {
                dispW = decW;
                dispH = decH;
            }
        }

        bool hostResized = (srcW != encW) || (srcH != encH);
        bool clientResized = (dispW > 0 && dispH > 0) && (Math.Abs(dispW - decW) > 1 || Math.Abs(dispH - decH) > 1);
        int resizeCount = (hostResized ? 1 : 0) + (clientResized ? 1 : 0);

        bool isLetterboxed = tabLandW > 0 && tabLandH > 0 && (Math.Abs(dispW - tabLandW) > 2 || Math.Abs(dispH - tabLandH) > 2);

        string classification;
        if (resizeCount == 0)
        {
            classification = isLetterboxed ? "Native 1:1 (Letterboxed, 0 scale)" : "Native 1:1 (Pixel-Perfect 1:1)";
        }
        else if (resizeCount >= 2)
        {
            classification = "Multiple Scaling (2 lần co giãn — Nên chọn Native Tablet!)";
        }
        else if (hostResized)
        {
            classification = (encW < srcW || encH < srcH) ? "Downscaled (1 lần tại Host)" : "Upscaled (1 lần tại Host)";
            if (isLetterboxed) classification += " + Letterboxed";
        }
        else
        {
            classification = (dispW > decW || dispH > decH) ? "Upscaled (1 lần trên Tablet)" : "Downscaled (1 lần trên Tablet)";
            if (isLetterboxed) classification += " + Letterboxed";
        }

        if (!string.IsNullOrWhiteSpace(cfg.ResolutionFallbackReason))
        {
            classification += $" | [{cfg.ResolutionFallbackReason}]";
        }

        string pixelMap = (dispW > 0 && decW > 0 && Math.Abs(dispW - decW) <= 1 && Math.Abs(dispH - decH) <= 1)
            ? "1:1 tại đầu ra Tablet"
            : $"{decW}x{decH} -> {dispW}x{dispH}";

        double effMbps = _lastHostStats?.ActualBitrateMbps ?? (cfg.BitrateBps / 1_000_000.0);
        string codedNote = (codedW != encW || codedH != encH) ? $" (Pad {codedW}x{codedH})" : string.Empty;
        string filterLabel = hostResized ? cfg.ScalingAlgorithm.ToString() : "Bypass1to1";
        string sharpLabel = cfg.SharpnessLevel == VideoSharpnessLevel.Off ? "Sharp:Off" : $"Sharp:{cfg.SharpnessLevel}";

        ImageQualityDiagnosticsText =
            $"SOURCE {srcW}x{srcH} -> CAPTURE {srcW}x{srcH} -> ENCODE {encW}x{encH}{codedNote} [{cfg.H264ProfileLevelSummary}] -> " +
            $"DECODE {decW}x{decH} -> DISPLAY {dispW}x{dispH} | Resize: {resizeCount} [{filterLabel}, {sharpLabel}] | " +
            $"{classification} | Map: {pixelMap} | {effMbps:0.00} Mbps";
    }

    private async Task StopStreamingUserAsync()
    {
        IsBusy = true;
        try
        {
            await _inputController.NotifyStreamStoppedAsync("Người dùng nhấn Dừng phát hình");
            await _streamingCoordinator.StopStreamingAsync("Người dùng nhấn Dừng phát hình");
            await EndVirtualDisplaySessionAsync();
            DisplayLifecyclePolicy policy = GetEffectiveDisplayLifecyclePolicy();
            if (policy.AutoManageDisplay)
            {
                var stopRes = await _displayLifecycle.HandleStopStreamingAsync(policy);
                AppendLog($"[Display Lifecycle] {stopRes.StatusCode}: {stopRes.Message}");
                RefreshSmartDisplayStatus();
            }
        }
        finally
        {
            IsBusy = false;
            NotifyAutoStartManualStop();
            if (IsVirtualDisplayMethod) await RefreshVirtualDisplayCommandAsync();
        }
    }

    private async Task DisconnectSessionAsync()
    {
        ClearAutoStartOnDisconnect();
        IsBusy = true;
        try
        {
            if (_streamingCoordinator.IsStreaming)
            {
                await _inputController.NotifyStreamStoppedAsync("Ngắt kết nối phiên USB");
                await _streamingCoordinator.StopStreamingAsync("Ngắt kết nối phiên USB");
            }
            await EndVirtualDisplaySessionAsync();

            DisplayLifecyclePolicy policy = GetEffectiveDisplayLifecyclePolicy();
            if (policy.AutoManageDisplay)
            {
                var stopRes = await _displayLifecycle.HandleStopStreamingAsync(policy);
                AppendLog($"[Display Lifecycle] {stopRes.StatusCode}: {stopRes.Message}");
                RefreshSmartDisplayStatus();
            }

            await _transport.DisconnectAsync("Người dùng ngắt kết nối từ Windows Host");
            UsbTransportStatusText = "Đã đóng socket & gỡ ADB reverse tunnel";
            PingRttText = "—";
            ClientPerfStatsText = "Android: Đã ngắt kết nối";
        }
        catch (Exception ex)
        {
            AppendLog($"Lỗi khi ngắt kết nối: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RunQuickPingAsync()
    {
        if (!_transport.IsClientAuthenticated)
        {
            return;
        }

        try
        {
            double rtt = await _transport.MeasurePingAsync();
            AppendLog($"Ping/Pong USB thành công: RTT = {rtt:0.00} ms (Độ trễ gói điều khiển USB, không phải end-to-end display latency).");
        }
        catch (Exception ex)
        {
            AppendLog($"Ping thất bại: {ex.Message}");
        }
    }

    private async Task RunDiagnosticsAndBenchmarkAsync()
    {
        IsBusy = true;
        try
        {
            AppendLog("=== BÁO CÁO CHẨN ĐOÁN KỸ THUẬT ===");
            AppendLog($"RAM Host: {_perfMonitor.CurrentProcessMemoryMb:0.0} MB | Virtual Display: {VirtualDriverStatusText}");

            if (_transport.IsClientAuthenticated)
            {
                AppendLog("Đang chạy kiểm thử băng thông USB hai chiều (20 Ping + 16 khối 256 KB CRC-32)...");
                UsbBenchmarkResult bench = await _transport.RunSyntheticBenchmarkAsync(20, 262_144, 16);
                _perfMonitor.RecordBenchmark(bench);
                BenchmarkSummaryText =
                    $"RTT TB: {bench.AverageRttMs:0.00} ms | PC->Tab: {bench.HostToClientMbps:0.0} Mbps | " +
                    $"Hai chiều: {bench.ClientToHostMbps:0.0} Mbps | Lỗi CRC: {bench.IntegrityErrors}";
            }
            else
            {
                BenchmarkSummaryText = $"Chưa kết nối Android | RAM Host: {_perfMonitor.CurrentProcessMemoryMb:0.0} MB";
            }
        }
        catch (Exception ex)
        {
            AppendLog($"Lỗi chẩn đoán: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyTransportState(ConnectionState state)
    {
        if (state == ConnectionState.Connected && _streamingCoordinator.IsStreaming)
        {
            CurrentState = ConnectionState.Streaming;
        }
        else
        {
            CurrentState = state;
        }

        if (state == ConnectionState.Connected)
        {
            _displayLifecycle.HandleUsbReconnected();
            GraceCountdownSeconds = 0;
            UsbTransportStatusText = $"Đã kết nối bảo mật (127.0.0.1:{_transport.BoundLoopbackPort} | Reconnect: {_transport.ReconnectCount})";
            PresentationFlowLogger.Log("AUTHENTICATION_COMPLETED", _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration,
                elapsedMs: ActiveElapsedMs, detail: $"ReconnectCount={_transport.ReconnectCount} | {FormatFlowStateSnapshot()}");
            if (_streamingCoordinator.IsStreaming)
            {
                SetUiState(AppUiState.Streaming);
            }
            else
            {
                bool resumeAfterGrace = _wasStreamingBeforeDisconnect && UiState == AppUiState.ReconnectingGracePeriod;
                _wasStreamingBeforeDisconnect = false;
                SetUiState(AppUiState.Ready);
                if (resumeAfterGrace && !_manualStopSuppressAutoStart)
                {
                    _autoStartCoordinator.BeginNewSession();
                    _autoStartCoordinator.RequestPending(oneClick: false, DateTimeOffset.UtcNow);
                }
                EvaluatePendingAutoStart("TransportConnected");
            }
        }
        else if (state == ConnectionState.WaitingForClient)
        {
            UsbTransportStatusText = $"Tunnel sẵn sàng tại 127.0.0.1:{_transport.BoundLoopbackPort} — Đang tự động kết nối Android...";
            SetUiState(AppUiState.Connecting);
        }
        else if (state == ConnectionState.Authenticating)
        {
            UsbTransportStatusText = $"Đang xác thực HMAC với Android tại 127.0.0.1:{_transport.BoundLoopbackPort}...";
            SetUiState(AppUiState.Authenticating);
        }
        else if (state == ConnectionState.Reconnecting)
        {
            bool wasStreaming = _streamingCoordinator.IsStreaming || UiState == AppUiState.Streaming;
            _wasStreamingBeforeDisconnect = wasStreaming;
            CancelAutoStartTimeoutWatcher();
            if (wasStreaming || (_activeTabletProfile is { Lifecycle.AutoManageDisplay: true }))
            {
                DisplayLifecyclePolicy pol = GetEffectiveDisplayLifecyclePolicy();
                _displayLifecycle.HandleUsbDisconnected(pol, isStreamingActive: wasStreaming);
                _ = _inputController.EmergencyStopInputAsync("USB mất kết nối — tạm khóa điều khiển");
                SetUiState(AppUiState.ReconnectingGracePeriod);
                UsbTransportStatusText = $"Mất kết nối USB — đang chờ kết nối lại ({_displayLifecycle.GraceRemainingSeconds}s)...";
            }
            else
            {
                SetUiState(AppUiState.Disconnected);
                UsbTransportStatusText = "Đã mất kết nối USB";
            }
        }
        else if (state == ConnectionState.Disconnected)
        {
            if (Volatile.Read(ref _isStartingSession) != 0)
            {
                // AdbReverseLoopbackTransport.StartSessionAsync calls DisconnectAsync("Restarting session")
                // before opening the new listener — never wipe an active Click #1 / AutoStart request here!
                PresentationFlowLogger.Log("PRESENTATION_GUARD_EVALUATED", _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration,
                    trigger: "TransportDisconnectedDuringConnect", detail: "Skipped ClearAutoStartOnDisconnect (StartSessionAsync pre-cleanup)");
            }
            else
            {
                ClearAutoStartOnDisconnect();
                if (UiState != AppUiState.RecoveryRequired)
                {
                    SetUiState(AppUiState.Disconnected);
                }
                UsbTransportStatusText = "Đã ngắt kết nối";
            }
        }
        else if (state == ConnectionState.DeviceDetected)
        {
            SetUiState(AppUiState.DeviceDetected);
        }
        else if (state == ConnectionState.WaitingForDevice)
        {
            SetUiState(AppUiState.Disconnected);
        }
        else if (state == ConnectionState.Error)
        {
            SetUiState(AppUiState.Error);
        }

        RefreshDerivedUiProperties();
        RefreshCommandStates();
        NotifyTrayStateChanged();
    }

    private void UpdateSelectedDeviceSummary()
    {
        if (SelectedDevice is null)
        {
            return;
        }

        TabletNameText = SelectedDevice.DisplayName;
        TabletResolutionText = SelectedDevice.ResolutionText;
        AutoSelectRecommendedProfileIfNotManual(SelectedDevice.Model, SelectedDevice.Width, SelectedDevice.Height);
    }

    private void AppendLog(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
        RunOnUi(() =>
        {
            if (_logRing.Count >= MaxLogLines)
            {
                _logRing.Dequeue();
            }

            _logRing.Enqueue(line);
            var sb = new StringBuilder(_logRing.Count * 96);
            foreach (string item in _logRing)
            {
                sb.AppendLine(item);
            }

            LogText = sb.ToString();
        });
    }

    private Task RunVddVerificationAsync()
    {
        return Task.Run(() =>
        {
            VddPackageVerificationReport rep = _displayCatalog.VirtualProvider.PackageVerifier.VerifyPackage();
            RunOnUi(() =>
            {
                RefreshDisplaySources();
                AppendLog($"[Level 5 Verify] Gói khóa {rep.PinnedVersion} ({rep.ExpectedPackageName}) -> {rep.Classification}: {rep.Reason}");
            });
        });
    }

    private Task SaveBaselineDisplaySnapshotAsync()
    {
        return Task.Run(() =>
        {
            DisplayTopologySnapshot snap = _displayCatalog.VirtualProvider.SnapshotService.CaptureCurrentTopology();
            string savedPath = _displayCatalog.VirtualProvider.SnapshotService.SaveDisplaySnapshot(snapshotOverride: snap);
            RunOnUi(() =>
            {
                RefreshDisplaySources();
                AppendLog($"[Snapshot] Đã lưu cấu hình {snap.PhysicalDisplayCount} màn hình vật lý (Primary={snap.PrimaryGdiDeviceName}) tại '{Path.GetFileName(savedPath)}'.");
            });
        });
    }

    private Task RunDryRunDisplayRecoveryAsync()
    {
        return Task.Run(() =>
        {
            DisplayOperationResult res = _displayCatalog.VirtualProvider.RestoreDisplayConfiguration(dryRun: true);
            RunOnUi(() =>
            {
                AppendLog($"[Recovery Dry-Run] {res.StatusCode}: {res.Message}");
                foreach (string action in res.PlannedActions)
                {
                    AppendLog($"  -> {action}");
                }
            });
        });
    }

    private Task OpenLevel5SetupGuideAsync()
    {
        string? repoRoot = DisplayTopologySnapshotService.TryFindRepoRoot();
        string[] candidatePaths = repoRoot is not null
            ? [
                Path.Combine(repoRoot, "docs", "VIRTUAL_DISPLAY_SETUP.md"),
                Path.Combine(repoRoot, "third-party", "virtual-display-driver", "INSTALLATION.md")
              ]
            : [
                Path.Combine(AppContext.BaseDirectory, "VIRTUAL_DISPLAY_SETUP.md")
              ];

        string? existing = candidatePaths.FirstOrDefault(File.Exists);
        if (existing is null)
        {
            AppendLog("Không tìm thấy tệp hướng dẫn cài đặt cục bộ (docs/VIRTUAL_DISPLAY_SETUP.md).");
            return Task.CompletedTask;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = existing,
                UseShellExecute = true
            });
            AppendLog($"Đã mở tài liệu hướng dẫn cài đặt Level 5 (chỉ đọc, không tự cài đặt): {Path.GetFileName(existing)}");
        }
        catch (Exception ex)
        {
            AppendLog($"Không thể mở trình xem tài liệu: {ex.Message}");
        }

        return Task.CompletedTask;
    }

    private void RefreshCommandStates()
    {
        OnPropertyChanged(nameof(VirtualActionsEnabled));
        OnPropertyChanged(nameof(VirtualManagementEnabled));
        PrimaryActionCommand?.RaiseCanExecuteChanged();
        RefreshDevicesCommand.RaiseCanExecuteChanged();
        RefreshDisplaysCommand.RaiseCanExecuteChanged();
        OpenTestWindowCommand.RaiseCanExecuteChanged();
        OpenImageQualityTestWindowCommand.RaiseCanExecuteChanged();
        ConnectCommand.RaiseCanExecuteChanged();
        DisconnectCommand.RaiseCanExecuteChanged();
        StartStreamingCommand.RaiseCanExecuteChanged();
        StopStreamingCommand.RaiseCanExecuteChanged();
        DiagnosticsCommand.RaiseCanExecuteChanged();
        PingTestCommand.RaiseCanExecuteChanged();
        BindDisplayCommand.RaiseCanExecuteChanged();
        UnbindDisplayCommand.RaiseCanExecuteChanged();
        SavePreferredWorkspaceCommand.RaiseCanExecuteChanged();
        PreviewDisplayChangesCommand.RaiseCanExecuteChanged();
        RecoverDisplayCommand.RaiseCanExecuteChanged();
        OpenWindowsDisplaySettingsCommand.RaiseCanExecuteChanged();
        VerifyVddPackageCommand.RaiseCanExecuteChanged();
        SaveDisplaySnapshotCommand.RaiseCanExecuteChanged();
        DryRunDisplayRecoveryCommand.RaiseCanExecuteChanged();
        OpenLevel5SetupGuideCommand.RaiseCanExecuteChanged();
        SelectViewOnlyModeCommand.RaiseCanExecuteChanged();
        SelectDirectTouchModeCommand.RaiseCanExecuteChanged();
        SelectTrackpadModeCommand.RaiseCanExecuteChanged();
        EmergencyStopInputCommand.RaiseCanExecuteChanged();
    }

    private void ApplyInputRuntimeSnapshotToUi(InputRuntimeSnapshot snap)
    {
        _suppressInputControlFeedback = true;
        try
        {
            if (_isTabletInputAllowed != snap.IsHostInputAllowed)
            {
                _isTabletInputAllowed = snap.IsHostInputAllowed;
                OnPropertyChanged(nameof(IsTabletInputAllowed));
            }

            // Never let runtime authorization reset overwrite the user's persisted PreferredInputMode / UI selection.
            if (_isInputDiagnosticsEnabled != snap.DiagnosticsEnabled)
            {
                _isInputDiagnosticsEnabled = snap.DiagnosticsEnabled;
                OnPropertyChanged(nameof(IsInputDiagnosticsEnabled));
            }

            RaiseSegmentedModePropertiesChanged();
        }
        finally
        {
            _suppressInputControlFeedback = false;
        }

        InputControllingDeviceText = (snap.IsHostInputAllowed && snap.ActiveMode != RemoteInputMode.ViewOnly)
            ? TabletNameText
            : "Không điều khiển";
        InputStatusText = snap.StatusSummary;
        RefreshCommandStates();
    }

    private (int Left, int Top, int Width, int Height) ResolveTargetDesktopBounds(DisplaySourceDescriptor source, int fallbackWidth, int fallbackHeight)
    {
        if (source.Kind == DisplaySourceKind.SyntheticTestWindow && _testWindow is not null && _testWindow.IsLoaded)
        {
            if (GetWindowRect(_testWindow.Hwnd, out WIN32_RECT r))
            {
                int w = Math.Max(64, r.Right - r.Left);
                int h = Math.Max(64, r.Bottom - r.Top);
                return (r.Left, r.Top, w, h);
            }
        }

        return (source.DesktopLeft, source.DesktopTop, Math.Max(1, fallbackWidth), Math.Max(1, fallbackHeight));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hWnd, out WIN32_RECT lpRect);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct WIN32_RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private void RunOnUi(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _dispatcher.BeginInvoke(action);
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private void RefreshSmartDisplayStatus()
    {
        DisplayIdentityMatchResult match = _displayLifecycle.ResolveBoundDisplay(out IReadOnlyList<ManagedDisplayInfo> allDisplays);
        int activeCount = allDisplays.Count(d => d.ConnectionState == DisplayConnectionState.Active);
        int inactiveCount = allDisplays.Count(d => d.ConnectionState == DisplayConnectionState.InactiveConnected);

        if (match.Confidence == DisplayMatchConfidence.ExactMatch && match.MatchedDisplay is { } exact)
        {
            SmartDisplayBadgeText = $"Đã nhận diện ({exact.ShortGdiName})";
            SmartDisplayDetailsText = $"{exact.FriendlyName} | {exact.ConnectorTypeName} | {exact.EffectiveResolutionText} | Vị trí ({exact.PositionX},{exact.PositionY}) | {exact.StateLabelVi}";
        }
        else if (match.Confidence == DisplayMatchConfidence.HighConfidence && match.MatchedDisplay is { } high)
        {
            SmartDisplayBadgeText = $"HIGH CONFIDENCE ({high.ShortGdiName})";
            SmartDisplayDetailsText = $"{high.FriendlyName} | {high.ConnectorTypeName} | {high.EffectiveResolutionText} | {match.Reason}";
        }
        else if (match.Confidence == DisplayMatchConfidence.Ambiguous)
        {
            SmartDisplayBadgeText = "AMBIGUOUS — Cần xác nhận";
            SmartDisplayDetailsText = match.Reason;
        }
        else
        {
            SmartDisplayBadgeText = _displayIdentityService.LoadBinding() is null
                ? "Chưa liên kết"
                : "NOT FOUND";
            SmartDisplayDetailsText = $"Phát hiện {activeCount} active, {inactiveCount} inactive connected. {match.Reason}";
        }

        RefreshCommandStates();
    }

    private void LoadOrCreateTabletProfileForDevice(string model, string? serial, int width, int height, double refreshHz)
    {
        TabletProfile profile = _deviceProfileStore.GetOrCreateProfile(model, serial, width, height, refreshHz);
        _activeTabletProfile = profile;

        _suppressSmartDisplayFeedback = true;
        try
        {
            _isAutoManageDisplayEnabled = profile.Lifecycle.AutoManageDisplay;
            OnPropertyChanged(nameof(IsAutoManageDisplayEnabled));
            var stopOpt = DisplayStopPolicyOptions.FirstOrDefault(o => o.Policy == profile.Lifecycle.StopPolicy);
            if (stopOpt is not null) { _selectedDisplayStopPolicy = stopOpt; OnPropertyChanged(nameof(SelectedDisplayStopPolicy)); }
            var posOpt = DisplayPositionOptions.FirstOrDefault(o => o.Preset == profile.Display.PreferredPosition);
            if (posOpt is not null) { _selectedDisplayPosition = posOpt; OnPropertyChanged(nameof(SelectedDisplayPosition)); }
        }
        finally
        {
            _suppressSmartDisplayFeedback = false;
        }

        TabletProfileSummaryText =
            $"Đề xuất hồ sơ: {profile.CustomName} ({profile.Display.PreferredWindowsWidth}x{profile.Display.PreferredWindowsHeight}, {profile.Streaming.BitrateBps / 1_000_000.0:0.#} Mbps) | Đang chọn phát: {SelectedBitrate.BitrateBps / 1_000_000.0:0.#} Mbps";
    }

    private void PersistActiveTabletProfileDisplayPrefs(bool? disableConfirmed = null)
    {
        if (_activeTabletProfile is null) return;
        var updated = _activeTabletProfile with
        {
            LinkedDisplayFingerprint = _displayIdentityService.LoadBinding()?.DisplayFingerprintSha256,
            Display = _activeTabletProfile.Display with { PreferredPosition = _selectedDisplayPosition.Preset },
            Lifecycle = _activeTabletProfile.Lifecycle with
            {
                AutoManageDisplay = _isAutoManageDisplayEnabled,
                StopPolicy = _selectedDisplayStopPolicy.Policy,
                DisablePolicyConfirmedByUser = disableConfirmed ?? _activeTabletProfile.Lifecycle.DisablePolicyConfirmedByUser
            }
        };
        _activeTabletProfile = updated;
        _deviceProfileStore.SaveCustomizedProfile(updated);
    }

    private Task BindDisplayAsync()
    {
        var dialog = new SmartDisplayBindingWindow(() => _displayBackend.QueryAllDisplays());
        if (Application.Current?.MainWindow is { IsVisible: true } owner)
        {
            dialog.Owner = owner;
        }

        if (dialog.ShowDialog() == true && dialog.SelectedDisplayForBinding is { } chosen)
        {
            DisplayIdentityBinding binding = _displayIdentityService.CreateAndSaveBinding(chosen, userConfirmed: true);
            PersistActiveTabletProfileDisplayPrefs();
            RefreshSmartDisplayStatus();
            AppendLog($"[Quản lý màn hình] Đã liên kết thành công '{binding.FriendlyName}' ({binding.ConnectorTypeName}, Fingerprint={DisplayIdentityService.ComputeShortFingerprint(binding.DisplayFingerprintSha256)}).");
        }

        return Task.CompletedTask;
    }

    private Task UnbindDisplayAsync()
    {
        _displayIdentityService.Unbind();
        _suppressSmartDisplayFeedback = true;
        try
        {
            _isAutoManageDisplayEnabled = false;
            OnPropertyChanged(nameof(IsAutoManageDisplayEnabled));
        }
        finally
        {
            _suppressSmartDisplayFeedback = false;
        }
        PersistActiveTabletProfileDisplayPrefs();
        RefreshSmartDisplayStatus();
        AppendLog("[Quản lý màn hình] Đã hủy liên kết Dummy Plug và tắt chế độ Quản lý tự động.");
        return Task.CompletedTask;
    }

    private Task SavePreferredWorkspaceAsync()
    {
        SmartDisplaySnapshot snap = _displayBackend.CaptureSnapshot(DisplaySnapshotKind.PreferredWorkspace, _smartSnapshotService.MachineFingerprint);
        if (_smartSnapshotService.TrySaveSnapshotAtomic(snap, out string path, out string msg))
        {
            AppendLog($"[Quản lý màn hình] {msg} ({Path.GetFileName(path)})");
        }
        else
        {
            AppendLog($"[Quản lý màn hình] Lỗi lưu cấu hình: {msg}");
        }
        return Task.CompletedTask;
    }

    private Task PreviewDisplayChangesAsync()
    {
        DisplayLifecycleFullDryRunReport report = _displayLifecycle.BuildFullLifecycleDryRunReport(
            profile: _activeTabletProfile,
            positionOverride: _selectedDisplayPosition.Preset,
            stopPolicyOverride: _selectedDisplayStopPolicy.Policy,
            selectedUiBitrateBps: SelectedBitrate.BitrateBps);

        var sb = new StringBuilder();
        sb.AppendLine("=== XEM TRƯỚC VÒNG ĐỜI MÀN HÌNH ĐẦY ĐỦ (DRY RUN — KHÔNG GỌI SDC_APPLY) ===");
        sb.AppendLine($"Màn hình liên kết: {report.BoundDisplayLabel}");
        sb.AppendLine($"Chính sách dừng phát: {report.StopPolicy}");
        sb.AppendLine();

        foreach (var sc in new[] { report.ScenarioAStart, report.ScenarioBStop, report.ScenarioCRestart })
        {
            sb.AppendLine($"[{sc.Title}]");
            sb.AppendLine($"  Evidence: {sc.EvidenceKind}");
            sb.AppendLine($"  Strict Validation (no SDC_ALLOW_CHANGES): {(sc.StrictValidationPassed ? "PASSED" : $"FAILED (Win32={sc.StrictWin32Error})")}");
            if (sc.UsedAllowChangesFallback)
            {
                sb.AppendLine($"  ALLOW_CHANGES Validation: PASSED (chỉ đạt khi Windows được phép điều chỉnh mode)");
            }
            foreach (var d in sc.Diffs)
            {
                sb.AppendLine($"  • {d.DisplayLabel}: {d.BeforeSummary} -> {d.AfterSummary}");
            }
            sb.AppendLine("  • Primary Monitor: Không thay đổi");
            foreach (var n in sc.Notes)
            {
                sb.AppendLine($"  Ghi chú: {n}");
            }
            sb.AppendLine();
        }

        sb.AppendLine("=== KIỂM TRA RECOVERY & ĐỒNG BỘ PROFILE ===");
        sb.AppendLine($"• Recovery Snapshot: {report.RecoverySnapshotStatus}");
        sb.AppendLine($"• Nhận diện Dummy Plug khi Inactive: {(report.InactiveIdentityResolvable ? "PASSED" : "FAILED / CHƯA LIÊN KẾT")}");
        sb.AppendLine($"• Rollback: {report.RollbackPlanSummary}");
        sb.AppendLine($"• Profile Sync: {report.ProfileSyncNote}");
        sb.AppendLine();
        sb.AppendLine("=== PENDING HARDWARE VERIFICATION ===");
        foreach (var p in report.PendingHardwareVerificationItems)
        {
            sb.AppendLine($"• {p}");
        }

        bool allOk = report.ScenarioAStart.NativeValidationPassed &&
                     report.ScenarioBStop.NativeValidationPassed &&
                     report.ScenarioCRestart.NativeValidationPassed;

        AppendLog(sb.ToString().TrimEnd());
        MessageBox.Show(sb.ToString(), "Xem trước vòng đời Dummy Plug (A / B / C Dry Run)", MessageBoxButton.OK,
            allOk ? MessageBoxImage.Information : MessageBoxImage.Warning);
        return Task.CompletedTask;
    }

    private Task RecoverDisplayAsync()
    {
        CrashRecoveryMarker? marker = _smartSnapshotService.LoadPendingCrashRecoveryMarker();
        SmartDisplaySnapshot? snap = _smartSnapshotService.LoadSnapshot(DisplaySnapshotKind.PreSession)
            ?? _smartSnapshotService.LoadSnapshot(DisplaySnapshotKind.NormalWorkspace);

        string valMsg = string.Empty;
        if (snap is null || !_smartSnapshotService.ValidateSnapshot(snap, out valMsg))
        {
            string err = snap is null ? "Chưa có bản snapshot hợp lệ nào được lưu trên máy này." : valMsg;
            AppendLog($"[Recover Display] {err}");
            MessageBox.Show(err, "Khôi phục màn hình (Inspect)", MessageBoxButton.OK, MessageBoxImage.Warning);
            return Task.CompletedTask;
        }

        IReadOnlyList<ManagedDisplayInfo> current = _displayBackend.QueryAllDisplays();
        string? targetFp = _displayIdentityService.LoadBinding()?.DisplayFingerprintSha256;
        var extChanges = SmartSnapshotAndRecoveryService.DetectExternalPhysicalChanges(snap, current, targetFp);
        string statusInfo = $"Snapshot: {snap.Kind} ({snap.CapturedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss})\n" +
                            $"Validation: {valMsg}\n" +
                            $"Recovery Marker đang treo: {(marker is not null ? "CÓ" : "Không")}\n" +
                            $"Thay đổi màn hình vật lý từ bên ngoài: {(extChanges.Count == 0 ? "Không có" : string.Join("\n- ", extChanges))}\n\n" +
                            $"Nhấn 'Yes' để khôi phục RIÊNG màn hình Dummy Plug về trạng thái trong snapshot (không tác động màn hình vật lý), hoặc 'No' để chỉ kiểm tra (Dry Run).";

        var ans = MessageBox.Show(statusInfo, "Recover Display — Kiểm tra & Khôi phục an toàn", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (ans == MessageBoxResult.Yes)
        {
            if (extChanges.Count > 0)
            {
                AppendLog("[Recover Display] Chặn tự ghi đè vì phát hiện màn hình vật lý đã thay đổi từ bên ngoài.");
                return Task.CompletedTask;
            }
            string? targetPath = _displayIdentityService.LoadBinding()?.MonitorDevicePath;
            var res = _displayBackend.RestoreFromSnapshot(snap, targetPath);
            AppendLog($"[Recover Display] Restore kết quả: Ok={res.Succeeded}, Code={res.ErrorCode}, Msg={res.Message}");
            if (res.Succeeded)
            {
                _smartSnapshotService.ClearCrashRecoveryMarker();
            }
            RefreshSmartDisplayStatus();
        }
        else
        {
            AppendLog($"[Recover Display Dry Run] {valMsg} | Thay đổi vật lý ngoài: {extChanges.Count}");
        }

        return Task.CompletedTask;
    }

    private Task OpenWindowsDisplaySettingsAsync()
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = "ms-settings:display", UseShellExecute = true });
            AppendLog("Đã mở Windows Display Settings để người dùng chỉnh Scale/DPI theo từng màn hình an toàn.");
        }
        catch (Exception ex)
        {
            AppendLog($"Không thể mở Windows Display Settings: {ex.Message}");
        }
        return Task.CompletedTask;
    }

    private void PreloadSavedDisplayLifecyclePolicyAtStartup()
    {
        try
        {
            DisplayIdentityBinding? binding = _displayIdentityService.LoadBinding();
            IReadOnlyList<TabletProfile> all = _deviceProfileStore.GetAllProfiles();
            TabletProfile? chosen = null;
            if (binding is not null)
            {
                chosen = all.FirstOrDefault(p => string.Equals(p.LinkedDisplayFingerprint, binding.DisplayFingerprintSha256, StringComparison.OrdinalIgnoreCase));
            }
            chosen ??= all.FirstOrDefault();

            if (chosen is not null)
            {
                _activeTabletProfile = chosen;
                _suppressSmartDisplayFeedback = true;
                try
                {
                    _isAutoManageDisplayEnabled = binding is not null && chosen.Lifecycle.AutoManageDisplay;
                    OnPropertyChanged(nameof(IsAutoManageDisplayEnabled));
                    var stopOpt = DisplayStopPolicyOptions.FirstOrDefault(o => o.Policy == chosen.Lifecycle.StopPolicy);
                    if (stopOpt is not null) { _selectedDisplayStopPolicy = stopOpt; OnPropertyChanged(nameof(SelectedDisplayStopPolicy)); }
                    var posOpt = DisplayPositionOptions.FirstOrDefault(o => o.Preset == chosen.Display.PreferredPosition);
                    if (posOpt is not null) { _selectedDisplayPosition = posOpt; OnPropertyChanged(nameof(SelectedDisplayPosition)); }
                }
                finally
                {
                    _suppressSmartDisplayFeedback = false;
                }

                TabletProfileSummaryText =
                    $"Đề xuất hồ sơ: {chosen.CustomName} ({chosen.Display.PreferredWindowsWidth}x{chosen.Display.PreferredWindowsHeight}, {chosen.Streaming.BitrateBps / 1_000_000.0:0.#} Mbps) | Đang chọn phát: {SelectedBitrate.BitrateBps / 1_000_000.0:0.#} Mbps";
            }
        }
        catch (Exception ex)
        {
            DisplayLifecycleFileLogger.Write("STARTUP", $"PreloadProfileError={ex.Message}");
        }
    }

    public DisplayLifecyclePolicy GetEffectiveDisplayLifecyclePolicy()
    {
        int graceSeconds = ReconnectGracePeriodSeconds;
        if (_activeTabletProfile is not null)
        {
            return _activeTabletProfile.Lifecycle with
            {
                AutoManageDisplay = _isAutoManageDisplayEnabled,
                StopPolicy = _selectedDisplayStopPolicy.Policy,
                DisconnectGracePeriodSeconds = graceSeconds,
                DisablePolicyConfirmedByUser = _selectedDisplayStopPolicy.Policy == DisplayStopPolicy.DisableDummyPlug
                    ? (_activeTabletProfile.Lifecycle.DisablePolicyConfirmedByUser || _isAutoManageDisplayEnabled)
                    : _activeTabletProfile.Lifecycle.DisablePolicyConfirmedByUser
            };
        }

        return new DisplayLifecyclePolicy(
            AutoManageDisplay: _isAutoManageDisplayEnabled,
            StopPolicy: _selectedDisplayStopPolicy.Policy,
            DisconnectGracePeriodSeconds: graceSeconds,
            DisablePolicyConfirmedByUser: _selectedDisplayStopPolicy.Policy == DisplayStopPolicy.DisableDummyPlug);
    }

    /// <summary>
    /// Quy trình Shutdown thống nhất (Task 08B — BUG A):
    /// Idempotent, dùng CancellationToken độc lập có timeout hữu hạn, không bao giờ chặn UI thread bằng Wait/Result.
    /// Đảm bảo dừng input -> dừng streaming -> giải phóng DXGI/Encoder -> thực thi DisableDummyPlug/RestorePreSession -> xác minh -> xóa recovery marker.
    /// </summary>
    public async Task<(bool Succeeded, string Message)> ShutdownAsync(string reason = "WindowClose")
    {
        using var shutdownCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await _shutdownLock.WaitAsync(shutdownCts.Token).ConfigureAwait(false);
        try
        {
            if (_shutdownCompleted)
            {
                return (true, "Đã hoàn tất shutdown trước đó.");
            }
            _startupCts?.Cancel();
            StopUsbMonitor();
            ClearAutoStartOnDisconnect();
            FlushUserSettings();

            _isShuttingDown = true;
            _shutdownPhase = AppShutdownPhase.StoppingInput;
            DisplayLifecycleFileLogger.Write("SHUTDOWN", $"Reason={reason} Phase={_shutdownPhase}");

            if (_testWindow is not null)
            {
                RunOnUi(() => { try { _testWindow.Close(); } catch { } });
            }
            if (_imageQualityTestWindow is not null)
            {
                RunOnUi(() => { try { _imageQualityTestWindow.Close(); } catch { } });
            }

            try
            {
                await _inputController.EmergencyStopInputAsync($"App shutdown: {reason}").ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                DisplayLifecycleFileLogger.Write("SHUTDOWN", $"StopInputError={ex.Message}");
            }

            _shutdownPhase = AppShutdownPhase.StoppingStreaming;
            try
            {
                if (_streamingCoordinator.IsStreaming)
                {
                    await _streamingCoordinator.StopStreamingAsync($"App shutdown: {reason}").ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                DisplayLifecycleFileLogger.Write("SHUTDOWN", $"StopStreamingError={ex.Message}");
            }

            _shutdownPhase = AppShutdownPhase.ReleasingCapture;
            try
            {
                await _streamingCoordinator.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                DisplayLifecycleFileLogger.Write("SHUTDOWN", $"ReleaseCaptureError={ex.Message}");
            }

            _shutdownPhase = AppShutdownPhase.RestoringDisplay;
            DisplayLifecyclePolicy policy = GetEffectiveDisplayLifecyclePolicy();
            DisplayLifecycleFileLogger.Write("SHUTDOWN", $"Policy={policy.StopPolicy} AutoManagement={policy.AutoManageDisplay} DisableConfirmed={policy.DisablePolicyConfirmedByUser}");

            bool virtualOk = !_streamingCoordinator.IsStreaming && await EndVirtualDisplaySessionAsync().ConfigureAwait(false);
            bool displayOk = virtualOk;
            string displayMsg = "Không cần thay đổi màn hình.";
            try
            {
                if (virtualOk)
                    await Task.Run(_virtualBackend.RestoreCurrentExperimentOnExit).ConfigureAwait(false);
                DisplayTopologyOpResult dispRes = await _displayLifecycle.HandleAppExitAsync(policy, shutdownCts.Token).ConfigureAwait(false);
                displayOk = virtualOk && dispRes.Succeeded;
                displayMsg = virtualOk ? $"{dispRes.StatusCode}: {dispRes.Message}" : "Cần khôi phục topology màn hình ảo.";
                _shutdownPhase = AppShutdownPhase.VerifyingDisplay;
                DisplayLifecycleFileLogger.Write("SHUTDOWN", $"DisplayExitResult Ok={dispRes.Succeeded} Status={dispRes.StatusCode} Msg={dispRes.Message}");
            }
            catch (Exception ex)
            {
                displayOk = false;
                displayMsg = $"Lỗi khi ngắt/khôi phục màn hình: {ex.Message}";
                DisplayLifecycleFileLogger.Write("SHUTDOWN", $"DisplayExitException={ex.Message}");
            }

            SystemEvents.DisplaySettingsChanged -= OnSystemDisplaySettingsChanged;
            try { _inputController.Dispose(); } catch { }
            try { await _transport.DisposeAsync().ConfigureAwait(false); } catch { }
            try { _displayLifecycle.Dispose(); } catch { }

            if (displayOk)
            {
                _shutdownPhase = AppShutdownPhase.Completed;
                _shutdownCompleted = true;
                DisplayLifecycleFileLogger.Write("SHUTDOWN", "Completed=True");
                return (true, "Shutdown hoàn tất an toàn.");
            }

            _shutdownPhase = AppShutdownPhase.RecoveryRequired;
            DisplayLifecycleFileLogger.Write("SHUTDOWN", $"Completed=False Phase=RecoveryRequired Msg={displayMsg}");
            return (false, displayMsg);
        }
        catch (Exception ex)
        {
            _shutdownPhase = AppShutdownPhase.RecoveryRequired;
            DisplayLifecycleFileLogger.Write("SHUTDOWN", $"FatalShutdownException={ex.Message}");
            return (false, ex.Message);
        }
        finally
        {
            _shutdownLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_shutdownCompleted)
        {
            await ShutdownAsync("DisposeAsync").ConfigureAwait(false);
        }
    }
}
