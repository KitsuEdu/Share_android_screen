# CHANGELOG — WiredScreen

Mọi thay đổi đáng chú ý của dự án **WiredScreen** được ghi nhận tại tài liệu này theo chuẩn [Keep a Changelog](https://keepachangelog.com/vi/1.0.0/).

---

## [0.4.0] — 2026-12-18 (Task 04D.1 — Secure Driver Integration, Version Pinning & Virtual Display Preparation)

### Đã thêm & Cải tiến Bảo mật (Added & Security)
- **Version Pinning & Kiểm toán Bảo mật Độc lập (`third-party/virtual-display-driver/`)**:
  - Khóa cứng phiên bản `VirtualDrivers/Virtual-Display-Driver` tại tag **`26.12.3`** (full commit SHA `baae153a41ab5f2fae47a29268456116ecc12599`, gói `VirtualDisplayDriver-x64.Driver.Only.zip`, SHA-256 `9238068c6288e05445381e7bfb111d71e1a554d44f5f9293d5156d181c83c066`) trong `VERSION.lock.json` và `SHA256SUMS.txt` với `"installationApproved": false`, `"automaticUpdate": false`, `"automaticDownload": false`.
  - Cô lập hoàn toàn tệp nhị phân `.zip`/`.dll`/`.cat` và source snapshot bên thứ ba vào `.local/vendor/` (loại trừ khỏi Git qua `.gitignore`).
  - Đối chiếu trực tiếp `MttVDD/Driver.cpp` tại commit `baae153`: phát hiện Named Pipe `\\.\pipe\MTTVirtualDisplayPipe` dùng SDDL `D:(A;;GA;;;WD)` mở quyền Everyone không kiểm tra Admin trên hầu hết lệnh -> **đã gỡ bỏ hoàn toàn mã kết nối Named Pipe khỏi `VirtualDisplayProvider.cs`** và đặt `"namedPipeControlApproved": false`.
  - Xác nhận hai bản vá upstream `e0fc5ef` (watchdog Issue `#531`) và `99ff2c3` (giới hạn mode IddCx) nằm sau tag `26.12.3`; ban hành cấu hình `vdd_settings.xml` tối giản (1 màn hình, 4 mode SDR @ `60 Hz`, tắt `D3D12SwapChain`, tắt `SendLogsThroughPipe`) và cấm chế độ chỉ hiển thị màn hình ảo.
- **Xác minh Gói Driver Offline (`scripts/diagnostics/verify-vdd-package.ps1` & `VddPackageVerifier.cs`)**:
  - Kiểm tra chỉ đọc 100% offline: tồn tại tệp, tên gói, SHA-256, `DriverVer` trong `MttVDD.inf`, chữ ký Authenticode + `X509Chain` + Thumbprint (`SignPath Foundation`) và băm thành viên mật mã của `MttVDD.dll` + `MttVDD.inf` bên trong `MttVDD.cat` qua WinTrust `CryptCAT*`.
  - Phân loại đầy đủ 8 trạng thái chuẩn (`VERIFIED`, `HASH_MISMATCH`, `SIGNATURE_INVALID`, `SIGNATURE_UNKNOWN`, `CATALOG_NOT_VERIFIED`, `VERSION_MISMATCH`, `PACKAGE_MISSING`, `REVIEW_REQUIRED`).
- **Sao lưu & Khôi phục Cấu hình Màn hình (`DisplayTopologySnapshotService.cs` & `scripts/recovery/recover-display.ps1`)**:
  - Chụp snapshot topology màn hình qua Windows CCD (`QueryDisplayConfig`) kèm khóa `machineFingerprintSha256` chống áp nhầm snapshot máy công ty lên máy ở nhà.
  - Script `recover-display.ps1` mặc định chạy ở chế độ **Dry Run**, khóa cứng bảo vệ GPU vật lý (`PCI\` / AMD / NVIDIA / Intel) và toàn bộ màn hình vật lý.
- **Chuẩn bị Level 5 trên Giao diện (`WiredScreen.App` v0.4) & Tài liệu Chuyên sâu**:
  - Bổ sung khu vực **"Mở rộng màn hình — Extend Display (Level 5)"** hỗ trợ đủ 10 trạng thái sẵn sàng thực tế, nút xác minh gói 26.12.3, lưu snapshot 2 màn hình vật lý, chạy khôi phục Dry Run và mở tài liệu hướng dẫn mà không ảnh hưởng tới Level 1–4.
  - Bổ sung 7 bài kiểm thử xUnit mới (tổng cộng **`18/18` xUnit tests PASS**) cùng 5 tài liệu mới (`DEPENDENCY_SECURITY.md`, `DRIVER_VERSION_PINNING.md`, `VIRTUAL_DISPLAY_SETUP.md`, `DISPLAY_RECOVERY.md`, `HOME_PC_SETUP.md`).

---

## [0.3.0] — 2026-12-18 (Task 04B — Level 3: Real Windows Desktop Streaming)

### Đã thêm & Cải tiến (Added & Changed)
- **Hoàn thiện DXGI Desktop Capture & Con trỏ chuột (`DxgiDesktopDuplicationCapture`)**:
  - Tích hợp ghép con trỏ chuột phần cứng (Hardware Cursor Compositing) trực tiếp từ `IDXGIOutputDuplication::GetFramePointerShape` cho cả 3 định dạng chuẩn của Windows: `32-bit Color Alpha`, `1-bit Monochrome AND/XOR` (con trỏ soạn thảo văn bản I-beam) và `32-bit Masked Color XOR`.
  - Chống hiện tượng hai con trỏ (double cursor): chỉ ghép con trỏ phần cứng khi `PointerPosition.Visible != 0` (tự động nhường khi hệ thống/ứng dụng đã vẽ software cursor vào frame), đồng thời đọc vị trí con trỏ ban đầu qua Win32 `GetCursorInfo` trước nhịp di chuyển đầu tiên.
  - Cập nhật vị trí con trỏ chuột mượt ở 60 FPS ngay cả khi toàn bộ màn hình desktop đứng yên (`LastPresentTime == 0 && LastMouseUpdateTime != 0`) mà không cần copy lại texture từ GPU.
  - Bổ sung `app.manifest` khai báo `PerMonitorV2` DPI Awareness và hỗ trợ xoay hướng màn hình (`DXGI_MODE_ROTATION` `0°/90°/180°/270°`).
- **Tối ưu Tỷ lệ Khung hình & Độ nét Chữ nhỏ (`BgraToNv12Converter` & `MainViewModel`)**:
  - Nâng cấp bộ thu phóng tỷ lệ lên **2x2 Fixed-Point Bilinear Filtering** giữ nguyên độ nét chữ nhỏ trên Chrome/Figma/Taskbar khi phát màn hình `1920x1080` sang các cấu hình nhỏ hơn như `1340x800` hay `1600x900` (Fit Center / Letterbox, 0% kéo méo, 0% mất Taskbar).
  - Hỗ trợ đầy đủ các tùy chọn độ phân giải: `Tự động khớp tỷ lệ (Auto Fit)`, `1920 x 1080`, `1600 x 900`, `1340 x 800`, `1280 x 800`, `1280 x 720` (đã kiểm chứng bằng unit test tự động với nguồn tổng hợp 1080p).
- **Cập nhật Giao diện Mặc định cho Level 3**:
  - Phân biệt rõ 5 cấp độ nguồn hiển thị và đặt **`Màn hình chính Windows (Level 3)`** (xác định động qua hệ thống `IsPrimary`) làm nguồn chọn mặc định với thông số `Auto Fit`, `60 FPS`, `15 Mbps`, `Auto Hardware Encoder`.
  - Đảm bảo không tự mở cửa sổ thử nghiệm Level 2 khi chọn Level 3, không tự động capture khi mở ứng dụng (chờ thao tác nhấn *Start Streaming* của người dùng) và báo lỗi thực tế rõ ràng không tự chuyển ngầm về Test Pattern khi có sự cố.

---

## [0.2.0] — 2026-12-18 (Task 02 + Task 03 + Task 04A: Display Management, Streaming Transport & First Live Screen)

### Đã thêm (Added)
- Xây dựng `WiredScreen.Display`, `WiredScreen.Capture`, nâng cấp kênh truyền video nhị phân USB (`BoundedChannel(3)` + Pre-Encode Backpressure), bộ mã hóa phần cứng `MediaFoundationH264VideoEncoder` và bộ giải mã phần cứng Android `H264SurfaceDecoder` (`30.1 FPS` & `59.4 FPS` trên Samsung Galaxy Tab S9 FE).

---

## [0.1.0] — 2026-12-18 (Task 01: Foundation, Hardware Inspection & USB PoC)

### Đã thêm (Added)
- Khởi tạo kiến trúc dự án, Git repository, Windows Host v0.1, Android Client v0.1, dò GPU/Encoder thực tế và kiểm chứng giao tiếp USB hai chiều (`150.71 Mbps`, `0` lỗi CRC-32).
