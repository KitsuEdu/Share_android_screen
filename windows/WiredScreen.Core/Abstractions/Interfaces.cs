using WiredScreen.Core.Models;
using WiredScreen.Core.Protocol;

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
/// Quản lý và liệt kê các nguồn hiển thị (Màn hình vật lý, Màn hình ảo IddCx, Cửa sổ thử nghiệm, Test Pattern).
/// </summary>
public interface IDisplayProvider
{
    string ProviderName { get; }
    IReadOnlyList<DisplaySourceDescriptor> GetSources();
}

/// <summary>
/// Khung hình BGRA32 thu nhận được từ nguồn hình ảnh (sử dụng bộ đệm tái sử dụng không ghi ra đĩa).
/// </summary>
public sealed class CapturedBgraFrame
{
    public required byte[] Buffer { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int RowPitch { get; init; }
    public required long TimestampUs { get; init; }
    public required ulong FrameIndex { get; init; }
    public required double CaptureDurationMs { get; init; }
    public bool IsDuplicateIdleFrame { get; init; }
}

/// <summary>
/// Giao diện thu nhận khung hình thời gian thực (DXGI Desktop Duplication, Window Capture, Test Pattern).
/// </summary>
public interface IScreenCapture : IDisposable
{
    string EngineName { get; }
    int SourceWidth { get; }
    int SourceHeight { get; }

    /// <summary>
    /// Thu nhận khung hình mới. Trả về <c>null</c> nếu màn hình hoàn toàn tĩnh trong khoảng <paramref name="timeoutMs"/>
    /// để tránh vòng lặp chiếm CPU và tránh mã hóa lại khung trùng lặp không cần thiết.
    /// </summary>
    bool TryCaptureNextFrame(int timeoutMs, out CapturedBgraFrame? frame);
}

/// <summary>
/// Gói H.264 Access Unit (Annex-B) xuất ra từ bộ mã hóa.
/// </summary>
public sealed class EncodedH264AccessUnit
{
    public required byte[] Data { get; init; }
    public required int Length { get; init; }
    public required ulong FrameId { get; init; }
    public required long PresentationTimestampUs { get; init; }
    public required bool IsKeyframe { get; init; }
    public required bool IsCodecConfig { get; init; }
    public required double EncodeDurationMs { get; init; }
}

/// <summary>
/// Kiểm tra khả năng GPU và H.264 Video Encoder thực tế trên hệ thống.
/// </summary>
public interface IVideoEncoderProbe
{
    Task<HardwareDiagnosticsReport> ProbeSystemAsync(int testWidth = 1340, int testHeight = 800, CancellationToken cancellationToken = default);
}

/// <summary>
/// Giao diện bộ mã hóa khung hình video H.264 AVC thời gian thực.
/// </summary>
public interface IVideoEncoder : IDisposable
{
    string Name { get; }
    EncoderVendor Vendor { get; }
    bool IsHardwareAccelerated { get; }
    int TargetWidth { get; }
    int TargetHeight { get; }
    int CodedWidth { get; }
    int CodedHeight { get; }
    int Fps { get; }
    int BitrateBps { get; }

    byte[]? GetCachedSpsPpsAnnexB();
    void RequestKeyframe();
    IReadOnlyList<EncodedH264AccessUnit> EncodeBgraFrame(CapturedBgraFrame frame, ulong frameId, bool forceKeyframe = false);
}

/// <summary>
/// Kênh truyền thông hai chiều qua USB hỗ trợ ưu tiên gói điều khiển và hàng đợi video giới hạn (backpressure).
/// </summary>
public interface ITransport : IAsyncDisposable
{
    bool IsRunning { get; }
    bool IsClientAuthenticated { get; }
    int BoundLoopbackPort { get; }
    string CurrentSessionId { get; }
    long TotalBytesSent { get; }
    long TotalBytesReceived { get; }
    int ReconnectCount { get; }
    int PendingVideoQueueDepth { get; }

    event EventHandler<string>? LogEmitted;
    event EventHandler<ConnectionState>? StateChanged;
    event EventHandler<double>? PingUpdated;
    event EventHandler? KeyframeRequestedByClient;
    event EventHandler<StreamStatsPayload>? ClientStatsReceived;
    event EventHandler<StreamErrorPayload>? ClientStreamErrorReceived;

    Task StartSessionAsync(string deviceSerial, StreamProfile activeProfile, CancellationToken cancellationToken = default);
    Task SendControlMessageAsync<T>(WireMessageType type, T payload, CancellationToken cancellationToken = default);
    Task SendCodecConfigAsync(ulong streamGeneration, ReadOnlyMemory<byte> annexBSpsPps, long ptsUs, CancellationToken cancellationToken = default);
    bool TryEnqueueVideoFrame(EncodedH264AccessUnit unit);
    void ClearVideoQueue();
    Task<double> MeasurePingAsync(CancellationToken cancellationToken = default);
    Task<UsbBenchmarkResult> RunSyntheticBenchmarkAsync(int pingSamples = 20, int payloadBytes = 262_144, int blockCount = 16, CancellationToken cancellationToken = default);
    Task DisconnectAsync(string reason = "Host requested disconnect", CancellationToken cancellationToken = default);
}

/// <summary>
/// Giám sát thông số hiệu năng phiên truyền tải (FPS, thời gian capture/encode, CPU/RAM, RTT).
/// </summary>
public interface IPerformanceMonitor
{
    double CurrentProcessMemoryMb { get; }
    double CurrentProcessCpuPercent { get; }
    double LastPingRttMs { get; }
    UsbBenchmarkResult? LastBenchmark { get; }
    void RecordPing(double rttMs);
    void RecordBenchmark(UsbBenchmarkResult result);
}
