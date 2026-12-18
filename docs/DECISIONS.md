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

## ADR-005: Chọn `VirtualDrivers/Virtual-Display-Driver` (MttVDD — MIT, IddCx UMDF2) với Chính sách Version Pinning Nghiêm ngặt
- **Quyết định**: Khóa cố định phiên bản `26.12.3` (full commit `baae153a41ab5f2fae47a29268456116ecc12599`, gói `VirtualDisplayDriver-x64.Driver.Only.zip`, SHA-256 `9238068c6288e05445381e7bfb111d71e1a554d44f5f9293d5156d181c83c066`) trong `VERSION.lock.json` với `"installationApproved": false` mặc định; từ chối cài trên máy công ty (`REJECTED`) và chỉ cho phép cài thủ công có điều kiện trên máy cá nhân ở nhà (`APPROVE WITH CONDITIONS`).

---

## ADR-006: Loại bỏ Khung hình Trước Khi Mã hóa (Pre-Encode Frame Drop) để Bảo toàn Chuỗi Tham chiếu H.264
- **Quyết định**: Giới hạn hàng đợi truyền USB xuống tối đa 3 khung (`BoundedChannel(3)`) và kiểm tra ngưỡng `PendingVideoQueueDepth >= 2` **trước khi đưa khung hình BGRA mới vào bộ mã hóa H.264**.
- **Lý do**: Trong H.264 Low-Latency (IPPP..., không dùng B-frame), mỗi P-frame đều tham chiếu tới khung đã mã hóa liền trước. Nếu mã hóa xong rồi mới vứt bỏ một P-frame trong hàng đợi mạng, toàn bộ các P-frame sau đó sẽ giải mã sai gây vỡ hình cho tới kỳ IDR tiếp theo. Việc chặn ngay trước cửa encoder giúp chuỗi tham chiếu H.264 liền mạch 100% đồng thời ngăn chặn triệt để hiện tượng dồn ứ độ trễ trên USB 2.0.

---

## ADR-007: Vô hiệu hóa Kênh Điều khiển Named Pipe `MTTVirtualDisplayPipe` & Bắt buộc Display Topology Snapshot
- **Quyết định**: Gỡ bỏ hoàn toàn việc gửi lệnh qua `\\.\pipe\MTTVirtualDisplayPipe` khỏi `VirtualDisplayProvider`, đồng thời xây dựng `DisplayTopologySnapshotService` + `scripts/recovery/recover-display.ps1` (mặc định Dry Run, khóa `machineFingerprintSha256`).
- **Lý do**: Kiểm toán trực tiếp `MttVDD/Driver.cpp:2399` ở bản `26.12.3` cho thấy Named Pipe được tạo với SDDL `D:(A;;GA;;;WD)` (cho phép mọi tiến trình `Everyone` gọi lệnh đổi cấu hình/reload driver không kiểm tra quyền Admin), và bản `26.12.3` chưa tích hợp bản vá watchdog `e0fc5ef` (Issue `#531`). Việc dùng cấu hình XML tĩnh tối giản kết hợp Windows CCD API + Snapshot khôi phục theo máy giúp triệt tiêu bề mặt tấn công IPC và bảo vệ tuyệt đối 2 màn hình vật lý.
