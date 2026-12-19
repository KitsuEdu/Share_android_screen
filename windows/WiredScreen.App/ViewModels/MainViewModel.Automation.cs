using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using WiredScreen.Core.Models;

namespace WiredScreen.App.ViewModels;

public sealed partial class MainViewModel
{
    private UsbDeviceMonitorService? _usbMonitor;
    private bool _manualStopSuppressAutoStart;
    private bool _manualDisconnectSuppressAutoConnect;
    private string? _lastSeenDeviceHash;
    private string? _autoLaunchedDeviceHash;
    private readonly SemaphoreSlim _automationGate = new(1, 1);

    public int[] GracePeriodOptions { get; } = [5, 10, 15, 30, 60];
    public ObservableCollection<TrustedDeviceEntry> TrustedDevices { get; } = [];

    public event EventHandler<TrayMenuState>? TrayStateChanged;
    public event EventHandler<(string Title, string Message, bool IsWarning)>? NotificationRequested;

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
            NotifyTrayStateChanged();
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
    public void StopUsbMonitor() => _usbMonitor?.Stop();

    public void MarkManualStop() => _manualStopSuppressAutoStart = true;
    public void MarkManualDisconnect() => _manualDisconnectSuppressAutoConnect = true;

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

    private async Task HandleUsbTopologyEventAsync()
    {
        if (!await _automationGate.WaitAsync(0).ConfigureAwait(false))
            return;
        try
        {
            await RefreshDevicesAsync().ConfigureAwait(false);

            AndroidDeviceInfo? dev = SelectedDevice;
            if (dev is null)
            {
                // Cable physically unplugged: reset manual disconnect suppression for next plug-in.
                _lastSeenDeviceHash = null;
                _autoLaunchedDeviceHash = null;
                _manualDisconnectSuppressAutoConnect = false;
                _manualStopSuppressAutoStart = false;
                NotifyTrayStateChanged();
                return;
            }

            string hash = ComputeDeviceHash(dev.Serial);
            if (!string.Equals(_lastSeenDeviceHash, hash, StringComparison.OrdinalIgnoreCase))
            {
                _lastSeenDeviceHash = hash;
                _manualStopSuppressAutoStart = false;
            }

            if (!dev.IsAuthorized)
            {
                EmitUserNotification("WiredScreen", "Máy tính bảng chưa cấp quyền kết nối USB.", isWarning: true);
                return;
            }

            // Never auto-connect untrusted devices or override manual disconnect.
            if (!AutoConnectUsb || _manualDisconnectSuppressAutoConnect || _transport.IsRunning)
            {
                return;
            }

            if (!IsDeviceTrusted(dev.Serial))
            {
                AppendLog("[Automation] Phát hiện thiết bị mới chưa tin cậy — chờ người dùng xác nhận.");
                EmitUserNotification("WiredScreen", $"Phát hiện {dev.Model}. Hãy xác nhận tin cậy để tự động kết nối.");
                return;
            }

            if (Devices.Count > 1)
            {
                AppendLog("[Automation] Phát hiện nhiều thiết bị USB — không tự động chọn.");
                return;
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

            if (AutoStartStreaming && !_manualStopSuppressAutoStart && _transport.IsClientAuthenticated && !_streamingCoordinator.IsStreaming)
            {
                await TryAutoStartStreamingAfterConnectAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _automationGate.Release();
            NotifyTrayStateChanged();
        }
    }

    private async Task TryAutoStartStreamingAfterConnectAsync()
    {
        if (!AutoStartStreaming || _manualStopSuppressAutoStart || _streamingCoordinator.IsStreaming)
            return;
        if (SelectedDevice is not { IsAuthorized: true } dev || !IsDeviceTrusted(dev.Serial))
            return;
        if (!_transport.IsClientAuthenticated)
            return;

        await RunOnUiAsync(async () =>
        {
            if (CanStartStreaming())
            {
                AppendLog("[Automation] Tự động bắt đầu phát hình...");
                await StartStreamingAsync();
            }
        }).ConfigureAwait(false);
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

    public void EmitUserNotification(string title, string message, bool isWarning = false)
    {
        if (!NotificationsEnabled) return;
        NotificationRequested?.Invoke(this, (title, message, isWarning));
    }

    public TrayMenuState BuildTrayMenuState()
    {
        bool streaming = _streamingCoordinator.IsStreaming;
        bool connected = _transport.IsClientAuthenticated;
        string header = streaming ? "WiredScreen · Đang phát" : connected ? "WiredScreen · Đã kết nối" : "WiredScreen";
        string deviceLine = (connected || streaming) && !string.IsNullOrWhiteSpace(TabletNameText)
            ? $"● {TabletNameText}"
            : SelectedDevice is not null ? SelectedDevice.DisplayName : "Chưa kết nối máy tính bảng";
        string streamLine = streaming ? ProfileSummaryText : string.Empty;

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
