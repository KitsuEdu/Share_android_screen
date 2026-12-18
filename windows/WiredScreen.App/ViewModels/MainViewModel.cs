using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;
using WiredScreen.Core.Protocol;
using WiredScreen.Core.Services;
using WiredScreen.Encoder;
using WiredScreen.Transport.Adb;
using WiredScreen.Transport.Usb;

namespace WiredScreen.App.ViewModels;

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
        finally
        {
            _isExecuting = false;
            RaiseCanExecuteChanged();
        }
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public sealed class MainViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private const int MaxLogLines = 300;

    private readonly Dispatcher _dispatcher;
    private readonly AdbClient _adbClient;
    private readonly IVideoEncoderProbe _encoderProbe;
    private readonly AdbReverseLoopbackTransport _transport;
    private readonly IPerformanceMonitor _perfMonitor;
    private readonly Queue<string> _logRing = new(MaxLogLines);

    private ConnectionState _currentState = ConnectionState.Initializing;
    private AndroidDeviceInfo? _selectedDevice;
    private StreamProfile _selectedProfile;
    private string _adbStatusText = "Đang kiểm tra ADB...";
    private string _gpuInfoText = "Đang kiểm tra GPU...";
    private string _encoderInfoText = "Đang kiểm thử H.264 encoder...";
    private string _tabletNameText = "Chưa chọn thiết bị";
    private string _tabletResolutionText = "Chưa xác định";
    private string _usbTransportStatusText = "Chưa khởi tạo";
    private string _pingRttText = "—";
    private string _benchmarkSummaryText = "Chưa chạy kiểm thử USB";
    private string _logText = string.Empty;
    private bool _isBusy;
    private HardwareDiagnosticsReport? _lastHwReport;

    public ObservableCollection<AndroidDeviceInfo> Devices { get; } = [];
    public ObservableCollection<StreamProfile> Profiles { get; } =
    [
        StreamProfile.TabA9Target,
        StreamProfile.AutoNative
    ];

    public RelayCommand RefreshDevicesCommand { get; }
    public RelayCommand ConnectCommand { get; }
    public RelayCommand DisconnectCommand { get; }
    public RelayCommand DiagnosticsCommand { get; }
    public RelayCommand PingTestCommand { get; }
    public RelayCommand ClearLogsCommand { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public MainViewModel()
    {
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _adbClient = new AdbClient();
        _encoderProbe = new WindowsHardwareEncoderProbe();
        _transport = new AdbReverseLoopbackTransport(_adbClient);
        _perfMonitor = new PerformanceMonitor();
        _selectedProfile = Profiles[0];

        _transport.LogEmitted += (_, msg) => AppendLog(msg);
        _transport.StateChanged += (_, st) => RunOnUi(() => ApplyConnectionState(st));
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
            });
        };
        _transport.RemoteCapabilitiesReceived += (_, remoteCaps) =>
        {
            RunOnUi(() =>
            {
                UsbTransportStatusText = $"127.0.0.1:{_transport.BoundLoopbackPort} (Đã xác thực | Android HW H.264: {(remoteCaps.SupportsHardwareH264 ? "Có" : "Không")})";
            });
        };

        RefreshDevicesCommand = new RelayCommand(RefreshDevicesAsync, () => !IsBusy);
        ConnectCommand = new RelayCommand(ConnectAsync, CanConnect);
        DisconnectCommand = new RelayCommand(DisconnectSessionAsync, () => _transport.IsRunning && !IsBusy);
        DiagnosticsCommand = new RelayCommand(RunDiagnosticsAndBenchmarkAsync, () => !IsBusy);
        PingTestCommand = new RelayCommand(RunQuickPingAsync, () => _transport.IsClientAuthenticated && !IsBusy);
        ClearLogsCommand = new RelayCommand(() =>
        {
            _logRing.Clear();
            LogText = string.Empty;
            return Task.CompletedTask;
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

    public string StateDisplayText => CurrentState switch
    {
        ConnectionState.Initializing => "Đang khởi tạo (Initializing)",
        ConnectionState.WaitingForDevice => "Đang chờ thiết bị USB (Waiting for device)",
        ConnectionState.DeviceUnauthorized => "Thiết bị chưa cấp quyền USB Debugging (Device unauthorized)",
        ConnectionState.DeviceDetected => "Đã nhận diện thiết bị (Device detected)",
        ConnectionState.Connecting => "Đang thiết lập kết nối USB (Connecting)",
        ConnectionState.Connected => "Đã kết nối hai chiều (Connected)",
        ConnectionState.Disconnected => "Đã ngắt kết nối (Disconnected)",
        ConnectionState.Error => "Lỗi kết nối (Error)",
        _ => CurrentState.ToString()
    };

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
                OnPropertyChanged();
                AppendLog($"Đã chọn cấu hình mục tiêu: {value.DisplayName}");
            }
        }
    }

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
    public string LogText { get => _logText; private set { _logText = value; OnPropertyChanged(); } }

    public async Task InitializeAsync()
    {
        IsBusy = true;
        CurrentState = ConnectionState.Initializing;
        AppendLog("Khởi động WiredScreen Host v0.1...");

        try
        {
            string adbVer = await _adbClient.GetAdbVersionAsync();
            AdbStatusText = string.IsNullOrWhiteSpace(_adbClient.ResolvedAdbPath)
                ? "Không tìm thấy ADB (Cần Android Platform-Tools)"
                : $"Sẵn sàng ({adbVer})";
            AppendLog($"Trạng thái ADB: {AdbStatusText}");

            AppendLog("Đang kiểm tra GPU DXGI và chạy smoke test H.264 encoder bằng khung hình tổng hợp...");
            _lastHwReport = await _encoderProbe.ProbeSystemAsync(1340, 800);

            if (_lastHwReport.Gpus.Count > 0)
            {
                GpuAdapterInfo primaryGpu = _lastHwReport.Gpus[0];
                GpuInfoText = $"{primaryGpu.Name} ({primaryGpu.Vendor} | VRAM riêng: {primaryGpu.DedicatedMemoryMb} MB, Chia sẻ: {primaryGpu.SharedMemoryMb} MB)";
            }
            else
            {
                GpuInfoText = "Không phát hiện GPU phần cứng qua DXGI";
            }

            if (_lastHwReport.RecommendedEncoder is not null)
            {
                EncoderProbeItem rec = _lastHwReport.RecommendedEncoder;
                string kind = rec.IsHardware ? "Phần cứng" : "Phần mềm dự phòng";
                EncoderInfoText = $"{rec.Name} [{kind}] — {rec.AverageFrameEncodeMs:0.00} ms/frame (1340x800)";
            }
            else
            {
                EncoderInfoText = "Chưa có H.264 encoder vượt qua bài kiểm thử";
            }

            foreach (EncoderProbeItem enc in _lastHwReport.Encoders)
            {
                AppendLog($"Encoder [{enc.Name}] | HW={enc.IsHardware} | Khởi tạo={enc.IsInitialized} | Encode 1340x800={enc.CanEncodeTargetFrame} ({enc.Notes})");
            }
        }
        catch (Exception ex)
        {
            CurrentState = ConnectionState.Error;
            AppendLog($"Lỗi khởi tạo hệ thống: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }

        await RefreshDevicesAsync();
    }

    public async Task RefreshDevicesAsync()
    {
        if (_transport.IsRunning)
        {
            AppendLog("Đang duy trì phiên kết nối hiện tại. Hãy Ngắt kết nối trước khi đổi thiết bị.");
            return;
        }

        IsBusy = true;
        try
        {
            AppendLog("Đang quét danh sách thiết bị Android kết nối qua cáp USB...");
            IReadOnlyList<AndroidDeviceInfo> found = await _adbClient.GetConnectedUsbDevicesAsync();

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
                AppendLog("Chưa phát hiện thiết bị Android nào qua USB ADB.");
                return;
            }

            // Ưu tiên chọn lại thiết bị cũ, hoặc thiết bị Samsung Galaxy Tab (không tự động lấy nhầm điện thoại hãng khác nếu có nhiều thiết bị)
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
                TabletResolutionText = "—";
                CurrentState = ConnectionState.DeviceDetected;
                AppendLog($"Phát hiện {Devices.Count} thiết bị USB. Vui lòng chọn đúng máy tính bảng mục tiêu trong danh sách trước khi bấm Kết nối.");
            }
            else if (SelectedDevice.IsUnauthorized)
            {
                CurrentState = ConnectionState.DeviceUnauthorized;
                UsbTransportStatusText = "Chờ xác nhận hộp thoại RSA USB Debugging trên màn hình tablet";
                AppendLog($"Thiết bị {SelectedDevice.DisplayName} đang ở trạng thái UNAUTHORIZED. Vui lòng mở màn hình tablet và nhấn 'Cho phép gỡ lỗi USB' (Allow USB debugging).");
            }
            else
            {
                CurrentState = ConnectionState.DeviceDetected;
                UsbTransportStatusText = "Sẵn sàng thiết lập ADB Reverse Loopback (127.0.0.1)";
                AppendLog($"Đã sẵn sàng với thiết bị: {SelectedDevice.DisplayName} | Màn hình: {SelectedDevice.ResolutionText}.");
            }
        }
        catch (Exception ex)
        {
            CurrentState = ConnectionState.Error;
            AppendLog($"Lỗi khi quét thiết bị USB: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanConnect()
    {
        return !IsBusy &&
               !_transport.IsRunning &&
               SelectedDevice is not null &&
               SelectedDevice.IsAuthorized;
    }

    private async Task ConnectAsync()
    {
        if (SelectedDevice is null || !SelectedDevice.IsAuthorized)
        {
            return;
        }

        IsBusy = true;
        try
        {
            PingRttText = "—";
            UsbTransportStatusText = $"Đang mở tunnel 127.0.0.1:{WireProtocolConstants.DefaultLoopbackPort}...";
            await _transport.StartSessionAsync(SelectedDevice.Serial, SelectedProfile);
            UsbTransportStatusText = $"Đang lắng nghe tại 127.0.0.1:{_transport.BoundLoopbackPort} (Chờ ứng dụng Android WiredScreen kết nối)";
        }
        catch (Exception ex)
        {
            CurrentState = ConnectionState.Error;
            UsbTransportStatusText = "Lỗi khởi tạo tunnel USB";
            AppendLog($"Không thể bắt đầu phiên kết nối: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task DisconnectSessionAsync()
    {
        IsBusy = true;
        try
        {
            await _transport.DisconnectAsync("Người dùng ngắt kết nối từ Windows Host");
            UsbTransportStatusText = "Đã đóng socket & gỡ ADB reverse tunnel";
            PingRttText = "—";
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
            AppendLog($"Ping/Pong USB thành công: RTT = {rtt:0.00} ms (Lưu ý: đây là độ trễ USB transport, chưa bao gồm encode/decode/render).");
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
            AppendLog($"Bộ nhớ RAM tiến trình WiredScreen Host: {_perfMonitor.CurrentProcessMemoryMb:0.0} MB");

            if (_lastHwReport is not null)
            {
                AppendLog($"Hệ điều hành: {_lastHwReport.OsDescription} | CPU: {_lastHwReport.CpuName} ({_lastHwReport.CpuThreads} luồng) | RAM tổng: {_lastHwReport.TotalRamGb} GB");
                AppendLog($"Runtime AMD AMF: {(_lastHwReport.AmfRuntimePresent ? _lastHwReport.AmfRuntimeVersion : "Không có")} | Runtime NVIDIA NVENC: {(_lastHwReport.NvencRuntimePresent ? "Có" : "Không có (bỏ qua an toàn)")}");
            }

            if (_transport.IsClientAuthenticated)
            {
                AppendLog("Đang chạy kiểm thử truyền dữ liệu nhị phân tổng hợp hai chiều (20 mẫu Ping + 16 khối 256 KB có kiểm tra CRC-32)...");
                UsbBenchmarkResult bench = await _transport.RunSyntheticBenchmarkAsync(
                    pingSamples: 20,
                    payloadBytes: 262_144,
                    blockCount: 16);

                _perfMonitor.RecordBenchmark(bench);
                BenchmarkSummaryText =
                    $"RTT TB: {bench.AverageRttMs:0.00} ms (P95: {bench.P95RttMs:0.00} ms) | " +
                    $"PC->Tablet: {bench.HostToClientMbps:0.0} Mbps | Hai chiều: {bench.ClientToHostMbps:0.0} Mbps | " +
                    $"Lỗi CRC: {bench.IntegrityErrors} | RAM: {_perfMonitor.CurrentProcessMemoryMb:0.0} MB";
            }
            else
            {
                BenchmarkSummaryText = $"Chưa có phiên Android kết nối | RAM Host: {_perfMonitor.CurrentProcessMemoryMb:0.0} MB";
                AppendLog("Bỏ qua bài đo throughput USB vì Android Client chưa ở trạng thái Connected.");
            }
        }
        catch (Exception ex)
        {
            AppendLog($"Lỗi trong quá trình chẩn đoán: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyConnectionState(ConnectionState state)
    {
        CurrentState = state;
        if (state == ConnectionState.Connected)
        {
            UsbTransportStatusText = $"Đã kết nối bảo mật (127.0.0.1:{_transport.BoundLoopbackPort} qua ADB USB)";
        }
        else if (state == ConnectionState.Disconnected)
        {
            UsbTransportStatusText = "Đã ngắt kết nối";
        }
    }

    private void UpdateSelectedDeviceSummary()
    {
        if (SelectedDevice is null)
        {
            return;
        }

        TabletNameText = SelectedDevice.DisplayName;
        TabletResolutionText = SelectedDevice.ResolutionText;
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

    private void RefreshCommandStates()
    {
        RefreshDevicesCommand.RaiseCanExecuteChanged();
        ConnectCommand.RaiseCanExecuteChanged();
        DisconnectCommand.RaiseCanExecuteChanged();
        DiagnosticsCommand.RaiseCanExecuteChanged();
        PingTestCommand.RaiseCanExecuteChanged();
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

    public ValueTask DisposeAsync() => _transport.DisposeAsync();
}
