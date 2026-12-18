# Chiến lược và Quản lý An toàn Virtual Display Driver (DRIVER_STRATEGY)

> **Trạng thái hiện tại (`v0.4.0` — Task 04D.1):** Đã hoàn tất kiểm toán mã nguồn tại commit cố định, khóa phiên bản (`Version Pinning`), xác minh chữ ký số & catalog, loại bỏ kênh Named Pipe không an toàn, xây dựng hệ thống sao lưu/khôi phục màn hình (Dry Run mặc định) và chuẩn bị phương án thay thế bằng phần cứng **HDMI/DP Dummy Plug**. **TUYỆT ĐỐI KHÔNG cài đặt driver trên máy công ty (`REJECTED`)**; chỉ cho phép triển khai thủ công có điều kiện trên PC cá nhân ở nhà (`APPROVE WITH CONDITIONS`).

---

## 1. Thông số Phiên bản Đã Khóa Cố định (`VERSION.lock.json`)

| Hạng mục | Giá trị khóa đã kiểm chứng thực tế |
|---|---|
| **Dự án nguồn** | `https://github.com/VirtualDrivers/Virtual-Display-Driver` (`MttVDD`, MIT License) |
| **Tag & INF DriverVer** | **`26.12.3`** (`DriverVer = 12/03/2026,26.12.3.103`, Hardware ID: `Root\MttVDD` / `MttVDD`) |
| **Full Commit SHA** | **`baae153a41ab5f2fae47a29268456116ecc12599`** |
| **Gói sử dụng duy nhất** | `VirtualDisplayDriver-x64.Driver.Only.zip` (`189,381` bytes — không cài `VirtualDriverControl`, không cài `VirtualAudioDriver`) |
| **SHA-256 gói nén** | `9238068c6288e05445381e7bfb111d71e1a554d44f5f9293d5156d181c83c066` (khớp 100% file tải về & GitHub Releases API `digest`) |
| **Chữ ký số & Catalog** | **Valid Authenticode** (`CN=SignPath Foundation`, Issuer `GlobalSign GCC R45 CodeSigning CA 2020`, Thumbprint `3CF8CF26D8BA266C3A483AB7D26D4A818E317D76`). `MttVDD.cat` xác thực khớp PE SHA-256 của `MttVDD.dll` và File SHA-256 của `MttVDD.inf`. |
| **Trạng thái WHQL** | `NOT_WHQL_ATTESTED` (UMDF 2 user-mode driver chạy trong `WUDFHost.exe`, tải hợp lệ khi bật Secure Boot) |
| **Cờ phê duyệt mặc định** | `"installationApproved": false`, `"automaticUpdate": false`, `"automaticDownload": false`, `"namedPipeControlApproved": false` |

---

## 2. Phát hiện Kiểm toán Bảo mật & Biện pháp Kiểm soát Kỷ luật

1. **Vô hiệu hóa Kênh Điều khiển Named Pipe `MTTVirtualDisplayPipe`**:
   - Kiểm tra trực tiếp `MttVDD/Driver.cpp` (dòng `2399`) tại commit `baae153` xác nhận driver khởi tạo Named Pipe với SDDL `D:(A;;GA;;;WD)` cấp quyền `Generic All` cho `Everyone`, trong khi các lệnh `SETDISPLAYCOUNT`, `SETGPU`, `ReloadDriver` không kiểm tra quyền Administrator.
   - Do đó, `VirtualDisplayProvider.cs` **đã gỡ bỏ hoàn toàn mọi kết nối tới `MTTVirtualDisplayPipe`**, tắt `<SendLogsThroughPipe>false</SendLogsThroughPipe>` trong XML mẫu và chỉ sử dụng API chuẩn của Windows (`SetupAPI`, `CfgMgr32`, `QueryDisplayConfig`, `ChangeDisplaySettingsEx`).
2. **Giảm thiểu Rủi ro Watchdog (`Issue #531` / `e0fc5ef`) và Giới hạn Mode (`99ff2c3`)**:
   - Hai commit sửa lỗi `e0fc5ef` và `99ff2c3` được đẩy lên upstream sau thời điểm đóng gói bản `26.12.3` vài giờ và chưa có bản release ký số mới hơn.
   - Khi dùng gói đã ký `26.12.3` trên PC cá nhân ở nhà, bắt buộc tuân thủ:
     - Dùng `vdd_settings.xml` tối giản do `VirtualDisplayProvider.GenerateTabA9VddSettingsXml()` sinh ra (chỉ 1 màn hình ảo, 1 tần số `60 Hz`, 4 độ phân giải SDR: `1340x800`, `1280x800`, `1280x720`, `1920x1080`, `D3D12SwapChain = false`).
     - Chỉ dùng chế độ **Extend Desktop** bên cạnh 2 màn hình vật lý; **cấm chuyển sang chế độ chỉ hiển thị màn hình ảo (*Second screen only*)**.
     - Bắt buộc chụp Snapshot 2 màn hình vật lý bằng `recover-display.ps1 -SaveSnapshot` trước khi cài.

---

## 3. Phương án Thay thế Bằng Phần cứng: HDMI / DisplayPort Dummy Plug

Trên PC ở nhà dùng card rời **NVIDIA GeForce RTX 4060** (có 4 cổng xuất hình, hiện mới cắm 2 màn hình vật lý -> còn trống 2 cổng):
- Có thể cắm một **HDMI hoặc DisplayPort Dummy Plug** vào cổng trống thứ 3 để driver NVIDIA WHQL chính hãng tạo màn hình mở rộng độc lập thứ 3.
- **Ưu điểm vượt trội**: Không cần cài bất kỳ Virtual Display Driver bên thứ ba nào; `WiredScreen` tái sử dụng trực tiếp `ExistingDisplayProvider` + `DxgiDesktopDuplicationCapture` (cơ chế Level 4 đã được người dùng nghiệm thu thành công) và truyền qua cáp USB sang Galaxy Tab A9.
- Chi tiết so sánh và hướng dẫn thiết lập xem tại [docs/VIRTUAL_DISPLAY_SETUP.md](VIRTUAL_DISPLAY_SETUP.md) và [docs/HOME_PC_SETUP.md](HOME_PC_SETUP.md).
