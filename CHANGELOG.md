# CHANGELOG — WiredScreen

Mọi thay đổi đáng chú ý của dự án **WiredScreen** được ghi nhận tại tài liệu này theo chuẩn [Keep a Changelog](https://keepachangelog.com/vi/1.0.0/).

---

## [0.1.0] — 2026-12-18 (Task 01: Foundation, Hardware Inspection & USB PoC)

### Đã thêm (Added)
- **Khởi tạo kiến trúc & Git**:
  - Cấu trúc dự án đa nền tảng `windows/`, `android/`, `shared/`, `drivers/`, `scripts/`, `docs/`, `releases/` cùng `.gitignore` hoàn chỉnh.
  - Đặc tả giao thức nhị phân `shared/protocol/wire_protocol_v1.json` (header 24-byte Big-Endian, magic `WSRN`, giới hạn kích thước an toàn 4 MiB) và cấu hình `shared/schemas/device_profiles.json` (`TAB_A9_TARGET`, `AUTO_NATIVE`).
- **Windows Host v0.1 (`WiredScreen.sln` — .NET 8 LTS / WPF)**:
  - `WiredScreen.Core`: Bộ model trạng thái, giao diện trừu tượng hóa (`IDeviceDiscovery`, `IVideoEncoderProbe`, `IVideoEncoder`, `ITransport`, `IPerformanceMonitor`), bộ đóng gói framing an toàn với partial read/write, xác thực phiên HMAC-SHA256 và kiểm tra toàn vẹn CRC-32.
  - `WiredScreen.Encoder`: `WindowsHardwareEncoderProbe` liệt kê GPU qua DXGI, dò an toàn `amfrt64.dll` / `nvEncodeAPI64.dll` bằng `NativeLibrary.TryLoad` và chạy smoke test mã hóa khung hình NV12 tổng hợp `1340x800 @ 60fps, 15 Mbps` trên các Media Foundation H.264 MFT.
  - `WiredScreen.Transport`: `AdbClient` tự động tìm ADB, lọc thiết bị USB vật lý, chỉ thao tác theo `-s <serial>`, và `AdbReverseLoopbackTransport` chỉ bind vào `127.0.0.1:38451` kèm cơ chế tự gỡ đúng cổng reverse tunnel khi ngắt kết nối.
  - `WiredScreen.App`: Giao diện desktop WPF tiếng Việt chuyên nghiệp, không chặn UI thread, hiển thị đầy đủ trạng thái kết nối, GPU, encoder, thiết bị USB, Ping RTT, đo băng thông hai chiều và log giới hạn 300 dòng.
  - `WiredScreen.Tests`: Bộ kiểm thử tự động xUnit kiểm chứng framing bị phân mảnh, CRC-32, phiên giao tiếp hai chiều TCP loopback và smoke test encoder phần cứng.
- **Android Client v0.1 (`com.wiredscreen.client` — Kotlin / Jetpack Compose)**:
  - Giao diện landscape tối giản gồm màn hình Splash, bảng điều khiển Kết nối USB, màn hình Chẩn đoán phần cứng & `MediaCodecList` H.264 thực tế, và khung `SurfaceView` chuẩn bị cho giai đoạn video streaming.
  - `UsbLoopbackClient` kết nối tới `127.0.0.1:38451`, thực hiện xác thực `HELLO`/`HELLO_ACK`, trao đổi `DEVICE_INFO` & `CAPABILITIES`, phản hồi `PING`/`PONG`, kiểm chứng `TEST_DATA` bằng CRC-32 hai chiều, tự động reconnect có giới hạn kèm exponential backoff và giải phóng socket chuẩn theo lifecycle `onStart`/`onStop`.
  - Cấu hình `network_security_config.xml` khóa lưu lượng cleartext chỉ cho phép `127.0.0.1` / `localhost`.
- **Tự động hóa & Tài liệu**:
  - Bộ script PowerShell trong `scripts/` hỗ trợ đường dẫn có khoảng trắng để kiểm tra môi trường, build Windows, chạy Windows, build Android, cài APK an toàn theo bộ lọc thiết bị và chẩn đoán ADB/USB.
  - Bộ 19 tài liệu quản lý dự án và kỹ thuật bằng tiếng Việt tại thư mục gốc và `docs/`.
