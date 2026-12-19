using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using WiredScreen.Core.Models;
using WiredScreen.Core.Services;

namespace WiredScreen.App.ViewModels;

public sealed partial class MainViewModel
{
    private UsbDeviceMonitorService? _usbMonitor;
    private readonly AutoStartCoordinator _autoStartCoordinator = new(TimeSpan.FromSeconds(20));
    private CancellationTokenSource? _autoStartTimeoutCts;
    private bool _manualStopSuppressAutoStart;
    private bool _manualDisconnectSuppressAutoConnect;
    private bool _wasStreamingBeforeDisconnect;
    private bool _displayDiscoveryCompleted;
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

    public bool AutoConnectUsb
    {
        get => _userSettings.Current.AutoConnectUsb;
        set
        {
            if (_userSettings.Current.AutoConnectUsb == value) return;
            _userSettings.Update(s => s.AutoConnectUsb = value, immediate: true);
            OnPropertyChanged();
            NotifyTrayStateChanged();
            if (value)
            {
                _ = HandleUsbTopologyEventAsync();
            }
        }
    }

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

    public bool AutoStartStreaming
    {
        get => _userSettings.Current.AutoStartStreaming;
        set
        {
            if (_userSettings.Current.AutoStartStreaming == value) return;
            _userSettings.Update(s => s.AutoStartStreaming = value, immediate: true);
            OnPropertyChanged();
            RefreshDerivedUiProperties();
            NotifyTrayStateChanged();
            if (value)
            {
                EvaluatePendingAutoStart("AutoStartSettingEnabled");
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
        _usbMonitor.DevicesChanged += (_, _) => _ = HandleUsbTopologyEventAsync();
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

    private void ClearAutoStartOnDisconnect()
    {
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
        EvaluatePendingAutoStart("DeviceTrusted");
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
            AutoStartSettingEnabled: AutoStartStreaming,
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
    /// Single unified event-driven evaluator for AutoStart and One-Click Connection.
    /// Zero polling, zero fixed Task.Delay race workarounds, and guaranteed at-most-once launch per session.
    /// </summary>
    private void EvaluatePendingAutoStart(string trigger)
    {
        RunOnUi(() =>
        {
            AutoStartInputs inputs = BuildAutoStartInputs();
            AutoStartDecision decision = _autoStartCoordinator.Evaluate(inputs, DateTimeOffset.UtcNow);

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
                    AppendLog($"[AutoStart:{trigger}] Đang chờ: {decision.Reason}");
                    break;

                case AutoStartActionKind.Blocked:
                    CancelAutoStartTimeoutWatcher();
                    SetAutoStartFeedback(null, null);
                    AppendLog($"[AutoStart:{trigger}] Tạm dừng: {decision.Reason}");
                    break;

                case AutoStartActionKind.Failed:
                    CancelAutoStartTimeoutWatcher();
                    SetAutoStartFeedback(null, decision.Reason);
                    AppendLog($"[AutoStart:{trigger}] Không thể tự phát hình: {decision.Reason}");
                    EmitUserNotification("WiredScreen", $"Không thể tự phát hình: {decision.Reason}", isWarning: true);
                    break;

                case AutoStartActionKind.StartNow:
                    CancelAutoStartTimeoutWatcher();
                    int n = Interlocked.Increment(ref _autoStartInvocationCount);
                    SetAutoStartFeedback("Đang bắt đầu phát hình…", null);
                    SetUiState(AppUiState.Starting);
                    AppendLog($"[AutoStart:{trigger}] Đủ điều kiện — bắt đầu phát hình tự động (Lần #{n}, Gen={decision.SessionGeneration}).");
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
    }

    /// <summary>
    /// Unified One-Click Connection flow triggered when the user clicks "Kết nối và phát hình".
    /// Works seamlessly whether the tablet is already authenticated or needs USB tunnel + handshake first.
    /// </summary>
    public async Task RequestOneClickConnectAndStreamAsync()
    {
        _manualDisconnectSuppressAutoConnect = false;
        _manualStopSuppressAutoStart = false;
        SetAutoStartFeedback("Đang kết nối…", null);

        if (!_transport.IsRunning && !_transport.IsClientAuthenticated)
        {
            _autoStartCoordinator.BeginNewSession();
            _autoStartCoordinator.RequestPending(oneClick: true, DateTimeOffset.UtcNow);
            ArmAutoStartTimeoutWatcher(_autoStartCoordinator.CurrentSessionGeneration);

            await RefreshDevicesAsync();
            if (!CanConnect())
            {
                if (SelectedDevice is null)
                {
                    _autoStartCoordinator.ClearPending("Chưa phát hiện máy tính bảng USB.");
                    CancelAutoStartTimeoutWatcher();
                    SetAutoStartFeedback(null, "Chưa phát hiện máy tính bảng USB.");
                }
                else if (SelectedDevice.IsUnauthorized)
                {
                    _autoStartCoordinator.ClearPending("Hãy xác nhận quyền USB Debugging trên máy tính bảng.");
                    CancelAutoStartTimeoutWatcher();
                    SetAutoStartFeedback(null, "Hãy xác nhận quyền USB Debugging trên máy tính bảng.");
                }
                return;
            }

            await ConnectAsync();

            if (AutoLaunchAndroidClient && SelectedDevice is { IsAuthorized: true } dev && !_transport.IsClientAuthenticated)
            {
                string hash = ComputeDeviceHash(dev.Serial);
                if (!string.Equals(_autoLaunchedDeviceHash, hash, StringComparison.OrdinalIgnoreCase))
                {
                    _autoLaunchedDeviceHash = hash;
                    bool woke = await _adbClient.WakeClientForAutoConnectAsync(dev.Serial);
                    AppendLog(woke
                        ? "[OneClick] Đã gửi yêu cầu mở ứng dụng Android trên máy tính bảng."
                        : "[OneClick] Không thể tự mở ứng dụng Android — vui lòng mở WiredScreen trên máy tính bảng.");
                }
            }
        }
        else if (_transport.IsClientAuthenticated && !_streamingCoordinator.IsStreaming)
        {
            _autoStartCoordinator.RequestPending(oneClick: true, DateTimeOffset.UtcNow);
        }

        EvaluatePendingAutoStart("OneClick");
    }

    private async Task HandleUsbTopologyEventAsync()
    {
        if (!await _automationGate.WaitAsync(0).ConfigureAwait(false))
            return;
        try
        {
            // Always run RefreshDevicesAsync safely onto the UI Dispatcher so ObservableCollection mutations never throw cross-thread exceptions.
            await RefreshDevicesAsync().ConfigureAwait(false);

            AndroidDeviceInfo? dev = null;
            int deviceCount = 0;
            bool isRunning = false;
            RunOnUi(() =>
            {
                dev = SelectedDevice;
                deviceCount = Devices.Count;
                isRunning = _transport.IsRunning;
            });

            if (dev is null)
            {
                // Cable physically unplugged: reset manual suppression for the next plug-in.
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
                _autoStartCoordinator.BeginNewSession();
            }

            if (!dev.IsAuthorized)
            {
                EmitUserNotification("WiredScreen", "Máy tính bảng chưa cấp quyền kết nối USB.", isWarning: true);
                return;
            }

            // Never auto-connect untrusted devices or override manual disconnect.
            if (!AutoConnectUsb || _manualDisconnectSuppressAutoConnect || isRunning)
            {
                if (_transport.IsClientAuthenticated && AutoStartStreaming)
                {
                    EvaluatePendingAutoStart("UsbEventAlreadyConnected");
                }
                return;
            }

            if (!IsDeviceTrusted(dev.Serial))
            {
                AppendLog("[Automation] Phát hiện thiết bị mới chưa tin cậy — chờ người dùng xác nhận.");
                EmitUserNotification("WiredScreen", $"Phát hiện {dev.Model}. Hãy xác nhận tin cậy để tự động kết nối.");
                return;
            }

            if (deviceCount > 1)
            {
                AppendLog("[Automation] Phát hiện nhiều thiết bị USB — không tự động chọn.");
                return;
            }

            if (AutoStartStreaming && !_manualStopSuppressAutoStart)
            {
                _autoStartCoordinator.RequestPending(oneClick: false, DateTimeOffset.UtcNow);
                ArmAutoStartTimeoutWatcher(_autoStartCoordinator.CurrentSessionGeneration);
                SetAutoStartFeedback("Đang kết nối…", null);
            }

            AppendLog("[Automation] Tự động kết nối thiết bị đã tin cậy...");
            await RunOnUiAsync(async () =>
            {
                if (CanConnect()) await ConnectAsync();
            }).ConfigureAwait(false);

            if (AutoLaunchAndroidClient && !_transport.IsClientAuthenticated && !string.Equals(_autoLaunchedDeviceHash, hash, StringComparison.OrdinalIgnoreCase))
            {
                _autoLaunchedDeviceHash = hash;
                bool woke = await _adbClient.WakeClientForAutoConnectAsync(dev.Serial).ConfigureAwait(false);
                AppendLog(woke
                    ? "[Automation] Đã gửi yêu cầu mở ứng dụng Android trên thiết bị đã tin cậy."
                    : "[Automation] Không thể tự mở ứng dụng Android — vui lòng mở WiredScreen trên máy tính bảng.");
            }

            EvaluatePendingAutoStart("UsbTopologyAfterConnect");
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
            CanConnect: CanConnect(),
            AutoConnectEnabled: AutoConnectUsb,
            AutoStartStreamingEnabled: AutoStartStreaming,
            LaunchAtStartupEnabled: LaunchAtStartup);
    }

    public void NotifyTrayStateChanged() => RunOnUi(() => TrayStateChanged?.Invoke(this, BuildTrayMenuState()));
}
