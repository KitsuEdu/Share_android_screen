# Nhật ký Quyết định Kiến trúc Kỹ thuật (DECISIONS / ADR)

## ADR-001: Sử dụng ADB Reverse TCP Loopback (`127.0.0.1`) làm kênh USB giai đoạn đầu
- **Quyết định**: Sử dụng `TcpListener(IPAddress.Loopback, 38451)` trên Windows kết hợp `adb -s <serial> reverse tcp:38451 tcp:38451` cho phiên bản nền tảng và MVP.
- **Lý do**:
  - Hoạt động 100% offline qua cáp USB, không chạm vào bảng định tuyến mạng hay Firewall doanh nghiệp.
  - Không cần cài đặt custom WinUSB/libusb filter driver lên máy tính công ty (vốn yêu cầu quyền Administrator và dễ xung đột với driver MTP/ADB gốc của Samsung).
  - Kết quả đo thực tế đạt **150.71 Mbps** với `0` lỗi CRC-32, vượt xa mức `15–25 Mbps` cần thiết cho luồng video H.264 60 FPS.
- **Phương án thay thế đã cân nhắc**:
  - *USB Tethering (RNDIS)*: Bị loại bỏ vì vi phạm yêu cầu cốt lõi và làm thay đổi giao diện mạng của máy công ty.
  - *AOAP (Android Open Accessory Protocol)*: Đưa vào lộ trình nghiên cứu nâng cao ở Task 07 vì yêu cầu chuyển đổi USB PID/VID và cài driver WinUSB trên Windows.
- **Ảnh hưởng**: Người dùng chỉ cần bật `USB Debugging` một lần trên máy tính bảng cá nhân; tầng vận chuyển được bọc sau interface `ITransport` nên có thể bổ sung backend AOAP về sau mà không sửa code video/UI.

---

## ADR-002: Phát hiện và Kiểm thử Thực tế Hardware Encoder qua DXGI + Media Foundation + `NativeLibrary.TryLoad`
- **Quyết định**: Không tin tưởng mù quáng vào tên GPU hay danh sách liệt kê encoder; luôn dùng `NativeLibrary.TryLoad` để dò runtime hãng (`amfrt64.dll`, `nvEncodeAPI64.dll`) và bơm khung hình NV12 tổng hợp để kiểm chứng khả năng xuất gói H.264 thực tế.
- **Lý do**:
  - Dự án phát triển trên máy AMD Ryzen 7 5700G nhưng vận hành chính thức trên máy NVIDIA RTX 4060. Nạp cứng DLL của một hãng sẽ gây `DllNotFoundException` trên máy kia.
  - Thực nghiệm trên Windows 11 Build 26300 chứng minh có encoder (`Microsoft AVC DX12 Encoder`) được hệ điều hành liệt kê là Hardware MFT nhưng thất bại khi cấu hình trực tiếp (`0x80041000`), trong khi `AMDh264Encoder` chạy mượt ở `2.17 ms/frame`.
- **Ảnh hưởng**: Khởi động ứng dụng mất thêm ~150–250 ms trên luồng nền (không làm đơ UI) nhưng đổi lại độ tin cậy chọn encoder đạt 100% trên cả hai máy tính.

---

## ADR-003: Chọn .NET 8.0 LTS (WPF) cho Windows và Kotlin + Jetpack Compose + `SurfaceView` cho Android
- **Quyết định**: Dùng `.NET 8.0 LTS` (có hỗ trợ cài bản portable cấp user không cần quyền Admin) cho Windows Host và `Kotlin 2.0 + Compose + SurfaceView` cho Android Client.
- **Lý do**:
  - `.NET 8 LTS` cho phép viết mã hiệu năng cao (`Span<byte>`, `ArrayPool<byte>`, COM Interop) với bộ nhớ thực tế cực thấp (`~17–48 MB` RAM) và dễ bảo trì hơn nhiều so với viết toàn bộ UI bằng C++/Win32 thuần.
  - Trên Android, Jetpack Compose xử lý giao diện thích ứng đa kích thước (`1340x800` của Tab A9 và `2304x1440` của Tab S9 FE) rất gọn, trong khi `SurfaceView` vẫn đảm bảo đường xuất hình ảnh trực tiếp từ phần cứng `MediaCodec` không qua tầng dựng hình UI.

---

## ADR-004: Khóa Lưu lượng Android về Loopback bằng `network_security_config.xml`
- **Quyết định**: Khai báo quyền `android.permission.INTERNET` (bắt buộc bởi nhân Android để mở `java.net.Socket` kể cả tới `127.0.0.1`), đồng thời áp đặt `cleartextTrafficPermitted="false"` mặc định và chỉ mở duy nhất cho `127.0.0.1` / `localhost`, không nhúng bất kỳ thư viện HTTP/Analytics nào.
- **Lý do**: Đảm bảo tính minh bạch, tuân thủ tuyệt đối nguyên tắc không truyền dữ liệu ra mạng ngoài và giải thích rõ ràng lý do sử dụng quyền hệ thống.
