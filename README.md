# WiredScreen

**WiredScreen** là giải pháp phần mềm cá nhân biến máy tính bảng Android thành **màn hình mở rộng độc lập (Extend Display)** cho máy tính Windows thông qua **một sợi cáp USB Type-C duy nhất**, hoạt động **100% offline** với mã hóa/giải mã phần cứng H.264 độ trễ thấp.

> **Trạng thái hiện tại (`v0.2.0` — Task 02 + 03 + 04A):** Đã truyền và hiển thị thành công hình ảnh H.264 thời gian thực (`30 FPS` & `60 FPS`) từ Windows sang **Samsung Galaxy Tab S9 FE** qua cáp USB (`AMDh264Encoder` Hardware -> `127.0.0.1:38451` ADB USB -> `c2.exynos.h264.decoder` Hardware -> `Fullscreen SurfaceView`). Phần cài đặt Virtual Display Driver (`MttVDD` IddCx) để tạo màn hình mở rộng ảo độc lập đã hoàn tất kiến trúc adapter và sẵn sàng kiểm chứng trên PC cá nhân ở nhà (`RTX 4060 + Galaxy Tab A9`).

---

## 1. Đặc điểm cốt lõi

- **Truyền hình ảnh H.264 Phần cứng Trực tiếp qua USB**:
  - Windows tự động phát hiện và sử dụng **NVIDIA NVENC** (trên RTX 4060 ở nhà), **AMD AMF / `AMDh264Encoder`** (trên Ryzen 7 5700G văn phòng), **Intel Quick Sync** hoặc Software Fallback.
  - Android giải mã phần cứng trực tiếp bằng `MediaCodec` (`KEY_LOW_LATENCY`) xuất thẳng lên `SurfaceView` toàn màn hình, giữ nguyên tỷ lệ khung hình, không qua `Bitmap`.
- **Đa nguồn hiển thị chủ động (Không tự động chụp màn hình khi mở app)**:
  - **Level 1**: Test Pattern kỹ thuật chuyển động nội bộ (kiểm tra chữ tiếng Việt sáng/tối, bảng màu, đồng hồ ms, 0-disk).
  - **Level 2**: Cửa sổ thử nghiệm Windows thực tế (`SyntheticTestWindow` — thu riêng cửa sổ bằng `Win32WindowCapture`, an toàn tuyệt đối trên máy công ty).
  - **Level 3 & 4**: Màn hình vật lý phụ hoặc chính qua **Direct3D 11 + DXGI Desktop Duplication** (chỉ thu khi người dùng chủ động chọn và bấm *Bắt đầu phát hình*).
  - **Level 5**: Adapter `VirtualDisplayProvider` cho trình điều khiển mã nguồn mở `VirtualDrivers/Virtual-Display-Driver` (`MttVDD` IddCx UMDF2 đã ký số — dành cho PC ở nhà).
- **100% Offline & An toàn Doanh nghiệp**:
  - Chỉ giao tiếp qua `127.0.0.1:38451` + `adb -s <serial> reverse`. Không mở cổng LAN, không dùng Wi-Fi, không dùng USB Tethering, không có Cloud/Telemetry.

---

## 2. Cấu trúc thư mục

```text
WiredScreen/
├── AGENTS.md                 # Quy tắc bắt buộc dành cho AI Agent & Developer
├── README.md                 # Hướng dẫn thiết lập, build, phát hình trực tiếp & chuyển máy
├── CHANGELOG.md              # Lịch sử phiên bản (v0.1.0 -> v0.2.0)
├── .gitignore                # Loại trừ build cache, APK/EXE, local.properties, dữ liệu nhạy cảm
├── windows/                  # WiredScreen Host (.NET 8 LTS, WPF, DXGI, Media Foundation)
│   ├── WiredScreen.sln
│   ├── WiredScreen.Core/
│   ├── WiredScreen.Display/
│   ├── WiredScreen.Capture/
│   ├── WiredScreen.Encoder/
│   ├── WiredScreen.Transport/
│   ├── WiredScreen.App/
│   └── WiredScreen.Tests/
├── android/                  # WiredScreen Client (Kotlin, Compose, MediaCodec, SurfaceView)
├── shared/                   # Đặc tả giao thức nhị phân v1 (18 message types) & device profiles
├── drivers/                  # Ghi chú chiến lược Virtual Display Driver (MttVDD IddCx)
├── scripts/                  # Bộ script PowerShell 5.1+ tự động hóa build/deploy/diagnostics
├── docs/                     # Bộ tài liệu kiến trúc, giao thức, benchmark thực tế & tiến độ
└── releases/                 # Thư mục đóng gói phát hành (Task 08)
```

---

## 3. Cách Build, Cài đặt và Phát hình Trực tiếp (First Live Screen)

### Bước 1: Kiểm tra môi trường & Build

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\setup\check-environment.ps1
powershell -ExecutionPolicy Bypass -File .\scripts\build\build-windows.ps1
powershell -ExecutionPolicy Bypass -File .\scripts\build\build-android.ps1 -RunUnitTests
```

### Bước 2: Cài APK lên máy tính bảng Samsung Galaxy Tab

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\deploy\deploy-android.ps1 -LaunchApp
```

### Bước 3: Kết nối USB và Phát hình Trực tiếp

1. Chạy ứng dụng Windows Host:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\build\run-windows.ps1
   ```
2. Chọn máy tính bảng trong mục **Thiết bị USB** và bấm **`1. Kết nối USB (Connect)`**. Chờ trạng thái chuyển sang **`Đã kết nối — Sẵn sàng phát hình (Connected)`**.
3. Chọn **Nguồn hình ảnh** (ví dụ: *Test Pattern*, *Cửa sổ Windows thực tế*, hoặc *Màn hình phụ DISPLAY1*), chọn **Độ phân giải** (`1340 x 800`), **FPS** (`30 FPS` hoặc `60 FPS`), **Bitrate** (`15 Mbps`), **Encoder** (`Auto Hardware`).
4. Bấm **`2. Bắt đầu phát hình (Start Streaming)`**:
   - Máy tính bảng tự động chuyển sang chế độ **toàn màn hình ẩn thanh điều hướng** và hiển thị hình ảnh trực tiếp từ Windows.
   - Trên máy tính bảng, chạm nút nhỏ **`≡`** ở góc trên phải nếu muốn bật **Thông số hiệu năng (Performance Overlay)** hoặc ngắt kết nối.
5. Bấm **`Dừng phát hình (Stop Streaming)`** trên PC bất cứ lúc nào để dừng thu hình, giải phóng bộ mã hóa/giải mã và xóa sạch khung hình trên tablet.

---

## 4. Chuyển Dự án sang Máy tính Ở nhà (RTX 4060 + Galaxy Tab A9)

1. `git clone` hoặc chép thư mục dự án sang PC ở nhà (cài sẵn `.NET 8.0 LTS SDK`, `JDK 17`, `Android SDK Platform 34 + Platform-Tools`).
2. Không cần chỉnh sửa bất kỳ đường dẫn nào trong mã nguồn: chạy `build-windows.ps1` và `build-android.ps1` để biên dịch lại sạch sẽ; hệ thống tự động ưu tiên **NVIDIA NVENC** trên card **RTX 4060**.
3. Để kích hoạt **Extend Display độc lập** khi PC ở nhà chỉ có 1 màn hình vật lý, xem hướng dẫn cài đặt `VirtualDrivers/Virtual-Display-Driver` (`MttVDD` đã ký số) với cấu hình `1340 x 800 @ 60 Hz` trong [docs/DRIVER_STRATEGY.md](docs/DRIVER_STRATEGY.md).
