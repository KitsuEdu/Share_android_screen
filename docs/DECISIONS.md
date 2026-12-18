# Nhật ký Quyết định Kiến trúc Kỹ thuật (DECISIONS / ADR)

## ADR-001: Sử dụng ADB Reverse TCP Loopback (`127.0.0.1`) làm kênh USB giai đoạn đầu
- **Quyết định**: Sử dụng `TcpListener(IPAddress.Loopback, 38451)` trên Windows kết hợp `adb -s <serial> reverse tcp:38451 tcp:38451`.
- **Lý do**: Hoạt động 100% offline qua cáp USB, không chạm mạng LAN/Firewall công ty, không cần cài USB filter driver và đạt thông lượng thực tế `~150 Mbps` (dư gấp ~10 lần luồng H.264 `15 Mbps`).

---

## ADR-002: Phát hiện và Kiểm thử Thực tế Hardware Encoder qua DXGI + Media Foundation + `NativeLibrary.TryLoad`
- **Quyết định**: Luôn dùng `NativeLibrary.TryLoad` cho DLL hãng GPU và chạy smoke test khung NV12 thực tế để chọn encoder vượt qua bước xuất gói H.264 (`AMDh264Encoder` trên AMD, `NVENC` trên NVIDIA), lọc bỏ các MFT chưa sẵn sàng như `Microsoft AVC DX12 Encoder` (`0x80041000`).

---

## ADR-003: Chọn .NET 8.0 LTS (WPF) cho Windows và Kotlin + Jetpack Compose + `SurfaceView` cho Android
- **Quyết định**: Kết hợp `.NET 8.0 LTS` (WPF MVVM) ở phía Host với `Kotlin 2.0 + Compose + SurfaceView` ở phía Android để vừa giữ mức tiêu thụ RAM thấp vừa xuất hình trực tiếp từ phần cứng `MediaCodec` ra Hardware Composer.

---

## ADR-004: Khóa Lưu lượng Android về Loopback bằng `network_security_config.xml`
- **Quyết định**: Cấm toàn bộ cleartext traffic ra mạng ngoài, chỉ cho phép duy nhất `127.0.0.1` và `localhost`.

---

## ADR-005: Chọn `VirtualDrivers/Virtual-Display-Driver` (MttVDD — MIT, IddCx UMDF2) cho Màn hình Mở rộng Ảo
- **Quyết định**: Chọn dự án mã nguồn mở `VirtualDrivers/Virtual-Display-Driver` (`MttVDD`) làm trình điều khiển màn hình ảo mục tiêu trên Windows 11 và xây dựng `VirtualDisplayProvider` tương tác qua `vdd_settings.xml` + Named Pipe `\\.\pipe\MTTVirtualDisplayPipe`.
- **Lý do**: Giấy phép MIT minh bạch, kiến trúc User-Mode `IddCx` an toàn không gây BSOD, bản phát hành chính thức đã được ký số hợp lệ (không cần tắt Secure Boot hay bật Test Signing Mode), hỗ trợ khai báo chính xác độ phân giải `1340 x 800 @ 60 Hz` của Samsung Galaxy Tab A9 và tương thích trực tiếp với `DxgiDesktopDuplicationCapture`. Không tự cài trên máy công ty để tuân thủ tuyệt đối quy định bảo mật.

---

## ADR-006: Loại bỏ Khung hình Trước Khi Mã hóa (Pre-Encode Frame Drop) để Bảo toàn Chuỗi Tham chiếu H.264
- **Quyết định**: Giới hạn hàng đợi truyền USB xuống tối đa 3 khung (`BoundedChannel(3)`) và kiểm tra ngưỡng `PendingVideoQueueDepth >= 2` **trước khi đưa khung hình BGRA mới vào bộ mã hóa H.264**.
- **Lý do**: Trong H.264 Low-Latency (IPPP..., không dùng B-frame), mỗi P-frame đều tham chiếu tới khung đã mã hóa liền trước. Nếu mã hóa xong rồi mới vứt bỏ một P-frame trong hàng đợi mạng, toàn bộ các P-frame sau đó sẽ giải mã sai gây vỡ hình cho tới kỳ IDR tiếp theo. Việc chặn ngay trước cửa encoder giúp chuỗi tham chiếu H.264 liền mạch 100% đồng thời ngăn chặn triệt để hiện tượng dồn ứ độ trễ trên USB 2.0.
