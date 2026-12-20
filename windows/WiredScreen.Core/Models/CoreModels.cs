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
    PreparingTunnel,
    WaitingForClient,
    Connecting,
    Authenticating,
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
    string SourceName,
    VideoScalingAlgorithm ScalingAlgorithm = VideoScalingAlgorithm.AutoAdaptive,
    VideoSharpnessLevel SharpnessLevel = VideoSharpnessLevel.Off,
    string H264ProfileLevelSummary = "High",
    string ResolutionFallbackReason = "");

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

public enum ResolutionSelectionMode
{
    NativeTablet,
    OriginalSource,
    AutoFit,
    Custom
}

public enum VideoScalingAlgorithm
{
    AutoAdaptive,
    BicubicCatmullRom,
    AreaBox,
    Lanczos2,
    BilinearFast
}

public enum VideoSharpnessLevel
{
    Off = 0,
    Low = 1,
    Medium = 2,
    High = 3
}

public sealed record CursorModeOption(string DisplayName, CursorTransportMode Mode);
public sealed record FramePacingOption(string DisplayName, FramePacingMode Mode);
public enum SharpnessLevelOptionKind
{
    Off,
    Low,
    Medium,
    High
}

public sealed record ResolutionOption(
    string DisplayName,
    int Width,
    int Height,
    ResolutionSelectionMode Mode = ResolutionSelectionMode.Custom);

public sealed record ResolvedStreamDimensions(
    int Width,
    int Height,
    string? FallbackOrNoteReason);

public static class StreamResolutionPlanner
{
    public static ResolvedStreamDimensions ResolveTargetStreamDimensions(
        ResolutionOption option,
        int sourceWidth,
        int sourceHeight,
        int? tabletWidth = null,
        int? tabletHeight = null,
        int? decoderMaxWidth = null,
        int? decoderMaxHeight = null,
        int encoderMaxWidth = 3840,
        int encoderMaxHeight = 2160)
    {
        int srcW = Math.Max(640, sourceWidth) & ~1;
        int srcH = Math.Max(360, sourceHeight) & ~1;

        int hwMaxW = Math.Max(640, Math.Min(encoderMaxWidth, decoderMaxWidth is > 0 ? decoderMaxWidth.Value : encoderMaxWidth)) & ~1;
        int hwMaxH = Math.Max(360, Math.Min(encoderMaxHeight, decoderMaxHeight is > 0 ? decoderMaxHeight.Value : encoderMaxHeight)) & ~1;

        int tabLandW = 0;
        int tabLandH = 0;
        if (tabletWidth is > 0 && tabletHeight is > 0)
        {
            tabLandW = Math.Max(tabletWidth.Value, tabletHeight.Value) & ~1;
            tabLandH = Math.Min(tabletWidth.Value, tabletHeight.Value) & ~1;
        }

        string? note = null;

        switch (option.Mode)
        {
            case ResolutionSelectionMode.OriginalSource:
            {
                if (srcW <= hwMaxW && srcH <= hwMaxH)
                {
                    return new ResolvedStreamDimensions(srcW, srcH, null);
                }

                (int fitW, int fitH) = FitWithinBoundsEven(srcW, srcH, hwMaxW, hwMaxH);
                note = $"Nguồn {srcW}x{srcH} vượt giới hạn phần cứng ({hwMaxW}x{hwMaxH}) -> Fallback {fitW}x{fitH}";
                return new ResolvedStreamDimensions(fitW, fitH, note);
            }

            case ResolutionSelectionMode.NativeTablet:
            {
                if (tabLandW <= 0 || tabLandH <= 0)
                {
                    (int fitW, int fitH) = FitWithinBoundsEven(srcW, srcH, hwMaxW, hwMaxH);
                    note = fitW == srcW && fitH == srcH
                        ? "Chưa có thông số màn hình Tablet -> Giữ 1:1 nguồn Windows"
                        : $"Giới hạn phần cứng ({hwMaxW}x{hwMaxH}) -> {fitW}x{fitH}";
                    return new ResolvedStreamDimensions(fitW, fitH, note);
                }

                int capW = Math.Min(tabLandW, hwMaxW);
                int capH = Math.Min(tabLandH, hwMaxH);

                if (srcW <= capW && srcH <= capH)
                {
                    if (srcW < tabLandW || srcH < tabLandH)
                    {
                        note = $"Nguồn {srcW}x{srcH} nhỏ hơn màn Tablet {tabLandW}x{tabLandH} -> Không upscale trước Encoder (hiển thị upscale trên Tablet)";
                    }
                    return new ResolvedStreamDimensions(srcW, srcH, note);
                }

                (int downW, int downH) = FitWithinBoundsEven(srcW, srcH, capW, capH);
                if (capW < tabLandW || capH < tabLandH)
                {
                    note = $"Decoder giới hạn {hwMaxW}x{hwMaxH} -> Fallback {downW}x{downH}";
                }
                return new ResolvedStreamDimensions(downW, downH, note);
            }

            case ResolutionSelectionMode.AutoFit:
            {
                int capW = tabLandW > 0 ? Math.Min(tabLandW, hwMaxW) : hwMaxW;
                int capH = tabLandH > 0 ? Math.Min(tabLandH, hwMaxH) : hwMaxH;
                if (srcW <= capW && srcH <= capH)
                {
                    return new ResolvedStreamDimensions(srcW, srcH, null);
                }

                (int autoW, int autoH) = FitWithinBoundsEven(srcW, srcH, capW, capH);
                note = tabLandW > 0 && (capW == tabLandW || capH == tabLandH)
                    ? $"Auto Fit thu nhỏ 1 lần từ {srcW}x{srcH} khớp màn Tablet {autoW}x{autoH}"
                    : $"Auto Fit giới hạn theo trần phần cứng ({hwMaxW}x{hwMaxH}) -> {autoW}x{autoH}";
                return new ResolvedStreamDimensions(autoW, autoH, note);
            }

            case ResolutionSelectionMode.Custom:
            default:
            {
                int reqW = Math.Max(640, option.Width) & ~1;
                int reqH = Math.Max(360, option.Height) & ~1;
                if (reqW <= hwMaxW && reqH <= hwMaxH)
                {
                    return new ResolvedStreamDimensions(reqW, reqH, null);
                }

                (int fbW, int fbH) = FitWithinBoundsEven(reqW, reqH, hwMaxW, hwMaxH);
                note = $"Độ phân giải tùy chọn {reqW}x{reqH} vượt giới hạn phần cứng ({hwMaxW}x{hwMaxH}) -> Fallback {fbW}x{fbH}";
                return new ResolvedStreamDimensions(fbW, fbH, note);
            }
        }
    }

    public static (int Width, int Height) FitWithinBoundsEven(int srcW, int srcH, int maxW, int maxH)
    {
        if (srcW <= maxW && srcH <= maxH)
        {
            return (srcW & ~1, srcH & ~1);
        }

        double scale = Math.Min((double)maxW / srcW, (double)maxH / srcH);
        int fitW = Math.Max(640, ((int)Math.Round(srcW * scale)) & ~1);
        int fitH = Math.Max(360, ((int)Math.Round(srcH * scale)) & ~1);
        return (Math.Min(maxW & ~1, fitW), Math.Min(maxH & ~1, fitH));
    }
}

public sealed record ScalingAlgorithmOption(string DisplayName, VideoScalingAlgorithm Algorithm);
public sealed record SharpnessLevelOption(string DisplayName, VideoSharpnessLevel Level);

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

public enum RemoteInputMode : byte
{
    ViewOnly = 0,
    DirectTouch = 1,
    Trackpad = 2
}

public enum TouchContactAction : byte
{
    Down = 1,
    Move = 2,
    Up = 3,
    Cancel = 4,
    HoverMove = 5,
    HoverExit = 6
}

public enum TouchToolKind : byte
{
    Finger = 0,
    Stylus = 1,
    Eraser = 2
}

public enum RemoteMouseButton : byte
{
    Left = 1,
    Right = 2,
    Middle = 3
}

public enum RemoteMouseButtonAction : byte
{
    Down = 1,
    Up = 2,
    Click = 3,
    DoubleClick = 4
}

public sealed record DisplayInputGeometry(
    ulong DisplayGeneration,
    string SourceId,
    string SourceName,
    DisplaySourceKind SourceKind,
    int VirtualDesktopLeft,
    int VirtualDesktopTop,
    int SourceWidth,
    int SourceHeight,
    int StreamWidth,
    int StreamHeight,
    int CodedWidth,
    int CodedHeight,
    int DpiScalePercent,
    DisplayOrientationKind Orientation);

public readonly record struct TouchContactSample(
    ushort PointerId,
    TouchContactAction Action,
    TouchToolKind ToolKind,
    int NormalizedXPermille100, // 0 .. 100_000 across active video content rectangle
    int NormalizedYPermille100, // 0 .. 100_000 across active video content rectangle
    ushort PressurePermille,    // 0 .. 1024 (1024 = 100%)
    ushort ContactRadiusPermille10, // 0 .. 10_000
    byte Flags);                // bit0 = Primary, bit1 = StylusBarrelButtonPressed

public sealed record TouchFramePacket(
    uint SequenceNumber,
    ulong DisplayGeneration,
    long ClientTimestampUs,
    TouchContactSample[] Contacts);

public sealed record TouchCancelAllPacket(
    uint SequenceNumber,
    ulong DisplayGeneration,
    byte ReasonCode);

public readonly record struct MouseMovePacket(
    uint SequenceNumber,
    ulong DisplayGeneration,
    int DeltaXSubpixel256, // 1/256 logical pixel fixed-point relative motion
    int DeltaYSubpixel256,
    long ClientTimestampUs);

public readonly record struct MouseButtonPacket(
    uint SequenceNumber,
    ulong DisplayGeneration,
    RemoteMouseButton Button,
    RemoteMouseButtonAction Action,
    long ClientTimestampUs);

public readonly record struct MouseScrollPacket(
    uint SequenceNumber,
    ulong DisplayGeneration,
    int WheelDeltaX, // Standard Windows WHEEL_DELTA = 120 per notch (high-res fractional supported)
    int WheelDeltaY,
    long ClientTimestampUs);

public sealed record InputRuntimeSnapshot(
    bool IsHostInputAllowed,
    RemoteInputMode ActiveMode,
    string ControllingDeviceName,
    string StatusSummary,
    int ActiveTouchContacts,
    int HeldMouseButtonsMask,
    long TotalTouchFramesProcessed,
    long TotalMouseEventsProcessed,
    long DroppedOrRejectedEvents,
    bool NativeTouchInjectionReady,
    bool StylusDetectedInSession,
    bool DiagnosticsEnabled = false,
    long TouchEventsReceived = 0,
    long TouchEventsInjected = 0,
    long FailedInjectionCount = 0,
    long DroppedCriticalEvents = 0,
    int InputQueueDepth = 0,
    long ResumeRecoveryCount = 0,
    string InputSessionState = "Locked_ViewOnly",
    double AverageHostProcessingUs = 0.0,
    int LastNativeWin32Error = 0,
    int ConsecutiveNativeFailures = 0);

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
    string ActiveCursorMode = "Auto",
    long StaleRawOverwrites = 0,
    long TransportBackpressureDrops = 0,
    long EncoderDrops = 0);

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
    public static StreamProfile TabS9FeRecommended => new(
        Id: "TAB_S9_FE_RECOMMENDED",
        DisplayName: "Samsung Galaxy Tab S9 FE",
        Width: 2304,
        Height: 1440,
        Fps: 60,
        Codec: "H.264",
        InitialBitrateBps: 25_000_000,
        HardwareEncodingPreferred: true,
        HardwareDecodingPreferred: true,
        AdaptiveFps: true,
        LowLatency: true,
        AutoDetectDeviceMetrics: false);

    public static StreamProfile TabA9Target => new(
        Id: "TAB_A9_TARGET",
        DisplayName: "Samsung Galaxy Tab A9",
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
        DisplayName: "Tự động theo thiết bị",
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

    /// <summary>
    /// Đề xuất profile phù hợp nhất theo model thiết bị Android đang kết nối mà không ghi đè lựa chọn thủ công của người dùng
    /// và không thay đổi độ phân giải màn hình Windows.
    /// </summary>
    public static StreamProfile RecommendForDevice(string? modelOrName, int? screenWidth = null, int? screenHeight = null)
    {
        string normalized = (modelOrName ?? string.Empty).Trim();
        if (normalized.Contains("SM-X510", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("SM_X510", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("SM-X516", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("SM_X516", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("Tab S9 FE", StringComparison.OrdinalIgnoreCase))
        {
            return TabS9FeRecommended;
        }

        if (normalized.Contains("SM-X110", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("SM_X110", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("SM-X115", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("SM_X115", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("Tab A9", StringComparison.OrdinalIgnoreCase))
        {
            return TabA9Target;
        }

        if (screenWidth.HasValue && screenHeight.HasValue)
        {
            int maxDim = Math.Max(screenWidth.Value, screenHeight.Value);
            int minDim = Math.Min(screenWidth.Value, screenHeight.Value);
            if (maxDim == 1340 && minDim == 800)
            {
                return TabA9Target;
            }

            if (maxDim >= 2000 && minDim >= 1200)
            {
                return TabS9FeRecommended;
            }
        }

        return AutoNative;
    }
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
