namespace WiredScreen.Core.Models;

/// <summary>
/// Trạng thái vòng đời kết nối và truyền hình ảnh của ứng dụng WiredScreen Host.
/// </summary>
public enum ConnectionState
{
    Initializing,
    WaitingForDevice,
    DeviceUnauthorized,
    DeviceDetected,
    Connecting,
    Connected,
    PreparingStream,
    Streaming,
    Paused,
    Reconnecting,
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

public enum DisplaySourceKind
{
    SyntheticTestPattern,
    SyntheticTestWindow,
    PhysicalMonitor,
    VirtualDisplay
}

public enum DisplayOrientationKind
{
    Landscape,
    Portrait,
    LandscapeFlipped,
    PortraitFlipped
}

public sealed record DisplaySourceDescriptor(
    string Id,
    string DisplayName,
    DisplaySourceKind Kind,
    string DeviceName,
    bool IsPrimary,
    bool IsAvailable,
    int Width,
    int Height,
    int DesktopLeft,
    int DesktopTop,
    int RefreshRateHz,
    int DpiScalePercent,
    DisplayOrientationKind Orientation,
    int DxgiAdapterIndex = 0,
    int DxgiOutputIndex = 0,
    nint WindowHandle = 0,
    string? StatusReason = null)
{
    public string SummaryText => IsAvailable
        ? $"{DisplayName} — {Width}x{Height} @ {RefreshRateHz}Hz (DPI {DpiScalePercent}%)"
        : $"{DisplayName} — [Chưa khả dụng: {StatusReason}]";
}

public enum VddPackageVerificationResult
{
    Verified,
    HashMismatch,
    SignatureInvalid,
    SignatureUnknown,
    CatalogNotVerified,
    VersionMismatch,
    PackageMissing,
    ReviewRequired
}

public enum Level5ReadinessState
{
    DriverNotInstalled,
    PackageNotVerified,
    PackageIntegrityVerified,
    InstallationNotApproved,
    DriverIncompatible,
    DriverInstalled,
    ReadyToCreateDisplay,
    VirtualDisplayActive,
    ConfigurationError,
    RecoveryRequired
}

public sealed record VddPackageVerificationReport(
    VddPackageVerificationResult Classification,
    string PinnedVersion,
    string PinnedCommit,
    string ExpectedPackageName,
    string ExpectedSha256,
    string? ActualSha256,
    string? InfDriverVersion,
    string? Publisher,
    string? CertificateThumbprint,
    bool PackageExists,
    bool Sha256Matched,
    bool SignatureValid,
    bool CatalogVerified,
    bool InstallationApproved,
    bool NamedPipeControlApproved,
    string Reason,
    IReadOnlyList<string> KnownIssues,
    IReadOnlyList<string> RequiredConditions);

public sealed record VirtualDriverStatus(
    bool IsDriverInstalled,
    bool IsControlPipeReachable,
    string DriverProjectName,
    string VerificationStatus,
    string ConfigFilePath,
    string Notes,
    string PinnedVersion = "26.12.3",
    string? InstalledDriverVersion = null,
    string? PnpDeviceStatus = null,
    string? PnpDeviceInstanceId = null,
    int ActiveVirtualDisplayCount = 0,
    Level5ReadinessState ReadinessState = Level5ReadinessState.DriverNotInstalled,
    string ReadinessStateDisplayText = "Chưa có driver",
    VddPackageVerificationResult PackageVerification = VddPackageVerificationResult.PackageMissing,
    bool InstallationApproved = false,
    IReadOnlyList<string>? UnmetConditions = null);

public sealed record DisplayTopologyPathSnapshot(
    string GdiDeviceName,
    string MonitorDevicePath,
    string AdapterDevicePath,
    string MonitorFriendlyName,
    long AdapterLuid,
    uint SourceId,
    uint TargetId,
    bool IsPrimary,
    bool IsVirtualDisplay,
    bool IsManagedByWiredScreen,
    int PositionX,
    int PositionY,
    int Width,
    int Height,
    double RefreshRateHz,
    DisplayOrientationKind Orientation,
    int DpiScalePercent);

public sealed record DisplayTopologySnapshot(
    string SchemaVersion,
    string MachineFingerprintSha256,
    DateTimeOffset CapturedAtUtc,
    string TopologyKind,
    int TotalActiveDisplayCount,
    int PhysicalDisplayCount,
    int VirtualDisplayCount,
    string PrimaryGdiDeviceName,
    IReadOnlyList<DisplayTopologyPathSnapshot> Displays);

public sealed record DisplayTopologyComparisonResult(
    bool IsSameMachine,
    bool PhysicalTopologyIntact,
    bool PrimaryDisplayUnchanged,
    bool HasOrphanVirtualDisplay,
    int SnapshotPhysicalCount,
    int CurrentPhysicalCount,
    int CurrentVirtualCount,
    IReadOnlyList<string> Differences,
    IReadOnlyList<DisplayTopologyPathSnapshot> OrphanVirtualDisplays);

public sealed record DisplayOperationResult(
    bool Succeeded,
    bool WasDryRun,
    string StatusCode,
    string Message,
    IReadOnlyList<string> PlannedActions);

public sealed record EncoderSelectionOption(
    string Id,
    string DisplayName,
    bool IsAuto,
    bool IsHardware,
    EncoderVendor Vendor);

public sealed record VideoStreamConfiguration(
    string SessionId,
    int SourceWidth,
    int SourceHeight,
    int StreamWidth,
    int StreamHeight,
    int CodedWidth,
    int CodedHeight,
    int Fps,
    int BitrateBps,
    string CodecMime,
    string EncoderName,
    bool IsHardwareEncoder,
    DisplaySourceKind SourceKind,
    string SourceName);

public enum CursorTransportMode
{
    Auto,
    Independent,
    Embedded
}

public enum FramePacingMode
{
    Adaptive,
    Fixed
}

public sealed record CursorModeOption(string DisplayName, CursorTransportMode Mode);
public sealed record FramePacingOption(string DisplayName, FramePacingMode Mode);

public sealed record IndependentCursorState(
    uint SequenceNumber,
    bool IsVisible,
    uint ShapeId,
    int NormalizedXPermille10, // 0..10000 (0.01% precision across active video content rect)
    int NormalizedYPermille10, // 0..10000
    long TimestampUs);

public sealed record IndependentCursorShape(
    uint ShapeId,
    int Width,
    int Height,
    int HotspotX,
    int HotspotY,
    byte[] BgraPixels);

public sealed record HostStreamStatistics(
    double CaptureFps,
    double EncoderFps,
    double OutputFps,
    double AverageCaptureMs,
    double AverageEncodeMs,
    double ActualBitrateMbps,
    int LastFrameBytes,
    int QueueDepth,
    long DroppedPreEncodeFrames,
    long KeyframesSent,
    long TotalFramesSent,
    long TotalBytesSent,
    long TotalBytesReceived,
    int ReconnectCount,
    double LastRttMs,
    double CpuUsagePercent,
    double ProcessMemoryMb,
    string ActiveEncoderName,
    bool IsHardwareEncoder,
    bool IsGpuPipelineActive = false,
    double AverageScaleConvertMs = 0.0,
    double FrameIntervalP50Ms = 0.0,
    double FrameIntervalP95Ms = 0.0,
    double FrameIntervalP99Ms = 0.0,
    double CursorUpdatesPerSec = 0.0,
    string ActiveCursorMode = "Auto");

public sealed record ClientStreamStatistics(
    double ReceivedFps,
    double DecodedFps,
    double RenderedFps,
    string DecoderName,
    bool IsHardwareDecoder,
    double AverageDecodeMs,
    int QueueDepth,
    long DroppedFrames,
    double AppMemoryMb,
    int BatteryPercent,
    double BatteryTempCelsius,
    double FrameIntervalP95Ms = 0.0,
    double DisplayRefreshHz = 60.0);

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
