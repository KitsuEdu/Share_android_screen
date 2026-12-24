namespace WiredScreen.Display.Smart;

/// <summary>
/// User-facing virtual display status displayed in Settings &gt; Màn hình &gt; Màn hình ảo.
/// </summary>
public enum VirtualDisplayUiState
{
    NotInstalled,
    DriverDisabled,
    DriverReady,
    Active,
    Inactive,
    Streaming,
    ManagedByOtherApp,
    StaleSessionDetected,
    RecoveryRequired
}

public static class VirtualDisplayLifecycleText
{
    public static string Describe(VirtualDisplayUiState state) => state switch
    {
        VirtualDisplayUiState.NotInstalled => "Chưa cài driver",
        VirtualDisplayUiState.DriverDisabled => "Driver đã bị vô hiệu hóa",
        VirtualDisplayUiState.DriverReady => "Driver sẵn sàng",
        VirtualDisplayUiState.Active => "Màn hình ảo đang bật",
        VirtualDisplayUiState.Inactive => "Màn hình ảo đang tắt",
        VirtualDisplayUiState.Streaming => "Đang trình chiếu",
        VirtualDisplayUiState.ManagedByOtherApp => "Ứng dụng khác đang quản lý",
        VirtualDisplayUiState.StaleSessionDetected => "Phát hiện phiên chưa được dọn dẹp",
        VirtualDisplayUiState.RecoveryRequired => "Cần khôi phục",
        _ => "Chưa xác định"
    };

    public static VirtualDisplayUiState Resolve(
        bool driverPresent,
        uint problemCode,
        bool managedByOtherApp,
        bool hasRecoveryRequired,
        bool hasStaleSession,
        bool isStreaming,
        bool hasBoundTarget,
        bool isTargetActive)
    {
        if (hasRecoveryRequired) return VirtualDisplayUiState.RecoveryRequired;
        if (managedByOtherApp) return VirtualDisplayUiState.ManagedByOtherApp;
        if (hasStaleSession) return VirtualDisplayUiState.StaleSessionDetected;
        if (!driverPresent) return VirtualDisplayUiState.NotInstalled;
        if (problemCode == 22) return VirtualDisplayUiState.DriverDisabled;
        if (isStreaming) return VirtualDisplayUiState.Streaming;
        if (hasBoundTarget) return isTargetActive ? VirtualDisplayUiState.Active : VirtualDisplayUiState.Inactive;
        return VirtualDisplayUiState.DriverReady;
    }
}

public sealed record RecoveryPreviewItem(
    string DisplayName,
    string RoleLabel,
    string ActionLabel,
    bool WillBeAffected);
