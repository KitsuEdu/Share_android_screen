namespace WiredScreen.Core.Models;

/// <summary>
/// Trạng thái vòng đời kết nối của ứng dụng WiredScreen Host.
/// </summary>
public enum ConnectionState
{
    Initializing,
    WaitingForDevice,
    DeviceUnauthorized,
    DeviceDetected,
    Connecting,
    Connected,
    Disconnected,
    Error
}

/// <summary>
/// Phân loại hãng/backend của bộ mã hóa video.
/// </summary>
public enum EncoderVendor
{
    NvidiaNvenc,
    AmdAmf,
    IntelQuickSync,
    MediaFoundationHardware,
    MediaFoundationSoftware,
    Unavailable
}

public sealed record AndroidDeviceInfo(
    string Serial,
    string State,
    string Model,
    string Product,
    string DeviceCode,
    string TransportId,
    bool IsUsbTransport,
    int? Width = null,
    int? Height = null,
    int? DensityDpi = null,
    double? RefreshRateHz = null,
    string? AndroidVersion = null,
    int? ApiLevel = null,
    string? Abi = null)
{
    public bool IsAuthorized => string.Equals(State, "device", StringComparison.OrdinalIgnoreCase);
    public bool IsUnauthorized => string.Equals(State, "unauthorized", StringComparison.OrdinalIgnoreCase);

    public string DisplayName => !string.IsNullOrWhiteSpace(Model)
        ? $"{Model} ({MaskSerial(Serial)})"
        : MaskSerial(Serial);

    public string ResolutionText => (Width.HasValue && Height.HasValue && Width > 0 && Height > 0)
        ? $"{Width} x {Height}" + (RefreshRateHz.HasValue ? $" @ {RefreshRateHz:0.#} Hz" : string.Empty)
        : "Chưa đọc từ thiết bị";

    public static string MaskSerial(string serial)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return "N/A";
        }

        if (serial.Length <= 4)
        {
            return serial;
        }

        return $"***{serial[^4..]}";
    }
}

public sealed record GpuAdapterInfo(
    string Name,
    string Vendor,
    string DriverVersion,
    long DedicatedMemoryMb,
    long SharedMemoryMb,
    string DirectXFeatureLevel);

public sealed record EncoderProbeItem(
    string Name,
    EncoderVendor Vendor,
    bool IsHardware,
    bool IsEnumerated,
    bool IsInitialized,
    bool CanEncodeTargetFrame,
    double AverageFrameEncodeMs,
    string Notes);

public sealed record HardwareDiagnosticsReport(
    string OsDescription,
    string CpuName,
    int CpuCores,
    int CpuThreads,
    double TotalRamGb,
    IReadOnlyList<GpuAdapterInfo> Gpus,
    bool AmfRuntimePresent,
    string AmfRuntimeVersion,
    bool NvencRuntimePresent,
    IReadOnlyList<EncoderProbeItem> Encoders,
    EncoderProbeItem? RecommendedEncoder);

public sealed record StreamProfile(
    string Id,
    string DisplayName,
    int Width,
    int Height,
    int Fps,
    string Codec,
    int InitialBitrateBps,
    bool HardwareEncodingPreferred,
    bool HardwareDecodingPreferred,
    bool AdaptiveFps,
    bool LowLatency,
    bool AutoDetectDeviceMetrics)
{
    public static StreamProfile TabA9Target => new(
        Id: "TAB_A9_TARGET",
        DisplayName: "TAB_A9_TARGET (1340x800 @ 60Hz, 15 Mbps)",
        Width: 1340,
        Height: 800,
        Fps: 60,
        Codec: "H.264",
        InitialBitrateBps: 15_000_000,
        HardwareEncodingPreferred: true,
        HardwareDecodingPreferred: true,
        AdaptiveFps: true,
        LowLatency: true,
        AutoDetectDeviceMetrics: false);

    public static StreamProfile AutoNative => new(
        Id: "AUTO_NATIVE",
        DisplayName: "AUTO_NATIVE (Tự động theo thiết bị)",
        Width: 0,
        Height: 0,
        Fps: 60,
        Codec: "H.264",
        InitialBitrateBps: 15_000_000,
        HardwareEncodingPreferred: true,
        HardwareDecodingPreferred: true,
        AdaptiveFps: true,
        LowLatency: true,
        AutoDetectDeviceMetrics: true);
}

public sealed record UsbBenchmarkResult(
    int SampleCount,
    int PayloadSizeBytes,
    double MinRttMs,
    double AverageRttMs,
    double P95RttMs,
    double MaxRttMs,
    double HostToClientMbps,
    double ClientToHostMbps,
    long TotalBytesTransferred,
    int IntegrityErrors,
    bool Passed);
