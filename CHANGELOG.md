# CHANGELOG — WiredScreen

Mọi thay đổi đáng chú ý của dự án **WiredScreen** được ghi nhận tại tài liệu này theo chuẩn [Keep a Changelog](https://keepachangelog.com/vi/1.0.0/).

---

## [0.2.0] — 2026-12-18 (Task 02 + Task 03 + Task 04A: Display Management, Streaming Transport & First Live Screen)

### Đã thêm (Added)
- **Quản lý Nguồn Hiển thị (`WiredScreen.Display` — Task 02)**:
  - `ExistingDisplayProvider`: Tự động phát hiện danh sách màn hình vật lý qua DXGI + Win32 GDI/SHCore (phân biệt màn hình chính/phụ, tên màn hình, độ phân giải, tần số quét, tỷ lệ DPI, tọa độ desktop, hướng xoay) và tự làm mới khi Windows thay đổi cấu hình hiển thị.
  - `VirtualDisplayProvider`: Đánh giá và tích hợp adapter cho trình điều khiển màn hình ảo mã nguồn mở `VirtualDrivers/Virtual-Display-Driver` (`MttVDD`, MIT, IddCx UMDF2 đã ký số) qua `vdd_settings.xml` (`1340x800 @ 60Hz`) và Named Pipe `\\.\pipe\MTTVirtualDisplayPipe`; báo cáo trung thực trạng thái `UNVERIFIED (PENDING HOME TEST)` khi chưa cài trên máy công ty.
  - `TestPatternProvider` & `SyntheticTestWindow`: Nguồn hình ảnh kiểm thử tổng hợp chuyển động thời gian thực (nền tối/sáng, chữ tiếng Việt nhiều kích thước, lưới mảnh 1px, 8 cột màu, dải gradient, đồng hồ mili-giây, frame counter) dưới cả hai dạng nội bộ (Level 1) và cửa sổ WPF thực tế trên Windows (Level 2).
- **Thu nhận & Mã hóa H.264 Trực tiếp (`WiredScreen.Capture` & `WiredScreen.Encoder` — Task 04A)**:
  - `DxgiDesktopDuplicationCapture` (Direct3D 11 + `IDXGIOutput1::DuplicateOutput` xử lý `DXGI_ERROR_WAIT_TIMEOUT`, `DXGI_ERROR_ACCESS_LOST`, `RowPitch`), `Win32WindowCapture` (`PW_RENDERFULLCONTENT`) và `SyntheticTestPatternCapture` (`0` ghi file ra ổ cứng).
  - `BgraToNv12Converter` (BT.709 Studio Range song song đa nhân, tự căn khung Letterbox/Pillarbox giữ nguyên tỷ lệ khung hình, không méo chữ, không crop) và `MediaFoundationH264VideoEncoder` (Low-Latency, tắt B-frames, ép IDR động qua `ICodecAPI`, chuẩn hóa `SPS/PPS` Annex-B).
  - `VideoStreamingCoordinator`: Điều nhịp 15/30/60 FPS chính xác, cổng Backpressure loại bỏ khung thô trước khi encode để bảo toàn chuỗi tham chiếu P-frame H.264, tự đồng bộ lại khi Reconnect.
- **Kênh USB Video Streaming & Giao diện (`WiredScreen.Transport`, `WiredScreen.App`, `Android Client` — Task 03 & 04A)**:
  - Mở rộng giao thức nhị phân v1 với `STREAM_CONFIG`, `STREAM_START`, `STREAM_STOP`, `VIDEO_CONFIG`, `VIDEO_FRAME` (16-byte binary subheader + raw H.264 Annex-B, 0% JSON/Base64), `REQUEST_KEYFRAME`, `STREAM_STATS`, `STREAM_ERROR`, hàng đợi giới hạn 3 khung và Heartbeat Ping tự động.
  - Cập nhật giao diện WPF Windows Host v0.2: chọn nguồn hiển thị, độ phân giải, FPS (`15/30/60`), Bitrate (`5..30 Mbps`), chọn Encoder (`Auto` hoặc chỉ định), nút `Start / Stop Streaming` chủ động và bảng thống kê hiệu năng hai đầu theo thời gian thực.
  - Xây dựng `H264SurfaceDecoder` trên Android (`MediaCodec` phần cứng `c2.exynos.h264.decoder` -> `SurfaceView` toàn màn hình Immersive, giữ đúng tỷ lệ hình ảnh, menu nổi siêu gọn có thể ẩn, performance overlay tùy chọn, xóa sạch frame cũ ngay khi dừng stream hoặc mất kết nối).

### Đã sửa (Fixed)
- Sửa lỗi COM marshaling `SAFEARRAY` khi đọc blob `SPS/PPS` (`BUG-005`), tối ưu bộ điều nhịp sub-16ms trên Windows để mở khóa chuẩn `60 FPS` thực tế (`BUG-006`) và thêm chốt chống khởi tạo kép `MediaCodec` khi gắn `Surface` (`BUG-007`).

---

## [0.1.0] — 2026-12-18 (Task 01: Foundation, Hardware Inspection & USB PoC)

### Đã thêm (Added)
- Khởi tạo cấu trúc dự án đa nền tảng `windows/`, `android/`, `shared/`, `drivers/`, `scripts/`, `docs/`, `releases/`, Git repository và `.gitignore`.
- Xây dựng Windows Host v0.1, Android Client v0.1, dò GPU/Encoder thực tế và kiểm chứng giao tiếp USB hai chiều (`150.71 Mbps`, `0` lỗi CRC-32) trên Samsung Galaxy Tab S9 FE.
