using WiredScreen.Core.Models;

namespace WiredScreen.App;

/// <summary>
/// Maps internal identifiers and error codes to concise, natural Vietnamese labels
/// for everyday users without renaming backend enums or serialized values.
/// </summary>
public static class UiPresentationMapper
{
    public static string FriendlyState(ConnectionState state) => state switch
    {
        ConnectionState.Initializing => "Đang tìm thiết bị…",
        ConnectionState.WaitingForDevice => "Chờ kết nối USB",
        ConnectionState.DeviceUnauthorized => "Chờ cấp quyền trên máy tính bảng",
        ConnectionState.DeviceDetected => "Đã nhận diện máy tính bảng",
        ConnectionState.PreparingTunnel => "Đang chuẩn bị kết nối…",
        ConnectionState.WaitingForClient => "Đang chờ ứng dụng trên máy tính bảng…",
        ConnectionState.Connecting => "Đang kết nối…",
        ConnectionState.Authenticating => "Đang xác thực kết nối…",
        ConnectionState.Connected => "Đã kết nối — Sẵn sàng",
        ConnectionState.PreparingStream => "Đang chuẩn bị truyền hình ảnh…",
        ConnectionState.Streaming => "Đang truyền hình ảnh",
        ConnectionState.Paused => "Đã tạm dừng",
        ConnectionState.Reconnecting => "Đang chờ kết nối lại…",
        ConnectionState.Disconnected => "Chưa kết nối",
        ConnectionState.Error => "Cần kiểm tra kết nối",
        _ => "Không xác định"
    };

    public static string FriendlyProfileName(StreamProfile profile) => profile.Id switch
    {
        "AUTO_NATIVE" => "Tự động theo thiết bị",
        "TAB_S9_FE_RECOMMENDED" => "Samsung Galaxy Tab S9 FE",
        "TAB_A9_TARGET" => "Samsung Galaxy Tab A9",
        "CUSTOM" => "Tùy chỉnh",
        _ => profile.DisplayName
    };

    public static (string Title, string ActionHint) FriendlyError(string? codeOrMessage)
    {
        if (string.IsNullOrWhiteSpace(codeOrMessage))
            return ("Đã xảy ra lỗi không xác định.", "Thử kết nối lại hoặc xem mục Chẩn đoán.");

        if (codeOrMessage.Contains("UNAUTHORIZED", StringComparison.OrdinalIgnoreCase))
            return ("Máy tính bảng chưa cấp quyền kết nối.", "Hãy mở khóa máy tính bảng và chọn Cho phép.");

        if (codeOrMessage.Contains("DISPLAY_IDENTITY_NOT_FOUND", StringComparison.OrdinalIgnoreCase) ||
            codeOrMessage.Contains("NotFound", StringComparison.OrdinalIgnoreCase))
            return ("Không tìm thấy màn hình đã liên kết.", "Kiểm tra Dummy Plug hoặc liên kết lại màn hình.");

        if (codeOrMessage.Contains("ENCODER", StringComparison.OrdinalIgnoreCase))
            return ("Không thể bắt đầu truyền hình ảnh.", "Thử sử dụng cấu hình chất lượng thấp hơn.");

        return ("Không thể hoàn tất thao tác.", "Kiểm tra kết nối USB rồi thử lại.");
    }
}
