using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WiredScreen.Core.Models;

namespace WiredScreen.Display.Smart;

public enum DisplayConnectionState
{
    Active,
    InactiveConnected,
    Disconnected,
    Unknown
}

public enum DisplayMatchConfidence
{
    ExactMatch,
    HighConfidence,
    Ambiguous,
    NotFound
}

public enum DisplayStopPolicy
{
    RestorePreSession,
    DisableDummyPlug,
    KeepAlwaysActive
}

public enum DisplayPositionPreset
{
    RememberCurrent,
    RightOfReference,
    LeftOfReference,
    AboveReference,
    BelowReference,
    CenteredBelowReference,
    CenteredAboveReference
}

public enum DisplayLifecycleState
{
    Idle,
    PreFlightChecking,
    Snapshotting,
    Activating,
    StabilizingTopology,
    Streaming,
    WaitingUsbGracePeriod,
    Restoring,
    RollbackInProgress,
    Faulted
}

public enum AppShutdownPhase
{
    Running,
    StoppingInput,
    StoppingStreaming,
    ReleasingCapture,
    RestoringDisplay,
    VerifyingDisplay,
    Completed,
    RecoveryRequired
}

public enum DisplaySnapshotKind
{
    PreSession,
    PreferredWorkspace,
    NormalWorkspace
}

public sealed record DisplayModeInfo(
    int Width,
    int Height,
    double RefreshRateHz)
{
    public string DisplayText => $"{Width}x{Height} @ {RefreshRateHz:0.#}Hz";
}

public sealed record ManagedDisplayInfo(
    string FriendlyName,
    string GdiDeviceName,
    string MonitorDevicePath,
    string DeviceInstanceId,
    string AdapterDevicePath,
    long AdapterLuid,
    uint SourceId,
    uint TargetId,
    uint OutputTechnology,
    string ConnectorTypeName,
    ushort EdidManufacturerId,
    string EdidManufacturerCode,
    ushort EdidProductCodeId,
    string? EdidSerial,
    uint ConnectorInstance,
    int NativeWidth,
    int NativeHeight,
    int PositionX,
    int PositionY,
    int Width,
    int Height,
    double RefreshRateHz,
    DisplayOrientationKind Rotation,
    int DpiScalePercent,
    uint ScalingMode,
    bool IsPrimary,
    bool IsVirtualDisplay,
    bool TargetAvailable,
    DisplayConnectionState ConnectionState,
    bool IsManagedByWiredScreen,
    IReadOnlyList<DisplayModeInfo> SupportedModes)
{
    public string ShortGdiName => string.IsNullOrWhiteSpace(GdiDeviceName)
        ? "Inactive"
        : GdiDeviceName.Replace(@"\\.\", string.Empty, StringComparison.OrdinalIgnoreCase);

    public string StateLabelVi => ConnectionState switch
    {
        DisplayConnectionState.Active => IsPrimary ? "Đang hoạt động (Chính)" : "Đang hoạt động",
        DisplayConnectionState.InactiveConnected => "Đã kết nối (Chưa mở rộng)",
        DisplayConnectionState.Disconnected => "Đã ngắt kết nối",
        _ => "Chưa xác định"
    };

    public string EffectiveResolutionText => Width > 0 && Height > 0
        ? $"{Width}x{Height} @ {RefreshRateHz:0.#}Hz"
        : (NativeWidth > 0 && NativeHeight > 0 ? $"Gốc {NativeWidth}x{NativeHeight} (Inactive)" : "Chưa có mode");

    public string ComputeFingerprintSha256()
    {
        string raw = string.Join('|',
            "WiredScreen.DisplayId.v2",
            EdidManufacturerCode.ToUpperInvariant(),
            EdidProductCodeId.ToString("X4"),
            (EdidSerial ?? string.Empty).Trim().ToUpperInvariant(),
            ConnectorTypeName.ToUpperInvariant(),
            ConnectorInstance.ToString(),
            MonitorDevicePath.Trim().ToUpperInvariant());
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
    }
}

public sealed record DisplayIdentityBinding(
    string DisplayFingerprintSha256,
    string MonitorDevicePath,
    string DeviceInstanceId,
    string FriendlyName,
    string EdidManufacturerCode,
    ushort EdidProductCodeId,
    string? EdidSerial,
    string ConnectorTypeName,
    uint ConnectorInstance,
    string AdapterDevicePath,
    string LastKnownGdiName,
    int LastKnownWidth,
    int LastKnownHeight,
    double LastKnownRefreshRateHz,
    int LastKnownPositionX,
    int LastKnownPositionY,
    bool IsVirtualDisplay,
    bool UserConfirmed,
    DateTimeOffset BoundAtUtc);

public sealed record DisplayIdentityMatchResult(
    DisplayMatchConfidence Confidence,
    ManagedDisplayInfo? MatchedDisplay,
    IReadOnlyList<ManagedDisplayInfo> Candidates,
    string Reason)
{
    public bool IsSafeForAutomation => Confidence is DisplayMatchConfidence.ExactMatch or DisplayMatchConfidence.HighConfidence
                                       && MatchedDisplay is not null;
}

public sealed record DisplayProfile(
    int PreferredWindowsWidth,
    int PreferredWindowsHeight,
    double PreferredRefreshRateHz,
    DisplayPositionPreset PreferredPosition,
    string? ReferencePrimaryMonitorPath = null);

public sealed record StreamingProfile(
    int StreamWidth,
    int StreamHeight,
    int Fps,
    int BitrateBps,
    bool AdaptiveFps,
    CursorTransportMode CursorMode,
    ResolutionSelectionMode ImageQualityMode,
    VideoSharpnessLevel SharpnessLevel);

public sealed record InputProfile(
    RemoteInputMode LastSelectedMode);

public sealed record DisplayLifecyclePolicy(
    bool AutoManageDisplay,
    DisplayStopPolicy StopPolicy,
    int DisconnectGracePeriodSeconds,
    bool DisablePolicyConfirmedByUser);

public sealed record TabletProfile(
    string DeviceProfileId,
    string CustomName,
    string Model,
    int NativeWidth,
    int NativeHeight,
    double NativeRefreshRateHz,
    string? LinkedDisplayFingerprint,
    DisplayProfile Display,
    StreamingProfile Streaming,
    InputProfile Input,
    DisplayLifecyclePolicy Lifecycle,
    bool IsUserCustomized,
    DateTimeOffset UpdatedAtUtc);

public sealed record SmartSnapshotDisplayEntry(
    string GdiDeviceName,
    string MonitorDevicePath,
    string AdapterDevicePath,
    string FriendlyName,
    string EdidManufacturerCode,
    ushort EdidProductCodeId,
    string? EdidSerial,
    string ConnectorTypeName,
    uint ConnectorInstance,
    long AdapterLuid,
    uint SourceId,
    uint TargetId,
    bool IsPrimary,
    bool IsVirtualDisplay,
    bool IsManagedByWiredScreen,
    bool IsActive,
    int PositionX,
    int PositionY,
    int Width,
    int Height,
    double RefreshRateHz,
    DisplayOrientationKind Rotation,
    int DpiScalePercent,
    uint ScalingMode);

public sealed record SmartDisplaySnapshot(
    string SchemaVersion,
    DisplaySnapshotKind Kind,
    string MachineFingerprintSha256,
    DateTimeOffset CapturedAtUtc,
    string TopologyKind,
    string PrimaryMonitorPath,
    string PrimaryGdiDeviceName,
    IReadOnlyList<SmartSnapshotDisplayEntry> Displays,
    string PayloadSha256)
{
    public static string ComputePayloadSha256(
        string schemaVersion,
        DisplaySnapshotKind kind,
        string machineFingerprint,
        string topologyKind,
        string primaryMonitorPath,
        string primaryGdiDeviceName,
        IReadOnlyList<SmartSnapshotDisplayEntry> displays)
    {
        var payload = new
        {
            schemaVersion,
            kind,
            machineFingerprint,
            topologyKind,
            primaryMonitorPath,
            primaryGdiDeviceName,
            displays
        };
        string json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter() }
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }
}

public sealed record DisplayDiffEntry(
    string DisplayLabel,
    string GdiDeviceName,
    bool IsPrimary,
    bool IsManagedTarget,
    string BeforeSummary,
    string AfterSummary,
    bool WillChange);

public sealed record DisplayTopologyChangeRequest(
    ManagedDisplayInfo TargetDisplay,
    bool EnableTarget,
    int TargetWidth,
    int TargetHeight,
    double TargetRefreshRateHz,
    int TargetPositionX,
    int TargetPositionY,
    IReadOnlyList<ManagedDisplayInfo> CurrentDisplays);

public sealed record DisplayActivationPlan(
    bool CanProceed,
    bool ValidationPassed,
    int ValidationWin32Error,
    string Summary,
    IReadOnlyList<DisplayDiffEntry> Diffs,
    DisplayTopologyChangeRequest? Request,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Errors,
    bool StrictValidationPassed = false,
    int StrictValidationWin32Error = 0,
    bool UsedAllowChangesFallback = false,
    string ValidationEvidenceKind = "Native SDC_VALIDATE");

public sealed record DisplayLifecycleDryRunScenario(
    string ScenarioCode,
    string Title,
    string EvidenceKind,
    bool NativeValidationPassed,
    bool StrictValidationPassed,
    int StrictWin32Error,
    bool AllowChangesValidationPassed,
    int AllowChangesWin32Error,
    bool UsedAllowChangesFallback,
    string Summary,
    IReadOnlyList<DisplayDiffEntry> Diffs,
    IReadOnlyList<string> Notes);

public sealed record DisplayLifecycleFullDryRunReport(
    DateTimeOffset GeneratedAtUtc,
    string BoundDisplayLabel,
    DisplayStopPolicy StopPolicy,
    bool RecoverySnapshotValid,
    string RecoverySnapshotStatus,
    bool InactiveIdentityResolvable,
    string RollbackPlanSummary,
    string ProfileSyncNote,
    DisplayLifecycleDryRunScenario ScenarioAStart,
    DisplayLifecycleDryRunScenario ScenarioBStop,
    DisplayLifecycleDryRunScenario ScenarioCRestart,
    IReadOnlyList<string> PendingHardwareVerificationItems);

public sealed record DisplayTopologyOpResult(
    bool Succeeded,
    int Win32ErrorCode,
    string StatusCode,
    string Message,
    bool RollbackAttempted = false,
    bool RollbackSucceeded = false);

public sealed record CrashRecoveryMarker(
    string SchemaVersion,
    int HostProcessId,
    long HostProcessStartTimeUtcTicks,
    string HostProcessName,
    string SnapshotPath,
    string BoundDisplayFingerprint,
    DateTimeOffset CreatedAtUtc,
    string Reason);

public sealed record DisplayModeFallbackResult(
    DisplayModeInfo SelectedMode,
    bool IsExactMatch,
    string Message);
