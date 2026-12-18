# WiredScreen

**WiredScreen** là giải pháp phần mềm cá nhân biến máy tính bảng Android thành **màn hình mở rộng độc lập (Extend Display)** cho máy tính Windows thông qua **một sợi cáp USB Type-C duy nhất**, hoạt động **100% offline** với mã hóa/giải mã phần cứng H.264 độ trễ thấp.

> **Trạng thái hiện tại (`v0.6.0` — Task 06: Touch Input & Gesture Control):**
> - Người dùng đã trực tiếp nghiệm thu đường ống truyền hình ảnh **`v0.5.1-stable-baseline`** đạt độ mượt **~99% so với màn hình vật lý** (`60 FPS` Hardware H.264 + `165 Hz` Independent Cursor qua USB Loopback `127.0.0.1:38451`, CPU đỉnh khi phát YouTube 4K chỉ ~`6.5%`).
> - Đã hoàn thiện hệ thống **Điều khiển Cảm ứng & Cử chỉ Thời gian Thực (`v0.6.0`)** với 3 chế độ (**Chỉ xem — mặc định an toàn**, **Cảm ứng trực tiếp đa điểm `InitializeTouchInjection` + hỗ trợ S Pen**, và **Bàn di chuột `Trackpad`**), ánh xạ 3 không gian tọa độ chính xác `≤ 1 px` và chống kẹt tuyệt đối khi rút cáp USB.
> - Phương án tạo màn hình mở rộng thứ 3 chính thức tại nhà được chốt là **DisplayPort Dummy Plug** trên GPU RTX 4060 (Windows nhận diện trực tiếp như màn hình vật lý chuẩn, không cần cài driver màn hình ảo bên thứ ba).

---

## 1. Đặc điểm cốt lõi

- **Truyền hình ảnh H.264 Phần cứng Trực tiếp qua USB**:
  - Windows tự động phát hiện và sử dụng **NVIDIA NVENC** (trên RTX 4060 ở nhà), **AMD AMF / `AMDh264Encoder`** (trên Ryzen 7 5700G văn phòng), **Intel Quick Sync** hoặc Software Fallback.
  - Android giải mã phần cứng trực tiếp bằng `MediaCodec` (`KEY_LOW_LATENCY`) xuất thẳng lên `SurfaceView` toàn màn hình, giữ nguyên tỷ lệ khung hình, không qua `Bitmap`.
- **5 Cấp độ Nguồn Hiển thị Chủ động (Không tự động chụp màn hình khi mở app)**:
  - **Level 1**: Test Pattern kỹ thuật chuyển động nội bộ (0-disk).
  - **Level 2**: Cửa sổ thử nghiệm Windows thực tế (`SyntheticTestWindow`).
  - **Level 3 & 4**: Màn hình chính và màn hình phụ vật lý qua **Direct3D 11 + DXGI Desktop Duplication** kèm ghép con trỏ chuột phần cứng và lọc Bilinear 2x2 sắc nét.
  - **Level 5**: Tích hợp quản lý an toàn, khóa phiên bản & sao lưu/khôi phục cho `VirtualDrivers/Virtual-Display-Driver` (`26.12.3`, chỉ dùng gói `Driver.Only` offline trên PC ở nhà) hoặc phương án phần cứng **HDMI/DP Dummy Plug** không cần driver bên thứ ba.
- **100% Offline, Khóa Phiên bản & An toàn Doanh nghiệp**:
  - Chỉ giao tiếp qua `127.0.0.1:38451` + `adb -s <serial> reverse`.
  - Không tự tải, không tự cập nhật, không tự cài đặt driver; tách bạch rõ giữa **Xác minh toàn vẹn (`Verification`)** và **Phê duyệt cài đặt (`Approval`)**.

---

## 2. Cấu trúc thư mục

```text
WiredScreen/
├── AGENTS.md                 # Hợp đồng kỹ thuật & chính sách Version Pinning bắt buộc
├── README.md                 # Hướng dẫn thiết lập, build, phát hình & chuyển sang PC ở nhà
├── CHANGELOG.md              # Lịch sử phiên bản (v0.1.0 -> v0.4.0)
├── .gitignore                # Loại trừ build cache, .local/, binary bên thứ ba & snapshot cá nhân
├── windows/                  # WiredScreen Host (.NET 8 LTS, WPF, DXGI, Media Foundation, Win32 Pointer/SendInput)
│   ├── WiredScreen.sln
│   ├── WiredScreen.Core/
│   ├── WiredScreen.Display/  # ExistingDisplay (Physical + DP Dummy Plug) + SnapshotService
│   ├── WiredScreen.Capture/  # DXGI Desktop Duplication + 165 Hz Independent Cursor + Window Capture
│   ├── WiredScreen.Encoder/  # Hardware H.264 + 60 FPS High-Res Pacing Coordinator
│   ├── WiredScreen.Input/    # Native Multi-Touch Injection, Trackpad, CoordinateMapper & Anti-Stuck Tracker
│   ├── WiredScreen.Transport/
│   ├── WiredScreen.App/
│   └── WiredScreen.Tests/    # 32 bài kiểm thử tự động xUnit
├── android/                  # WiredScreen Client (Kotlin, Compose, MediaCodec, SurfaceView, CursorOverlay, Touch/Trackpad)
├── third-party/              # Metadata khóa phiên bản, SHA256SUMS, LICENSE & tài liệu bảo mật VDD
│   └── virtual-display-driver/
├── scripts/                  # Script PowerShell 5.1+ (build, deploy, verify-vdd-package, recover-display)
└── docs/                     # Tài liệu kiến trúc, giao thức, bảo mật dependency & hướng dẫn PC nhà
```

---

## 3. Cách Build, Kiểm tra Toàn vẹn và Chạy Ứng dụng

```powershell
# 1. Kiểm tra môi trường & Build + chạy 18 bài Unit Test trên Windows
powershell -ExecutionPolicy Bypass -File "scripts\setup\check-environment.ps1"
powershell -ExecutionPolicy Bypass -File "scripts\build\build-windows.ps1"

# 2. Xác minh tính toàn vẹn gói Virtual Display Driver 26.12.3 offline (chỉ đọc)
powershell -ExecutionPolicy Bypass -File "scripts\diagnostics\verify-vdd-package.ps1"

# 3. Lưu Snapshot 2 màn hình vật lý & kiểm tra khôi phục ở chế độ Dry Run (an toàn 100%)
powershell -ExecutionPolicy Bypass -File "scripts\recovery\recover-display.ps1" -SaveSnapshot
powershell -ExecutionPolicy Bypass -File "scripts\recovery\recover-display.ps1"

# 4. Mở ứng dụng WiredScreen Host trên Windows
powershell -ExecutionPolicy Bypass -File "scripts\build\run-windows.ps1"
```

---

## 4. Chuyển Dự án sang Máy tính Ở nhà (RTX 4060 + Galaxy Tab A9)

Xem hướng dẫn chi tiết từng bước (bao gồm cách mang theo gói `VirtualDisplayDriver-x64.Driver.Only.zip` offline mà không cần clone lại repo bên thứ ba, quy trình chụp snapshot 2 màn hình vật lý và so sánh với phương án HDMI/DP Dummy Plug) tại:
- [docs/HOME_PC_SETUP.md](docs/HOME_PC_SETUP.md)
- [docs/VIRTUAL_DISPLAY_SETUP.md](docs/VIRTUAL_DISPLAY_SETUP.md)
- [docs/DEPENDENCY_SECURITY.md](docs/DEPENDENCY_SECURITY.md)
- [docs/DISPLAY_RECOVERY.md](docs/DISPLAY_RECOVERY.md)
