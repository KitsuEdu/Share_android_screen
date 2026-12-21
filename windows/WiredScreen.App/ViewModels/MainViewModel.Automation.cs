using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using WiredScreen.Core.Models;
using WiredScreen.Core.Services;

namespace WiredScreen.App.ViewModels;

public enum PresentationTrigger
{
    ManualButton,
    SystemTray,
    AutomaticUsb,
    ApplicationStartup,
    Reconnect
}

public sealed partial class MainViewModel
{
    private UsbDeviceMonitorService? _usbMonitor;
    private readonly AutoStartCoordinator _autoStartCoordinator = new(TimeSpan.FromSeconds(20));
    private CancellationTokenSource? _autoStartTimeoutCts;
    private bool _manualStopSuppressAutoStart;
    private bool _manualDisconnectSuppressAutoConnect;
    private bool _wasStreamingBeforeDisconnect;
    private bool _resumeStreamingAfterUnlock;
    private bool _displayDiscoveryCompleted;
    private int _presentationInFlight;
    private long _requestCounter;
    private long _activeRequestId;
    private int _clickSequence;
    private bool _flowLoggedFirstSent;
    private bool _flowLoggedFirstDecoded;
    private System.Diagnostics.Stopwatch? _activeRequestSw;
    private string? _lastSeenDeviceHash;
    private string? _autoLaunchedDeviceHash;
    private string? _autoStartStageStatus;
    private string? _autoStartFailureReason;
    private int _autoStartInvocationCount;
    private readonly SemaphoreSlim _automationGate = new(1, 1);

    public int[] GracePeriodOptions { get; } = [5, 10, 15, 30, 60];
    public ObservableCollection<TrustedDeviceEntry> TrustedDevices { get; } = [];

    public event EventHandler<TrayMenuState>? TrayStateChanged;
    public event EventHandler<(string Title, string Message, bool IsWarning)>? NotificationRequested;

    public string? AutoStartStageStatus => _autoStartStageStatus;
    public string? AutoStartFailureReason => _autoStartFailureReason;
    public bool IsAutoStartPending => _autoStartCoordinator.IsPending;
    public int AutoStartInvocationCount => Volatile.Read(ref _autoStartInvocationCount);

    public bool LaunchAtStartup
    {
        get => _userSettings.Current.LaunchAtStartup;
        set
        {
            if (_userSettings.Current.LaunchAtStartup == value) return;
            if (!WindowsStartupService.Apply(value, _userSettings.Current.StartMinimized, out string msg))
            {
                AppendLog($"[Startup] {msg}");
                OnPropertyChanged();
                return;
            }
            _userSettings.Update(s => s.LaunchAtStartup = value, immediate: true);
            AppendLog($"[Startup] {msg}");
            OnPropertyChanged();
            NotifyTrayStateChanged();
        }
    }

    public bool StartMinimized
    {
        get => _userSettings.Current.StartMinimized;
        set
        {
            if (_userSettings.Current.StartMinimized == value) return;
            _userSettings.Update(s => s.StartMinimized = value, immediate: true);
            if (_userSettings.Current.LaunchAtStartup)
            {
                WindowsStartupService.Apply(true, value, out _);
            }
            OnPropertyChanged();
        }
    }

    public bool MinimizeToTrayOnClose
    {
        get => _userSettings.Current.MinimizeToTrayOnClose;
        set
        {
            if (_userSettings.Current.MinimizeToTrayOnClose == value) return;
            _userSettings.Update(s => s.MinimizeToTrayOnClose = value, immediate: true);
            OnPropertyChanged();
        }
    }

    public bool OnboardingCompleted
    {
        get => _userSettings.Current.OnboardingCompleted;
        set
        {
            if (_userSettings.Current.OnboardingCompleted == value) return;
            _userSettings.Update(s => s.OnboardingCompleted = value, immediate: true);
            OnPropertyChanged();
        }
    }

    public async Task HandleWindowsSessionLockedOrSuspendedAsync(string reason)
    {
        bool wasStreaming = _streamingCoordinator.IsStreaming;
        if (wasStreaming && !_manualStopSuppressAutoStart)
        {
            _resumeStreamingAfterUnlock = true;
        }

        PresentationFlowLogger.Log("PRESENTATION_CANCELLED", _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration,
            trigger: reason, elapsedMs: ActiveElapsedMs, detail: $"WasStreaming={wasStreaming} WillResume={_resumeStreamingAfterUnlock}");

        // Immediately release all touch contacts and stop streaming so Lock Screen is never captured or transmitted.
        try { await _inputController.EmergencyStopInputAsync(reason).ConfigureAwait(false); } catch { }
        if (wasStreaming)
        {
            try { await _streamingCoordinator.StopStreamingAsync($"Tạm dừng do {reason}").ConfigureAwait(false); } catch { }
            _transport.ClearVideoQueue();
        }
        AppendLog($"[Session] {reason} — đã tạm dừng phát hình và giải phóng cảm ứng an toàn.");
    }

    public async Task HandleWindowsSessionUnlockedOrResumedAsync(string reason)
    {
        if (!_resumeStreamingAfterUnlock || _manualStopSuppressAutoStart || _isShuttingDown)
        {
            _resumeStreamingAfterUnlock = false;
            return;
        }

        _resumeStreamingAfterUnlock = false;
        AppendLog($"[Session] {reason} — kiểm tra thiết bị và khôi phục phiên trình chiếu trước đó...");
        await RunOnUiActionAsync(RefreshDisplaySources).ConfigureAwait(false);

        if (_transport.IsClientAuthenticated && !_streamingCoordinator.IsStreaming && SelectedDisplaySource is { IsAvailable: true })
        {
            _autoStartCoordinator.BeginNewSession();
            _autoStartCoordinator.RequestPending(oneClick: true, DateTimeOffset.UtcNow);
            EvaluatePendingAutoStart(reason);
        }
        else if (AutoPresentOnUsb)
        {
            await HandleUsbTopologyEventAsync(PresentationTrigger.Reconnect).ConfigureAwait(false);
        }
    }

    public bool NotificationsEnabled
    {
        get => _userSettings.Current.NotificationsEnabled;
        set
        {
            if (_userSettings.Current.NotificationsEnabled == value) return;
            _userSettings.Update(s => s.NotificationsEnabled = value, immediate: true);
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Task 10.2 unified setting: "Tự động trình chiếu khi cắm USB".
    /// Replaces the two separate AutoConnectUsb + AutoStartStreaming toggles.
    /// Manual button ("Bắt đầu trình chiếu") always runs the full connect-and-stream flow regardless of this flag.
    /// </summary>
    public bool AutoPresentOnUsb
    {
        get => _userSettings.Current.AutoPresentOnUsb;
        set
        {
            if (_userSettings.Current.AutoPresentOnUsb == value) return;
            _userSettings.Update(s =>
            {
                s.AutoPresentOnUsb = value;
                s.AutoConnectUsb = value;
                s.AutoStartStreaming = value;
            }, immediate: true);
            OnPropertyChanged();
            OnPropertyChanged(nameof(AutoConnectUsb));
            OnPropertyChanged(nameof(AutoStartStreaming));
            OnPropertyChanged(nameof(NeedsTrustedDeviceHint));
            RefreshDerivedUiProperties();
            NotifyTrayStateChanged();
            if (value)
            {
                if (_transport.IsClientAuthenticated && !_streamingCoordinator.IsStreaming && !_manualStopSuppressAutoStart)
                {
                    EvaluatePendingAutoStart("AutoPresentOnUsbEnabled");
                }
                else
                {
                    _ = HandleUsbTopologyEventAsync(PresentationTrigger.AutomaticUsb);
                }
            }
            else
            {
                CancelAutoStartTimeoutWatcher();
                if (!_autoStartCoordinator.IsOneClickRequested)
                {
                    _autoStartCoordinator.ClearPending();
                    SetAutoStartFeedback(null, null);
                }
            }
        }
    }

    // Backwards-compatible aliases pointing to unified AutoPresentOnUsb.
    public bool AutoConnectUsb
    {
        get => AutoPresentOnUsb;
        set => AutoPresentOnUsb = value;
    }

    public bool AutoStartStreaming
    {
        get => AutoPresentOnUsb;
        set => AutoPresentOnUsb = value;
    }

    public bool NeedsTrustedDeviceHint => AutoPresentOnUsb && !HasTrustedDevices;

    public bool AutoLaunchAndroidClient
    {
        get => _userSettings.Current.AutoLaunchAndroidClient;
        set
        {
            if (_userSettings.Current.AutoLaunchAndroidClient == value) return;
            _userSettings.Update(s => s.AutoLaunchAndroidClient = value, immediate: true);
            OnPropertyChanged();
        }
    }

    public int ReconnectGracePeriodSeconds
    {
        get => _userSettings.Current.ReconnectGracePeriodSeconds;
        set
        {
            int clamped = value is 5 or 10 or 15 or 30 or 60 ? value : 15;
            if (_userSettings.Current.ReconnectGracePeriodSeconds == clamped) return;
            _userSettings.Update(s => s.ReconnectGracePeriodSeconds = clamped, immediate: true);
            OnPropertyChanged();
        }
    }

    public bool HasTrustedDevices => TrustedDevices.Count > 0;
    public bool IsCurrentDeviceTrusted =>
        SelectedDevice is { } d && IsDeviceTrusted(d.Serial);

    public RelayCommand TrustCurrentDeviceCommand { get; private set; } = null!;
    public RelayCommand ForgetTrustedDeviceCommand { get; private set; } = null!;

    private void InitializeTask10Automation()
    {
        ReloadTrustedDevicesUi();

        TrustCurrentDeviceCommand = new RelayCommand(() =>
        {
            if (SelectedDevice is { IsAuthorized: true } d)
            {
                TrustDevice(d);
            }
            return Task.CompletedTask;
        });

        ForgetTrustedDeviceCommand = new RelayCommand(() =>
        {
            if (SelectedDevice is { } d)
            {
                ForgetDevice(ComputeDeviceHash(d.Serial));
            }
            else if (TrustedDevices.Count > 0)
            {
                ForgetDevice(TrustedDevices[0].DeviceHash);
            }
            return Task.CompletedTask;
        });

        _usbMonitor = new UsbDeviceMonitorService(_adbClient);
        _usbMonitor.LogEmitted += (_, msg) => AppendLog(msg);
        _usbMonitor.DevicesChanged += (_, _) => _ = HandleUsbTopologyEventAsync(PresentationTrigger.AutomaticUsb);
    }

    public void StartUsbMonitor() => _usbMonitor?.Start();
    public void StopUsbMonitor()
    {
        CancelAutoStartTimeoutWatcher();
        _usbMonitor?.Stop();
    }

    public void MarkManualStop()
    {
        _manualStopSuppressAutoStart = true;
        _wasStreamingBeforeDisconnect = false;
        CancelAutoStartTimeoutWatcher();
        _autoStartCoordinator.ResetAfterStreamStopped();
        SetAutoStartFeedback(null, null);
    }

    public void MarkManualDisconnect()
    {
        _manualDisconnectSuppressAutoConnect = true;
        _wasStreamingBeforeDisconnect = false;
        ClearAutoStartOnDisconnect();
    }

    private long ActiveElapsedMs => _activeRequestSw?.ElapsedMilliseconds ?? 0;

    private string FormatFlowStateSnapshot() =>
        $"Busy={IsBusy}, Conn={_transport.IsRunning}, Auth={_transport.IsClientAuthenticated}, Stream={_streamingCoordinator.IsStreaming}, " +
        $"PresInFlight={Volatile.Read(ref _presentationInFlight)}, AutoPresent={AutoPresentOnUsb}, Trusted={IsCurrentDeviceTrusted}, " +
        $"HasDev={SelectedDevice is not null}, DevAuth={SelectedDevice?.IsAuthorized ?? false}, " +
        $"HasDisp={SelectedDisplaySource is not null}, DispAvail={SelectedDisplaySource?.IsAvailable ?? false}, DispDone={_displayDiscoveryCompleted}, " +
        $"AutoManageDisp={_isAutoManageDisplayEnabled}, Pending={_autoStartCoordinator.IsPending}, OneClick={_autoStartCoordinator.IsOneClickRequested}, " +
        $"StartInFlight={_autoStartCoordinator.IsStartInFlight}, ManStop={_manualStopSuppressAutoStart}, ManDisc={_manualDisconnectSuppressAutoConnect}, " +
        $"CanStart={CanStartStreaming()}, CanPrimary={PrimaryActionCommand?.CanExecute(null) ?? false}, " +
        $"GateCount={_automationGate.CurrentCount}, Gen={_autoStartCoordinator.CurrentSessionGeneration}";

    private void ClearAutoStartOnDisconnect()
    {
        if (_autoStartCoordinator.IsPending || _autoStartCoordinator.IsStartInFlight)
        {
            PresentationFlowLogger.Log("AUTOSTART_PENDING_CLEARED", _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration,
                elapsedMs: ActiveElapsedMs, detail: $"Reason=DisconnectOrShutdown | {FormatFlowStateSnapshot()}");
        }
        CancelAutoStartTimeoutWatcher();
        _autoStartCoordinator.CancelForDisconnectOrShutdown();
        SetAutoStartFeedback(null, null);
    }

    private void NotifyAutoStartManualStop()
    {
        CancelAutoStartTimeoutWatcher();
        _autoStartCoordinator.ResetAfterStreamStopped();
        SetAutoStartFeedback(null, null);
    }

    private void NotifyAutoStartStreamAttemptCompleted(bool succeeded, string? failureReason)
    {
        CancelAutoStartTimeoutWatcher();
        _autoStartCoordinator.MarkStartCompleted(succeeded, failureReason);
        SetAutoStartFeedback(
            stageStatus: succeeded ? "Đang phát hình" : null,
            failureReason: succeeded ? null : failureReason);
    }

    public static string ComputeDeviceHash(string serial)
    {
        if (string.IsNullOrWhiteSpace(serial)) return string.Empty;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(serial.Trim())));
    }

    public bool IsDeviceTrusted(string? serial)
    {
        if (string.IsNullOrWhiteSpace(serial)) return false;
        string hash = ComputeDeviceHash(serial);
        return _userSettings.Current.TrustedDevices.Any(t => string.Equals(t.DeviceHash, hash, StringComparison.OrdinalIgnoreCase));
    }

    public void TrustDevice(AndroidDeviceInfo device)
    {
        string hash = ComputeDeviceHash(device.Serial);
        if (string.IsNullOrEmpty(hash)) return;
        string name = string.IsNullOrWhiteSpace(device.Model) ? "Máy tính bảng Android" : device.Model;
        _userSettings.Update(s =>
        {
            var existing = s.TrustedDevices.FirstOrDefault(t => string.Equals(t.DeviceHash, hash, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                existing.DisplayName = name;
                existing.LastConnectedUtc = DateTimeOffset.UtcNow;
            }
            else
            {
                s.TrustedDevices.Add(new TrustedDeviceEntry
                {
                    DeviceHash = hash,
                    DisplayName = name,
                    LastConnectedUtc = DateTimeOffset.UtcNow
                });
            }
        }, immediate: true);
        ReloadTrustedDevicesUi();
        AppendLog($"[Thiết bị tin cậy] Đã ghi nhớ '{name}'.");
        if (AutoPresentOnUsb && !_manualStopSuppressAutoStart)
        {
            _ = HandleUsbTopologyEventAsync(PresentationTrigger.AutomaticUsb);
        }
        else
        {
            EvaluatePendingAutoStart("DeviceTrusted");
        }
    }

    public void ForgetDevice(string deviceHash)
    {
        if (string.IsNullOrWhiteSpace(deviceHash)) return;
        _userSettings.Update(s =>
        {
            s.TrustedDevices.RemoveAll(t => string.Equals(t.DeviceHash, deviceHash, StringComparison.OrdinalIgnoreCase));
        }, immediate: true);
        ReloadTrustedDevicesUi();
        AppendLog("[Thiết bị tin cậy] Đã xóa thiết bị khỏi danh sách tin cậy.");
    }

    private void ReloadTrustedDevicesUi()
    {
        RunOnUi(() =>
        {
            TrustedDevices.Clear();
            foreach (var entry in _userSettings.Current.TrustedDevices)
            {
                TrustedDevices.Add(entry);
            }
            OnPropertyChanged(nameof(HasTrustedDevices));
            OnPropertyChanged(nameof(IsCurrentDeviceTrusted));
            OnPropertyChanged(nameof(NeedsTrustedDeviceHint));
        });
    }

    private void SetAutoStartFeedback(string? stageStatus, string? failureReason)
    {
        RunOnUi(() =>
        {
            if (string.Equals(_autoStartStageStatus, stageStatus, StringComparison.Ordinal) &&
                string.Equals(_autoStartFailureReason, failureReason, StringComparison.Ordinal))
            {
                return;
            }

            _autoStartStageStatus = stageStatus;
            _autoStartFailureReason = failureReason;
            OnPropertyChanged(nameof(AutoStartStageStatus));
            OnPropertyChanged(nameof(AutoStartFailureReason));
            OnPropertyChanged(nameof(IsAutoStartPending));
            RefreshDerivedUiProperties();
            NotifyTrayStateChanged();
        });
    }

    private void ArmAutoStartTimeoutWatcher(long generation)
    {
        CancelAutoStartTimeoutWatcher();
        var cts = new CancellationTokenSource();
        _autoStartTimeoutCts = cts;
        var timeout = _autoStartCoordinator.PendingTimeout;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(timeout, cts.Token).ConfigureAwait(false);
                if (!cts.IsCancellationRequested && generation == _autoStartCoordinator.CurrentSessionGeneration)
                {
                    EvaluatePendingAutoStart("PendingTimeout");
                }
            }
            catch (OperationCanceledException) { }
        }, cts.Token);
    }

    private void CancelAutoStartTimeoutWatcher()
    {
        var old = Interlocked.Exchange(ref _autoStartTimeoutCts, null);
        if (old is not null)
        {
            try { old.Cancel(); } catch { }
            old.Dispose();
        }
    }

    private AutoStartInputs BuildAutoStartInputs()
    {
        bool displayReady = SelectedDisplaySource is { IsAvailable: true };
        string? displayReason = SelectedDisplaySource is { IsAvailable: false } src
            ? src.StatusReason
            : null;
        return new AutoStartInputs(
            AutoStartSettingEnabled: AutoPresentOnUsb,
            OneClickRequested: _autoStartCoordinator.IsOneClickRequested,
            IsDeviceTrusted: SelectedDevice is { IsAuthorized: true } d && IsDeviceTrusted(d.Serial),
            IsManualStopSuppressed: _manualStopSuppressAutoStart,
            IsManualDisconnectSuppressed: _manualDisconnectSuppressAutoConnect,
            IsTransportConnectedAndAuthenticated: _transport.IsClientAuthenticated,
            IsDisplaySourceReady: displayReady,
            IsDisplayDiscoveryCompleted: _displayDiscoveryCompleted,
            IsStreamingActive: _streamingCoordinator.IsStreaming,
            IsBusy: IsBusy,
            IsShuttingDown: _isShuttingDown,
            IsInGracePeriod: UiState == AppUiState.ReconnectingGracePeriod,
            IsStartInFlight: _autoStartCoordinator.IsStartInFlight,
            DisplayUnavailableReason: displayReason);
    }

    /// <summary>
    /// Single unified event-driven evaluator for both manual One-Click ("Bắt đầu trình chiếu")
    /// and automatic USB presentation ("Tự động trình chiếu khi cắm USB").
    /// </summary>
    private void EvaluatePendingAutoStart(string trigger)
    {
        RunOnUi(() =>
        {
            AutoStartInputs inputs = BuildAutoStartInputs();
            AutoStartDecision decision = _autoStartCoordinator.Evaluate(inputs, DateTimeOffset.UtcNow);
            PresentationFlowLogger.Log("AUTOSTART_EVALUATED", _activeRequestId, decision.SessionGeneration,
                trigger: trigger, elapsedMs: ActiveElapsedMs, detail: $"Decision={decision.Kind} Reason='{decision.Reason}' | {FormatFlowStateSnapshot()}");

            switch (decision.Kind)
            {
                case AutoStartActionKind.None:
                    if (!_autoStartCoordinator.IsPending && !_autoStartCoordinator.IsStartInFlight)
                    {
                        CancelAutoStartTimeoutWatcher();
                        if (_streamingCoordinator.IsStreaming)
                        {
                            SetAutoStartFeedback("Đang phát hình", null);
                        }
                        else if (string.IsNullOrEmpty(_autoStartFailureReason))
                        {
                            SetAutoStartFeedback(null, null);
                        }
                    }
                    break;

                case AutoStartActionKind.WaitPending:
                    if (_autoStartTimeoutCts is null)
                    {
                        ArmAutoStartTimeoutWatcher(decision.SessionGeneration);
                    }
                    SetAutoStartFeedback(decision.StageStatus, null);
                    AppendLog($"[Presentation:{trigger}] Đang chờ: {decision.Reason}");
                    break;

                case AutoStartActionKind.Blocked:
                    CancelAutoStartTimeoutWatcher();
                    SetAutoStartFeedback(null, null);
                    PresentationFlowLogger.Log("AUTOSTART_BLOCKED", _activeRequestId, decision.SessionGeneration,
                        trigger: trigger, elapsedMs: ActiveElapsedMs, detail: decision.Reason);
                    AppendLog($"[Presentation:{trigger}] Tạm dừng: {decision.Reason}");
                    break;

                case AutoStartActionKind.Failed:
                    CancelAutoStartTimeoutWatcher();
                    SetAutoStartFeedback(null, decision.Reason);
                    PresentationFlowLogger.Log("PRESENTATION_FAILED", _activeRequestId, decision.SessionGeneration,
                        trigger: trigger, elapsedMs: ActiveElapsedMs, detail: decision.Reason);
                    AppendLog($"[Presentation:{trigger}] Không thể bắt đầu trình chiếu: {decision.Reason}");
                    EmitUserNotification("WiredScreen", $"Không thể bắt đầu trình chiếu: {decision.Reason}", isWarning: true);
                    break;

                case AutoStartActionKind.StartNow:
                    CancelAutoStartTimeoutWatcher();
                    int n = Interlocked.Increment(ref _autoStartInvocationCount);
                    SetAutoStartFeedback("Đang bắt đầu trình chiếu…", null);
                    SetUiState(AppUiState.Starting);
                    AppendLog($"[Presentation:{trigger}] Đủ điều kiện — bắt đầu trình chiếu (Lần #{n}, Gen={decision.SessionGeneration}).");
                    _ = LaunchAutoStartStreamingAsync(decision.SessionGeneration);
                    break;
            }
        });
    }

    private async Task LaunchAutoStartStreamingAsync(long expectedGeneration)
    {
        if (expectedGeneration != _autoStartCoordinator.CurrentSessionGeneration || _isShuttingDown || !_transport.IsClientAuthenticated)
        {
            NotifyAutoStartStreamAttemptCompleted(false, null);
            return;
        }

        await StartStreamingAsync();
        RunOnUi(() =>
        {
            if (_streamingCoordinator.IsStreaming)
            {
                SetUiState(AppUiState.Streaming);
            }
            else if (_transport.IsClientAuthenticated)
            {
                SetUiState(AppUiState.Ready);
            }
            else if (UiState != AppUiState.ReconnectingGracePeriod && UiState != AppUiState.RecoveryRequired)
            {
                SetUiState(AppUiState.Error);
            }
        });
    }

    /// <summary>
    /// TASK 10.2 Unified Session Command — single entry point for starting presentation
    /// from Main Window button, System Tray, USB plug-in, app startup, or reconnect.
    /// Manual triggers ALWAYS execute the full connect -> auth -> display -> stream -> input flow,
    /// even when AutoPresentOnUsb is OFF. Automatic triggers strictly require AutoPresentOnUsb + Trusted Device.
    /// </summary>
    public async Task StartPresentationAsync(PresentationTrigger trigger)
    {
        bool isManual = trigger is PresentationTrigger.ManualButton or PresentationTrigger.SystemTray;

        if (_streamingCoordinator.IsStreaming || _isShuttingDown || _virtualBusy)
        {
            PresentationFlowLogger.Log("PRESENTATION_GUARD_EVALUATED", _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration,
                trigger: trigger.ToString(), detail: $"EarlyReturn=(Streaming={_streamingCoordinator.IsStreaming},ShuttingDown={_isShuttingDown})");
            return;
        }

        if (Interlocked.CompareExchange(ref _presentationInFlight, 1, 0) != 0)
        {
            PresentationFlowLogger.Log("PRESENTATION_GUARD_EVALUATED", _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration,
                trigger: trigger.ToString(), detail: "EarlyReturn=PresentationInFlight");
            return;
        }

        long reqId = Interlocked.Increment(ref _requestCounter);
        _activeRequestId = reqId;
        _activeRequestSw = System.Diagnostics.Stopwatch.StartNew();
        _flowLoggedFirstSent = false;
        _flowLoggedFirstDecoded = false;
        PresentationFlowLogger.Log("PRESENTATION_REQUEST_CREATED", reqId, _autoStartCoordinator.CurrentSessionGeneration,
            trigger: trigger.ToString(), clickSequence: _clickSequence, detail: FormatFlowStateSnapshot());

        try
        {
            PresentationFlowLogger.Log("PRESENTATION_ENTER", reqId, _autoStartCoordinator.CurrentSessionGeneration,
                trigger: trigger.ToString(), clickSequence: _clickSequence, elapsedMs: ActiveElapsedMs);

            if (isManual)
            {
                _manualDisconnectSuppressAutoConnect = false;
                _manualStopSuppressAutoStart = false;
            }
            else if (!AutoPresentOnUsb || _manualDisconnectSuppressAutoConnect || _manualStopSuppressAutoStart)
            {
                PresentationFlowLogger.Log("PRESENTATION_GUARD_EVALUATED", reqId, _autoStartCoordinator.CurrentSessionGeneration,
                    trigger: trigger.ToString(), elapsedMs: ActiveElapsedMs, detail: $"EarlyReturn=AutoBlocked | {FormatFlowStateSnapshot()}");
                return;
            }

            // Ensure device info is up to date when not yet connected.
            if (!_transport.IsRunning && !_transport.IsClientAuthenticated)
            {
                await RefreshDevicesAsync();

                AndroidDeviceInfo? dev = null;
                int devCount = 0;
                RunOnUi(() => { dev = SelectedDevice; devCount = Devices.Count; });

                if (dev is null)
                {
                    PresentationFlowLogger.Log("PRESENTATION_FAILED", reqId, _autoStartCoordinator.CurrentSessionGeneration,
                        trigger: trigger.ToString(), elapsedMs: ActiveElapsedMs, detail: "EarlyReturn=NoUsbDevice");
                    if (isManual) SetAutoStartFeedback(null, "Chưa phát hiện máy tính bảng USB.");
                    return;
                }

                if (dev.IsUnauthorized)
                {
                    string msg = "Chờ xác nhận quyền USB Debugging trên máy tính bảng.";
                    PresentationFlowLogger.Log("PRESENTATION_FAILED", reqId, _autoStartCoordinator.CurrentSessionGeneration,
                        trigger: trigger.ToString(), elapsedMs: ActiveElapsedMs, detail: "EarlyReturn=DeviceUnauthorized");
                    SetAutoStartFeedback(null, msg);
                    EmitUserNotification("WiredScreen", msg, isWarning: true);
                    return;
                }

                if (!isManual && !IsDeviceTrusted(dev.Serial))
                {
                    PresentationFlowLogger.Log("AUTOSTART_BLOCKED", reqId, _autoStartCoordinator.CurrentSessionGeneration,
                        trigger: trigger.ToString(), elapsedMs: ActiveElapsedMs, detail: "EarlyReturn=UntrustedDevice");
                    AppendLog("[Presentation] Phát hiện thiết bị chưa tin cậy — chờ người dùng xác nhận.");
                    EmitUserNotification("WiredScreen", $"Phát hiện {dev.Model}. Hãy xác nhận tin cậy để tự động trình chiếu.");
                    return;
                }

                if (!isManual && devCount > 1)
                {
                    PresentationFlowLogger.Log("AUTOSTART_BLOCKED", reqId, _autoStartCoordinator.CurrentSessionGeneration,
                        trigger: trigger.ToString(), elapsedMs: ActiveElapsedMs, detail: $"EarlyReturn=MultipleDevices({devCount})");
                    AppendLog("[Presentation] Phát hiện nhiều thiết bị USB — không tự động chọn.");
                    return;
                }

                // Record active device hash BEFORE ConnectAsync so concurrent HandleUsbTopologyEventAsync
                // never mistakes the same device for a newly plugged-in cable and calls BeginNewSession().
                string devHash = ComputeDeviceHash(dev.Serial);
                _lastSeenDeviceHash = devHash;

                long sessGen = _autoStartCoordinator.BeginNewSession();
                _autoStartCoordinator.RequestPending(oneClick: isManual, DateTimeOffset.UtcNow);
                PresentationFlowLogger.Log("AUTOSTART_PENDING_CREATED", reqId, sessGen,
                    trigger: trigger.ToString(), elapsedMs: ActiveElapsedMs, detail: $"OneClick={isManual}");
                ArmAutoStartTimeoutWatcher(sessGen);
                SetAutoStartFeedback("Đang kết nối máy tính bảng…", null);

                await RunOnUiAsync(async () =>
                {
                    if (CanConnect()) await ConnectAsync();
                    else PresentationFlowLogger.Log("PRESENTATION_GUARD_EVALUATED", reqId, sessGen,
                        trigger: trigger.ToString(), elapsedMs: ActiveElapsedMs, detail: $"CanConnect=False | {FormatFlowStateSnapshot()}");
                });

                if (AutoLaunchAndroidClient && !_transport.IsClientAuthenticated)
                {
                    if (!string.Equals(_autoLaunchedDeviceHash, devHash, StringComparison.OrdinalIgnoreCase))
                    {
                        _autoLaunchedDeviceHash = devHash;
                        bool woke = await _adbClient.WakeClientForAutoConnectAsync(dev.Serial).ConfigureAwait(false);
                        AppendLog(woke
                            ? "[Presentation] Đã gửi yêu cầu mở ứng dụng Android trên máy tính bảng."
                            : "[Presentation] Không thể tự mở ứng dụng Android — vui lòng mở WiredScreen trên máy tính bảng.");
                    }
                }
            }
            else if (_transport.IsClientAuthenticated && !_streamingCoordinator.IsStreaming)
            {
                long sessGen = _autoStartCoordinator.CurrentSessionGeneration;
                if (isManual)
                {
                    sessGen = _autoStartCoordinator.BeginNewSession();
                    _autoStartCoordinator.RequestPending(oneClick: true, DateTimeOffset.UtcNow);
                }
                else
                {
                    _autoStartCoordinator.RequestPending(oneClick: false, DateTimeOffset.UtcNow);
                }
                PresentationFlowLogger.Log("AUTOSTART_PENDING_CREATED", reqId, sessGen,
                    trigger: trigger.ToString(), elapsedMs: ActiveElapsedMs, detail: $"AlreadyConnected=True OneClick={isManual}");
                ArmAutoStartTimeoutWatcher(sessGen);
            }

            EvaluatePendingAutoStart(trigger.ToString());
        }
        catch (Exception ex)
        {
            PresentationFlowLogger.LogException("PRESENTATION_FAILED", ex, reqId, _autoStartCoordinator.CurrentSessionGeneration);
            SetAutoStartFeedback(null, $"Không thể bắt đầu trình chiếu: {ex.Message}");
            AppendLog($"[Presentation:{trigger}] Lỗi: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _presentationInFlight, 0);
            NotifyTrayStateChanged();
        }
    }

    public Task RequestOneClickConnectAndStreamAsync() =>
        StartPresentationAsync(PresentationTrigger.ManualButton);

    private async Task HandleUsbTopologyEventAsync(PresentationTrigger trigger = PresentationTrigger.AutomaticUsb)
    {
        if (!await _automationGate.WaitAsync(0).ConfigureAwait(false))
            return;
        try
        {
            await RefreshDevicesAsync().ConfigureAwait(false);

            AndroidDeviceInfo? dev = null;
            bool isRunning = false;
            RunOnUi(() =>
            {
                dev = SelectedDevice;
                isRunning = _transport.IsRunning;
            });

            if (dev is null)
            {
                _lastSeenDeviceHash = null;
                _autoLaunchedDeviceHash = null;
                _manualDisconnectSuppressAutoConnect = false;
                _manualStopSuppressAutoStart = false;
                _wasStreamingBeforeDisconnect = false;
                ClearAutoStartOnDisconnect();
                NotifyTrayStateChanged();
                return;
            }

            string hash = ComputeDeviceHash(dev.Serial);
            if (!string.Equals(_lastSeenDeviceHash, hash, StringComparison.OrdinalIgnoreCase))
            {
                _lastSeenDeviceHash = hash;
                _manualStopSuppressAutoStart = false;
                // TASK 10.3 P0 FIX: NEVER call BeginNewSession() if a manual/pending presentation request
                // is already active (or transport is already running) — otherwise a concurrent adb track-devices
                // event wipes _oneClickRequested/_pendingRequested right after Click #1!
                if (!_autoStartCoordinator.IsPending && !_autoStartCoordinator.IsStartInFlight &&
                    Volatile.Read(ref _presentationInFlight) == 0 && !isRunning)
                {
                    _autoStartCoordinator.BeginNewSession();
                    PresentationFlowLogger.Log("PRESENTATION_GUARD_EVALUATED", _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration,
                        trigger: "UsbDeviceHashChanged", detail: "BeginNewSession=Executed (no active request)");
                }
                else
                {
                    PresentationFlowLogger.Log("PRESENTATION_GUARD_EVALUATED", _activeRequestId, _autoStartCoordinator.CurrentSessionGeneration,
                        trigger: "UsbDeviceHashChanged", detail: $"BeginNewSession=Skipped (preserving active request) | {FormatFlowStateSnapshot()}");
                }
            }

            if (!dev.IsAuthorized)
            {
                EmitUserNotification("WiredScreen", "Máy tính bảng chưa cấp quyền kết nối USB.", isWarning: true);
                return;
            }

            if (!AutoPresentOnUsb || _manualDisconnectSuppressAutoConnect)
                return;

            if (isRunning && _transport.IsClientAuthenticated && !_streamingCoordinator.IsStreaming && !_manualStopSuppressAutoStart)
            {
                EvaluatePendingAutoStart("UsbEventAlreadyConnected");
                return;
            }

            if (!isRunning)
            {
                await StartPresentationAsync(trigger).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            AppendLog($"[Automation] Lỗi xử lý sự kiện USB: {ex.Message}");
        }
        finally
        {
            _automationGate.Release();
            NotifyTrayStateChanged();
        }
    }

    private Task RunOnUiAsync(Func<Task> action)
    {
        if (_dispatcher.CheckAccess()) return action();
        var tcs = new TaskCompletionSource();
        _dispatcher.BeginInvoke(async () =>
        {
            try
            {
                await action();
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    private Task RunOnUiActionAsync(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }
        return _dispatcher.InvokeAsync(action).Task;
    }

    public void EmitUserNotification(string title, string message, bool isWarning = false)
    {
        if (!NotificationsEnabled) return;
        NotificationRequested?.Invoke(this, (title, message, isWarning));
    }

    public TrayMenuState BuildTrayMenuState()
    {
        bool streaming = _streamingCoordinator.IsStreaming;
        bool connected = _transport.IsClientAuthenticated;
        bool canStart = !streaming && (_transport.IsClientAuthenticated || (SelectedDevice is { IsAuthorized: true } && !_transport.IsRunning));
        string header = streaming
            ? "WiredScreen · Đang phát"
            : !string.IsNullOrWhiteSpace(_autoStartStageStatus)
                ? $"WiredScreen · {_autoStartStageStatus}"
                : connected ? "WiredScreen · Đã kết nối" : "WiredScreen";
        string deviceLine = (connected || streaming) && !string.IsNullOrWhiteSpace(TabletNameText)
            ? $"● {TabletNameText}"
            : SelectedDevice is not null ? SelectedDevice.DisplayName : "Chưa kết nối máy tính bảng";
        string streamLine = streaming
            ? ProfileSummaryText
            : !string.IsNullOrWhiteSpace(_autoStartFailureReason) ? _autoStartFailureReason : string.Empty;

        return new TrayMenuState(
            StatusHeader: header,
            DeviceLine: deviceLine,
            StreamLine: streamLine,
            IsConnected: connected,
            IsStreaming: streaming,
            CanStartPresentation: canStart && !IsPreparingPresentation,
            AutoPresentOnUsbEnabled: AutoPresentOnUsb,
            LaunchAtStartupEnabled: LaunchAtStartup);
    }

    public void NotifyTrayStateChanged() => RunOnUi(() => TrayStateChanged?.Invoke(this, BuildTrayMenuState()));
}
