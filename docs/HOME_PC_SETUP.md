# Hướng dẫn Chuyển Dự án & Triển khai Offline trên PC ở Nhà (`HOME_PC_SETUP`)

Tài liệu này hướng dẫn từng bước chuyển dự án **WiredScreen** cùng gói driver đã kiểm chứng từ **Máy phát triển tại văn phòng (Environment A)** về **Máy mục tiêu chính thức ở nhà (Environment B: Intel Core i5-12400F + NVIDIA RTX 4060 + 2 màn hình vật lý + Samsung Galaxy Tab A9 USB 2.0)** mà **không cần clone lại mã nguồn bên thứ ba**.

---

## 1. Những Gì Cần Mang Về Máy Ở Nhà

1. **Source code dự án `WiredScreen`** (qua Git repository hoặc chép thư mục dự án sạch).
2. **Một tệp gói driver offline duy nhất đã kiểm chứng** (lưu riêng ngoài Git, chép qua USB cá nhân nếu được phép hoặc tải lại đúng URL release cố định rồi đối chiếu với `VERSION.lock.json`):
   - Tên tệp: `VirtualDisplayDriver-x64.Driver.Only.zip` (`189,381` bytes)
   - SHA-256 bắt buộc: `9238068c6288e05445381e7bfb111d71e1a554d44f5f9293d5156d181c83c066`
   - Đặt vào đúng đường dẫn trong thư mục dự án trên PC ở nhà:
     ```text
     <Thư_mục_WiredScreen>\.local\vendor\virtual-display-driver\26.12.3\package\VirtualDisplayDriver-x64.Driver.Only.zip
     ```
   - **Không cần** mang theo hay clone lại mã nguồn C++ của repository `Virtual-Display-Driver`.
   - **Không sao chép** thư mục `.local\display-snapshots\` của máy văn phòng sang máy ở nhà (máy ở nhà sẽ tự chụp snapshot 2 màn hình vật lý riêng của nó).

---

## 2. Quy trình Thiết lập & Kiểm tra trên PC ở Nhà (RTX 4060 + Tab A9)

### Bước 1: Kiểm tra môi trường & Build trên PC ở nhà
```powershell
powershell -ExecutionPolicy Bypass -File "scripts\setup\check-environment.ps1"
powershell -ExecutionPolicy Bypass -File "scripts\build\build-windows.ps1"
```
- Xác nhận `WindowsHardwareEncoderProbe` trên máy ở nhà tự động phát hiện **NVIDIA GeForce RTX 4060** và chọn bộ mã hóa phần cứng **NVIDIA NVENC H.264 MFT**.

### Bước 2: Cài ứng dụng Android lên Samsung Galaxy Tab A9
- Bật **USB Debugging** trên **Samsung Galaxy Tab A9** (`1340 x 800 @ 60 Hz`), cắm cáp USB Type-C vào PC ở nhà và chạy:
  ```powershell
  powershell -ExecutionPolicy Bypass -File "scripts\build\build-android.ps1"
  powershell -ExecutionPolicy Bypass -File "scripts\deploy\deploy-android.ps1"
  ```
- Mở `WiredScreen Host` (`scripts\build\run-windows.ps1`), kết nối USB với Galaxy Tab A9 và kiểm tra nhanh **Level 3 / Level 4** (Mirror màn hình vật lý) ở `1340 x 800 @ 60 FPS, 15 Mbps` để xác nhận băng thông USB 2.0 và NVENC hoạt động mượt.

### Bước 3: Xác minh gói Driver Offline & Chụp Snapshot 2 Màn hình Vật lý của PC ở nhà
```powershell
# 1. Xác minh SHA-256 + Authenticode + Catalog của gói offline (không cần mạng Internet)
powershell -ExecutionPolicy Bypass -File "scripts\diagnostics\verify-vdd-package.ps1"

# 2. Lưu Snapshot cấu hình 2 màn hình vật lý gốc của PC ở nhà
powershell -ExecutionPolicy Bypass -File "scripts\recovery\recover-display.ps1" -SaveSnapshot
```
- Đảm bảo `verify-vdd-package.ps1` báo khớp SHA-256 `9238068c6288e05445381e7bfb111d71e1a554d44f5f9293d5156d181c83c066` và `Xác minh Catalog : True`.

### Bước 4: Kích hoạt Màn hình Mở rộng Thứ 3 (Chọn 1 trong 2 cách)
- **Lựa chọn 1 (Dùng `MttVDD` `26.12.3` offline)**:
  - Làm theo đúng hướng dẫn từng bước trong [third-party/virtual-display-driver/INSTALLATION.md](../third-party/virtual-display-driver/INSTALLATION.md) (tạo `C:\VirtualDisplayDriver\vdd_settings.xml` tối giản 4 mode 60Hz SDR, cài `MttVDD.inf` tạo màn hình thứ 3 `1340 x 800 @ 60 Hz` ở chế độ **Extend Desktop**).
- **Lựa chọn 2 (Không cài driver bên thứ ba — Dùng HDMI/DP Dummy Plug)**:
  - Cắm một chiếc HDMI hoặc DisplayPort Dummy Plug vào cổng xuất hình còn trống thứ 3 trên card **RTX 4060**, đặt chế độ **Extend** (`1340 x 800 @ 60 Hz` qua NVIDIA Custom Resolution hoặc `1280 x 800 @ 60 Hz`).

### Bước 5: Phát Màn hình Mở rộng Độc lập sang Galaxy Tab A9
1. Trong `WiredScreen Host`, nhấn **"Làm mới màn hình"**.
2. Chọn màn hình thứ 3 vừa xuất hiện trong danh sách **Nguồn hình ảnh**.
3. Chọn `Auto Fit` (hoặc `1340 x 800`), `60 FPS`, `15 Mbps` -> nhấn **"2. Bắt đầu phát hình (Start Streaming)"**.
4. Kéo cửa sổ Chrome / ChatGPT từ 2 màn hình vật lý sang màn hình thứ 3 trên Galaxy Tab A9 để sử dụng độc lập.
