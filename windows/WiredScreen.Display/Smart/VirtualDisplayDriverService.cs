using WiredScreen.Core.Models;

namespace WiredScreen.Display.Smart;

public enum VirtualDisplayDriverState
{
    NotInstalled, InstalledDisabled, InstalledReady, InstalledMissingModes, InstalledIncompatible,
    DriverError, RestartRequired, ConfigurationConflict, Unknown
}

/// <summary>Read-only diagnostics for the installed driver and currently published CCD targets.</summary>
public static class VirtualDisplayDriverService
{
    public static VirtualDisplayDriverState Classify(bool present, uint problemCode, bool hasTarget,
        bool conflict, IReadOnlyList<DisplayModeInfo> publishedModes, int width, int height)
    {
        if (!present) return VirtualDisplayDriverState.NotInstalled;
        if (problemCode == 22) return VirtualDisplayDriverState.InstalledDisabled;
        if (problemCode == 14) return VirtualDisplayDriverState.RestartRequired;
        if (problemCode != 0) return VirtualDisplayDriverState.DriverError;
        if (conflict) return VirtualDisplayDriverState.ConfigurationConflict;
        if (!hasTarget) return VirtualDisplayDriverState.Unknown;
        if (width > 0 && height > 0 && publishedModes.Count > 0
            && !publishedModes.Any(m => m.Width == width && m.Height == height && Math.Abs(m.RefreshRateHz - 60) <= 0.5))
            return VirtualDisplayDriverState.InstalledMissingModes;
        return VirtualDisplayDriverState.InstalledReady;
    }

    public static string Describe(VirtualDisplayDriverState state) => state switch
    {
        VirtualDisplayDriverState.NotInstalled => "Chưa thiết lập màn hình ảo",
        VirtualDisplayDriverState.InstalledDisabled => "Màn hình ảo chưa được kích hoạt (Code 22)",
        VirtualDisplayDriverState.InstalledReady => "Màn hình ảo đã sẵn sàng",
        VirtualDisplayDriverState.InstalledMissingModes => "Thiếu chế độ 60 Hz phù hợp với máy tính bảng",
        VirtualDisplayDriverState.InstalledIncompatible => "Driver màn hình ảo không tương thích",
        VirtualDisplayDriverState.DriverError => "Không thể khởi động màn hình ảo",
        VirtualDisplayDriverState.RestartRequired => "Windows yêu cầu khởi động lại để dùng màn hình ảo",
        VirtualDisplayDriverState.ConfigurationConflict => "Ứng dụng khác đang quản lý màn hình ảo",
        _ => "Chưa xác minh được màn hình ảo"
    };
}
