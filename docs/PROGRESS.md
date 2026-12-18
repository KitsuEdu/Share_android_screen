# Tiến độ Thực tế Dự án (PROGRESS)

**Cập nhật lần cuối**: `2026-12-18`  
**Phiên bản hiện tại**: `v0.1.0`  
**Task hiện tại**: **TASK 01 — Project Initialization, Hardware Inspection, Application Foundation & USB Communication** (**HOÀN TẤT**)

---

## 1. Các Hạng mục Đã Hoàn thành Thực tế

- [x] Kiểm tra đầy đủ môi trường Windows 11 Pro (Build 26300), CPU AMD Ryzen 7 5700G, RAM 32 GB, GPU AMD Radeon Graphics (DirectX 12, Feature Level `12_1`, WDDM 3.1) và cấu hình 2 màn hình vật lý.
- [x] Cài đặt bổ sung `.NET 8.0.428 LTS SDK` cấp user (portable, không cần quyền Admin, không sửa hệ thống) và khởi tạo Gradle 8.9 Wrapper chính thức từ bộ đệm cục bộ.
- [x] Viết công cụ và chạy **smoke test thực tế** mã hóa H.264 bằng khung hình NV12 tổng hợp (không capture màn hình công ty): xác nhận `AMDh264Encoder` (Hardware MFT) và `H264 Encoder MFT` (Software fallback) mã hóa trực tiếp `1340x800 @ 30/60 FPS, 15 Mbps` (~2.03–2.17 ms/frame), đồng thời phát hiện `Microsoft AVC DX12 Encoder` trả lỗi `0x80041000` nếu không gắn DX12 Device Manager.
- [x] Khởi tạo Git repository nhánh `main`, `.gitignore` đa nền tảng và cấu trúc dự án sạch sẽ.
- [x] Xây dựng & build thành công (`0 Warning, 0 Error`) solution `windows/WiredScreen.sln` gồm `Core`, `Encoder`, `Transport`, `App` (WPF tiếng Việt) và `Tests` (`4/4` bài test tự động PASS).
- [x] Xây dựng & build thành công (`BUILD SUCCESSFUL`) ứng dụng Android `com.wiredscreen.client` (`app-debug.apk`, Kotlin + Jetpack Compose + `MediaCodecList` diagnostics + `SurfaceView` stage) kèm unit test Kotlin PASS.
- [x] Triển khai APK lên thiết bị thật **Samsung Galaxy Tab S9 FE (`SM-X510`, Android 16 / API 36)** và kiểm chứng trực tiếp qua cáp USB:
  - Handshake xác thực phiên HMAC-SHA256 thành công qua `127.0.0.1:38451`.
  - Đồng bộ thông tin thiết bị & decoder phần cứng (`c2.exynos.h264.decoder`, `LowLatency=True`).
  - Đo thực tế 30 mẫu Ping + 24 MB dữ liệu nhị phân hai chiều: **PC -> Tablet đạt `150.71 Mbps`**, **hai chiều đạt `131.50 Mbps`**, **Min RTT `1.19 ms` (TB `15.60 ms`)**, **lỗi CRC-32 = `0`**, CPU Host `1.91%`, RAM Host `48.1 MB`.
  - Kiểm chứng ngắt kết nối phần mềm tự gỡ đúng cổng `tcp:38451` (bảo toàn nguyên vẹn các cổng reverse `47800/47802` khác trên máy!) và tự động Reconnect thành công.
- [x] Hoàn thiện toàn bộ 19 tài liệu dự án bằng tiếng Việt và 6 script PowerShell tương thích Windows PowerShell 5.1.

---

## 2. Các Hạng mục Chưa Kiểm thử / Bị Giới hạn ở Task 01

- **Kiểm thử rút cáp USB vật lý đột ngột**: `NOT TESTED` (cần thao tác rút/cắm cáp tay của người dùng; cơ chế bắt `EOF` + exponential backoff reconnect ở phần mềm đã được cài đặt và kiểm chứng qua đóng phiên phần mềm).
- **Kiểm thử trên Environment B (Home PC RTX 4060 + Samsung Galaxy Tab A9 USB 2.0)**: `NOT TESTED` tại văn phòng vì phần cứng đặt ở nhà (mã nguồn đã thiết kế zero-hardcoding sẵn sàng mang về nhà clone/chạy ngay).
- **Truyền hình ảnh màn hình mở rộng thực tế**: Nằm ở phạm vi **Task 02 – Task 04** theo đúng lộ trình.

---

## 3. Công việc Tiếp theo (TASK 02 — Virtual Display)

1. Đánh giá và tích hợp `IDisplayProvider` trong module `WiredScreen.Display` mới.
2. Triển khai **2 backend hiển thị**:
   - `ExistingDisplayProvider`: Phục vụ phát triển & kiểm thử pipeline trên máy văn phòng (nơi có sẵn 2 màn hình vật lý và không cài driver hệ thống khi chưa có quyền Admin).
   - `VirtualIddDisplayProvider`: Điều khiển Virtual Display Driver UMDF2 đã ký số trên máy mục tiêu ở nhà (Windows 11 + RTX 4060) để tạo màn hình mở rộng độc lập `1340 x 800 @ 60 Hz`.
3. Cài đặt cơ chế tự động ngắt màn hình ảo an toàn khi đóng ứng dụng hoặc mất kết nối để thu hồi cửa sổ về màn hình chính.

---

## 4. Lưu ý Quan trọng cho AI Agent ở Lượt Tiếp theo

- Trên máy văn phòng hiện tại, `.NET 8.0 LTS SDK` nằm tại `%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe` (các script trong `scripts\build\` đã tự động tìm vị trí này nếu `dotnet` chưa nằm trong `PATH` toàn cục).
- Khi build Android trên máy mới, chỉ cần chạy `scripts\build\build-android.ps1` — script tự sinh `android/local.properties` (đã gitignore) từ `ANDROID_HOME` hoặc `%LOCALAPPDATA%\Android\Sdk`.
- Khi làm việc với `Media Foundation` trên Windows 11 Build 26300, nhớ rằng `Microsoft AVC DX12 Encoder` yêu cầu `IMFDXGIDeviceManager` D3D12, trong khi `AMDh264Encoder` (trên AMD) hoạt động trực tiếp với cả CPU NV12 buffer lẫn D3D11 surface.
