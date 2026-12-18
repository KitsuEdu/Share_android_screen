# WiredScreen

**WiredScreen** là giải pháp phần mềm cá nhân biến máy tính bảng Android thành **màn hình mở rộng độc lập (Extend Display)** cho máy tính Windows thông qua **một sợi cáp USB Type-C duy nhất**, hoạt động **100% offline** với mã hóa/giải mã phần cứng H.264 độ trễ thấp.

> **Trạng thái hiện tại (`v0.4.0` — Task 04D.1):**
> - Người dùng đã nghiệm thu thành công trực tiếp trên phần cứng thật cả **4 cấp độ**: **Level 1 (Test Pattern)**, **Level 2 (Cửa sổ Windows thực tế)**, **Level 3 (Mirror màn hình chính Windows)** và **Level 4 (Mirror màn hình phụ vật lý)** ở `30 FPS` & `60 FPS` (`AMDh264Encoder` -> `127.0.0.1:38451` ADB USB -> `c2.exynos.h264.decoder` -> `Fullscreen SurfaceView`).
> - Đã hoàn tất **khóa phiên bản an toàn (Version Pinning `26.12.3` / commit `baae153a41ab5f2fae47a29268456116ecc12599`)**, công cụ xác minh chữ ký & catalog offline (`verify-vdd-package.ps1`), hệ thống **Display Backup & Recovery** (`recover-display.ps1` chế độ Dry Run mặc định) và bảng sẵn sàng **Level 5 (Extend Display — Màn hình thứ 3)** để triển khai an toàn trên PC cá nhân ở nhà (`Core i5-12400F + RTX 4060 + Galaxy Tab A9`).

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
├── windows/                  # WiredScreen Host (.NET 8 LTS, WPF, DXGI, Media Foundation, CCD)
│   ├── WiredScreen.sln
│   ├── WiredScreen.Core/
│   ├── WiredScreen.Display/  # ExistingDisplay + VirtualDisplay + VddPackageVerifier + SnapshotService
│   ├── WiredScreen.Capture/
│   ├── WiredScreen.Encoder/
│   ├── WiredScreen.Transport/
│   ├── WiredScreen.App/
│   └── WiredScreen.Tests/    # 18 bài kiểm thử tự động xUnit
├── android/                  # WiredScreen Client (Kotlin, Compose, MediaCodec, SurfaceView)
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
