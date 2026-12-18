# Tiến độ Thực tế Dự án (PROGRESS)

**Cập nhật lần cuối**: `2026-12-18`  
**Phiên bản hiện tại**: `v0.4.0`  
**Task vừa hoàn thành**: **TASK 04D.1 — Secure Driver Integration, Version Pinning & Virtual Display Preparation** (**HOÀN TẤT 100% — KHÔNG CÀI DRIVER LÊN MÁY HIỆN TẠI, `18/18` UNIT TESTS PASS**)

---

## 1. Các Hạng mục Đã Hoàn thành Thực tế

- [x] **Task 01 (`v0.1.0`)**: Nền tảng Windows + Android, phát hiện GPU/Encoder và giao tiếp USB Loopback hai chiều (`150.71 Mbps`, `0` lỗi CRC-32).
- [x] **Task 02 + 03 + 04A (`v0.2.0`)**: Quản lý nguồn hiển thị, kênh truyền video nhị phân `BoundedChannel(3)` + Backpressure, mã hóa H.264 phần cứng (`AMDh264Encoder`) và giải mã phần cứng Android (`c2.exynos.h264.decoder` -> `Fullscreen SurfaceView`) đạt `30.1 FPS` & `59.4 FPS` ở **Level 1** & **Level 2**.
- [x] **Task 04B (`v0.3.0`)**: **Người dùng đã trực tiếp nghiệm thu thành công** cả **Level 3 (Mirror màn hình chính Windows)** và **Level 4 (Mirror màn hình phụ vật lý)** với ghép con trỏ chuột phần cứng DXGI và lọc Bilinear 2x2 sắc nét.
- [x] **Task 04D.1 (`v0.4.0`) — Chuẩn bị Tích hợp An toàn & Khóa Phiên bản cho Level 5 (Extend Display)**:
  - Lưu snapshot cục bộ (ngoài Git, trong `.local/vendor/virtual-display-driver/26.12.3/`) cho tag **`26.12.3`** (full commit SHA: `baae153a41ab5f2fae47a29268456116ecc12599`, gói `VirtualDisplayDriver-x64.Driver.Only.zip`, SHA-256 `9238068c6288e05445381e7bfb111d71e1a554d44f5f9293d5156d181c83c066`).
  - Thiết lập `third-party/virtual-display-driver/VERSION.lock.json`, `SHA256SUMS.txt`, `LICENSE`, `SECURITY_REVIEW.md`, `INSTALLATION.md`, `RECOVERY.md` với `"installationApproved": false`, `"automaticUpdate": false`, `"automaticDownload": false`.
  - Xây dựng và kiểm chứng `scripts/diagnostics/verify-vdd-package.ps1` + `VddPackageVerifier.cs` (xác thực SHA-256, `DriverVer` INF `26.12.3.103`, chữ ký Authenticode `SignPath Foundation` và băm thành viên `MttVDD.dll` + `MttVDD.inf` trong `MttVDD.cat`).
  - Nâng cấp `VirtualDisplayProvider.cs`: loại bỏ hoàn toàn kênh `MTTVirtualDisplayPipe` chưa an toàn (`D:(A;;GA;;;WD)`), nhận diện PnP `Root\MttVDD` qua SetupAPI/CfgMgr32 và chuẩn bị cấu hình màn hình thứ 3 (`1340x800@60Hz` SDR Landscape) có khóa bảo vệ cứng đối với 2 màn hình vật lý.
  - Xây dựng `DisplayTopologySnapshotService.cs` (Windows CCD `QueryDisplayConfig` + khóa `machineFingerprintSha256` chống áp chéo máy) và `scripts/recovery/recover-display.ps1` (mặc định **Dry Run**).
  - Cập nhật giao diện `WiredScreen Host v0.4` bổ sung bảng sẵn sàng **Level 5 (Extend Display)** hỗ trợ đủ 10 trạng thái thực tế và vượt qua **`18/18` bài kiểm thử xUnit**.

---

## 2. Hạng mục Bị Giới hạn Trên Máy Công ty / Chờ Thực hiện Trên PC Ở Nhà

- **Cài đặt `MttVDD` `26.12.3` hoặc gắn HDMI/DP Dummy Plug để kích hoạt màn hình thứ 3 thực tế (Level 5)**:
  - Trên máy công ty (Environment A): **`REJECTED / NOT INSTALLED`** theo đúng kết luận kiểm tra bảo mật và chính sách an toàn doanh nghiệp (hệ thống Windows hiện tại không hề bị thay đổi).
  - Trên máy mục tiêu ở nhà (Environment B: `Core i5-12400F + RTX 4060 + 2 màn hình vật lý + Galaxy Tab A9 USB 2.0`): **`PENDING HOME TEST`** theo quy trình offline đã chuẩn bị sẵn tại [docs/HOME_PC_SETUP.md](HOME_PC_SETUP.md).

---

## 3. Thông tin Quan trọng cho Phiên Làm việc Tiếp theo

- Toàn bộ Level 1, 2, 3, 4 vẫn hoạt động nguyên vẹn; nguồn mặc định khi mở `WiredScreen.App.exe` vẫn là **`Màn hình chính Windows (Level 3)`**.
- Các bước tiếp theo trong lộ trình:
  - Kiểm chứng thực tế Level 5 trên PC RTX 4060 + Galaxy Tab A9 ở nhà (bằng gói `Driver.Only` `26.12.3` đã khóa hoặc HDMI/DP Dummy Plug trên cổng dư của RTX 4060).
  - **Task 05**: Tối ưu chuyển màu `BGRA -> NV12` bằng D3D11 GPU Video Processor và tinh chỉnh hiệu năng dài hạn.
  - **Task 06**: Điều khiển cảm ứng (`Touch Input`) từ tablet về màn hình mở rộng Windows.
