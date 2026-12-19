namespace WiredScreen.Display.Smart;

/// <summary>
/// Lớp trừu tượng cho mọi thao tác cấu hình màn hình Windows (CCD API).
/// Cho phép kiểm thử đơn vị 100% bằng mock mà không tác động tới phần cứng thật.
/// </summary>
public interface IDisplayConfigurationBackend
{
    /// <summary>Liệt kê toàn bộ màn hình đang hoạt động và đang kết nối nhưng chưa mở rộng (inactive connected).</summary>
    IReadOnlyList<ManagedDisplayInfo> QueryAllDisplays();

    /// <summary>Liệt kê các chế độ độ phân giải / tần số quét hợp lệ mà màn hình đích hỗ trợ.</summary>
    IReadOnlyList<DisplayModeInfo> QuerySupportedModes(ManagedDisplayInfo display);

    /// <summary>Chụp snapshot topology hiện tại kèm mã băm toàn vẹn.</summary>
    SmartDisplaySnapshot CaptureSnapshot(DisplaySnapshotKind kind, string machineFingerprint);

    /// <summary>Kiểm tra tính hợp lệ của thay đổi topology qua <c>SDC_VALIDATE</c> (KHÔNG thay đổi hệ thống).</summary>
    (bool Passed, int ErrorCode, string Message) ValidateTopologyChange(DisplayTopologyChangeRequest request);

    /// <summary>Áp dụng thay đổi topology tạm thời trong phiên hiện tại (không lưu vĩnh viễn database).</summary>
    (bool Succeeded, int ErrorCode, string Message) ApplyTopologyChange(DisplayTopologyChangeRequest request);

    /// <summary>Khôi phục trạng thái màn hình mục tiêu từ snapshot hợp lệ.</summary>
    (bool Succeeded, int ErrorCode, string Message) RestoreFromSnapshot(SmartDisplaySnapshot snapshot, string? targetMonitorPathOnly);
}
