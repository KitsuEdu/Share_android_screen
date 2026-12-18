using WiredScreen.Core.Models;

namespace WiredScreen.Core.Abstractions;

/// <summary>
/// Phát hiện và truy vấn thiết bị Android kết nối vật lý qua USB (ADB).
/// </summary>
public interface IDeviceDiscovery
{
    Task<string> GetAdbVersionAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AndroidDeviceInfo>> GetConnectedUsbDevicesAsync(CancellationToken cancellationToken = default);
    Task<AndroidDeviceInfo> EnrichDeviceDetailsAsync(AndroidDeviceInfo device, CancellationToken cancellationToken = default);
}

/// <summary>
/// Kiểm tra khả năng GPU và H.264 Video Encoder thực tế trên hệ thống.
/// </summary>
public interface IVideoEncoderProbe
{
    Task<HardwareDiagnosticsReport> ProbeSystemAsync(int testWidth = 1340, int testHeight = 800, CancellationToken cancellationToken = default);
}

/// <summary>
/// Giao diện bộ mã hóa khung hình video (chuẩn bị cho Task 04).
/// </summary>
public interface IVideoEncoder : IDisposable
{
    string Name { get; }
    EncoderVendor Vendor { get; }
    bool IsHardwareAccelerated { get; }
}

/// <summary>
/// Kênh truyền thông hai chiều qua USB (ADB Reverse Loopback ở Task 01, mở rộng AOAP ở Task 07).
/// </summary>
public interface ITransport : IAsyncDisposable
{
    bool IsRunning { get; }
    bool IsClientAuthenticated { get; }
    int BoundLoopbackPort { get; }

    event EventHandler<string>? LogEmitted;
    event EventHandler<ConnectionState>? StateChanged;
    event EventHandler<double>? PingUpdated;

    Task StartSessionAsync(string deviceSerial, StreamProfile activeProfile, CancellationToken cancellationToken = default);
    Task<double> MeasurePingAsync(CancellationToken cancellationToken = default);
    Task<UsbBenchmarkResult> RunSyntheticBenchmarkAsync(int pingSamples = 20, int payloadBytes = 262_144, int blockCount = 16, CancellationToken cancellationToken = default);
    Task DisconnectAsync(string reason = "Host requested disconnect", CancellationToken cancellationToken = default);
}

/// <summary>
/// Giám sát thông số hiệu năng phiên truyền tải (RTT, throughput, CPU/RAM).
/// </summary>
public interface IPerformanceMonitor
{
    double CurrentProcessMemoryMb { get; }
    double LastPingRttMs { get; }
    UsbBenchmarkResult? LastBenchmark { get; }
    void RecordPing(double rttMs);
    void RecordBenchmark(UsbBenchmarkResult result);
}
