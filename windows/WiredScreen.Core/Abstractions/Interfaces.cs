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
/// Khung hình thu nhận được từ nguồn hình ảnh:
/// - Nếu nguồn hỗ trợ GPU-resident D3D11 (<see cref="GpuTexturePtr"/> != 0), encoder có thể dùng trực tiếp trên GPU qua D3D11 VideoProcessor mà không cần readback CPU!
/// - Nếu là nguồn CPU hoặc fallback, dữ liệu nằm trong bộ đệm tái sử dụng <see cref="Buffer"/> (không cấp phát mỗi frame, không ghi ra đĩa).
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
    public nint GpuDevicePtr { get; init; }
    public nint GpuTexturePtr { get; init; }
    public bool HasDesktopPixelUpdate { get; init; } = true;
}

/// <summary>
/// Giao diện thu nhận khung hình thời gian thực (DXGI Desktop Duplication, Window Capture, Test Pattern).
/// </summary>
public interface IScreenCapture : IDisposable
{
    string EngineName { get; }
    int SourceWidth { get; }
    int SourceHeight { get; }
    nint SharedD3D11DevicePtr => 0;
    bool SupportsIndependentCursor => false;

    void ConfigureCursorMode(CursorTransportMode mode) { }

    bool TryPollIndependentCursor(out IndependentCursorState? state, out IndependentCursorShape? newShape)
    {
        state = null;
        newShape = null;
        return false;
    }

    /// <summary>
    /// Thu nhận khung hình mới. Trả về <c>false</c> nếu màn hình hoàn toàn tĩnh trong khoảng <paramref name="timeoutMs"/>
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
    public double ScaleConvertDurationMs { get; init; }
    public Action? ReturnBufferCallback { get; init; }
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
    bool IsGpuSurfacePipelineActive => false;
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
    event EventHandler<InputCapabilitiesPayload>? ClientInputCapabilitiesReceived;
    event EventHandler<InputModeChangedPayload>? ClientInputModeChanged;
    event EventHandler<TouchFramePacket>? ClientTouchFrameReceived;
    event EventHandler<TouchCancelAllPacket>? ClientTouchCancelAllReceived;
    event EventHandler<MouseMovePacket>? ClientMouseMoveReceived;
    event EventHandler<MouseButtonPacket>? ClientMouseButtonReceived;
    event EventHandler<MouseScrollPacket>? ClientMouseScrollReceived;
    event EventHandler<InputStateResetPayload>? ClientInputStateResetReceived;
    event EventHandler<InputErrorPayload>? ClientInputErrorReceived;

    Task StartSessionAsync(string deviceSerial, StreamProfile activeProfile, CancellationToken cancellationToken = default);
    Task SendControlMessageAsync<T>(WireMessageType type, T payload, CancellationToken cancellationToken = default);
    Task SendCodecConfigAsync(ulong streamGeneration, ReadOnlyMemory<byte> annexBSpsPps, long ptsUs, CancellationToken cancellationToken = default);
    bool TryEnqueueVideoFrame(EncodedH264AccessUnit unit);
    void EnqueueCursorState(IndependentCursorState state) { }
    void EnqueueCursorShape(IndependentCursorShape shape) { }
    void ClearVideoQueue();
    Task<double> MeasurePingAsync(CancellationToken cancellationToken = default);
    Task<UsbBenchmarkResult> RunSyntheticBenchmarkAsync(int pingSamples = 20, int payloadBytes = 262_144, int blockCount = 16, CancellationToken cancellationToken = default);
    Task DisconnectAsync(string reason = "Host requested disconnect", CancellationToken cancellationToken = default);
}

/// <summary>
/// Quản lý và thực thi điều khiển cảm ứng / chuột thời gian thực từ máy tính bảng Android sang màn hình Windows đang được phát.
/// </summary>
public interface IInputController : IDisposable
{
    bool IsHostInputAllowed { get; }
    RemoteInputMode ActiveMode { get; }
    bool IsDiagnosticsEnabled { get; set; }
    InputRuntimeSnapshot GetSnapshot();
    event EventHandler<string>? LogEmitted;
    event EventHandler<InputRuntimeSnapshot>? StateChanged;

    Task SetHostInputPermissionAsync(bool allowed, string reason = "Người dùng thay đổi quyền điều khiển");
    Task SetActiveModeFromHostAsync(RemoteInputMode mode, string reason = "Host cập nhật chế độ");
    Task SelectControlModeUnifiedAsync(RemoteInputMode mode, string reason = "Người dùng chọn chế độ điều khiển");
    Task NotifyStreamStartedAsync(DisplayInputGeometry geometry, string controllingDeviceName);
    Task NotifyDisplayGeometryChangedAsync(DisplayInputGeometry updatedGeometry, string reason);
    Task NotifyStreamStoppedAsync(string reason);
    Task EmergencyStopInputAsync(string reason);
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
