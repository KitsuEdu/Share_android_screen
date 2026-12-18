# Tiến độ Thực tế Dự án (PROGRESS)

**Cập nhật lần cuối**: `2026-12-18`  
**Phiên bản hiện tại**: `v0.2.0`  
**Task vừa hoàn thành**: **TASK 02 + TASK 03 + TASK 04A — Display Management, Production USB Streaming Transport & First Live Screen** (**HOÀN TẤT TRÊN THIẾT BỊ THẬT**)

---

## 1. Các Hạng mục Đã Hoàn thành Thực tế

### Giai đoạn Task 01 (`v0.1.0`)
- [x] Kiểm tra môi trường Windows & Android, smoke test H.264 encoder, khởi tạo Git, xây dựng Windows Host v0.1 + Android Client v0.1 và kiểm chứng giao tiếp USB hai chiều (`150.71 Mbps`, `0` lỗi CRC-32).

### Giai đoạn Task 02 + Task 03 + Task 04A (`v0.2.0`)
- [x] **Display Management (`WiredScreen.Display`)**:
  - `ExistingDisplayProvider` nhận diện chính xác các màn hình vật lý qua DXGI + Win32 (`DISPLAY1: 1920x1200@60Hz Secondary`, `DISPLAY2: 1920x1080@60Hz Primary`, DPI `100%`) và tự cập nhật khi cấu hình màn hình thay đổi.
  - Đánh giá nguồn phát hành chính thức và hiện thực `VirtualDisplayProvider` cho `VirtualDrivers/Virtual-Display-Driver` (`MttVDD`, MIT, IddCx UMDF2 đã ký số, cấu hình `vdd_settings.xml` `1340x800@60Hz` + Named Pipe `MTTVirtualDisplayPipe`); báo rõ trạng thái `UNVERIFIED (PENDING HOME TEST)` khi chưa cài trên máy công ty.
  - `TestPatternProvider` và cửa sổ WPF thực tế `SyntheticTestWindow` chứa dữ liệu tổng hợp tiếng Việt an toàn.
- [x] **Screen Capture Engine (`WiredScreen.Capture`)**:
  - Hiện thực `DxgiDesktopDuplicationCapture` (Direct3D 11 + `IDXGIOutput1::DuplicateOutput`), `Win32WindowCapture` (`PW_RENDERFULLCONTENT`) và `SyntheticTestPatternCapture` (`0` ghi đĩa, nghỉ khi màn hình tĩnh).
- [x] **Production USB Video Transport (`WiredScreen.Transport`)**:
  - Bổ sung 8 loại thông điệp streaming (`STREAM_CONFIG` .. `STREAM_ERROR`), đóng gói video nhị phân thuần (16-byte subheader + H.264 Annex-B, 0% JSON/Base64), hàng đợi giới hạn 3 khung, cổng Backpressure trước khi encode bảo toàn chuỗi P-frame, và Heartbeat RTT định kỳ.
- [x] **Live H.264 Hardware Encode & Android MediaCodec Hardware Decode (`WiredScreen.Encoder` + `Android Client`)**:
  - Phát trực tiếp thành công từ Windows (`AMDh264Encoder` Hardware) qua cáp USB sang **Samsung Galaxy Tab S9 FE** (`c2.exynos.h264.decoder` Hardware -> `Fullscreen SurfaceView` giữ chuẩn tỷ lệ khung hình):
    - **Level 1 @ 30 FPS (`1340x800`)**: Host `30.2 FPS` (`CPU 1.8%`, `RAM 103.6 MB`), Tablet `30.1 FPS` (`RAM 155.1 MB`).
    - **Level 1 @ 60 FPS (`1340x800`)**: Host **`60.4 FPS`** (`CPU 3.2%`, `RAM 110.6 MB`, `Drop 0`), Tablet **`59.4 FPS`** (`Decode 13.88 ms`, `RAM 141.7 MB`).
    - **Level 2 (Capture Cửa sổ WPF Thực tế)**: Hiển thị trực tiếp cửa sổ Windows thực tế lên màn hình Galaxy Tab S9 FE sắc nét, đúng màu và tỷ lệ.
    - Kiểm chứng `Stop Streaming` xóa sạch frame cũ không bị treo hình và `Disconnect / Reconnect` sạch sẽ (`0` lỗi `logcat`, `7/7` xUnit PASS, `2/2` JUnit PASS).

---

## 2. Các Hạng mục Bị Giới hạn ở Văn phòng / Cần Kiểm tra tại Nhà

- **Cài đặt `MttVDD` Virtual Display Driver (Level 5 — Extend Display khi chỉ có 1 màn hình)**: `PENDING HOME TEST` (không cài driver hệ thống trên máy công ty; thực hiện trên PC cá nhân ở nhà có quyền Admin).
- **Kiểm chứng trực tiếp trên Environment B (`Intel i5-12400F + NVIDIA RTX 4060 + Samsung Galaxy Tab A9 USB 2.0`)**: `PENDING HOME TEST` (sẽ xác nhận tự động chọn `NVENC` và đo thực tế `1340x800 @ 60 FPS, 15 Mbps` trên cổng USB 2.0 của Tab A9).
- **Capture màn hình làm việc thực tế (Level 3 & 4 — `DISPLAY1` / `DISPLAY2`)**: Đã hoàn tất code `DxgiDesktopDuplicationCapture` trên UI ứng dụng; người dùng chủ động bấm chọn trên `WiredScreen.App.exe` để nghiệm thu trực tiếp.

---

## 3. Công việc Tiếp theo (TASK 05 & TASK 06)

1. Khi mang về máy ở nhà: Cài `VirtualDrivers/Virtual-Display-Driver`, nạp cấu hình `1340x800@60Hz` và nghiệm thu kéo thả cửa sổ độc lập trên **RTX 4060 + Galaxy Tab A9**.
2. **Task 05**: Đưa bước chuyển đổi màu `BGRA -> NV12` từ `Parallel.For` CPU lên thẳng `ID3D11VideoProcessor` trên GPU (Zero-Copy D3D11 Texture -> Hardware MFT) và tối ưu hiển thị con trỏ chuột riêng.
3. **Task 06**: Triển khai điều khiển cảm ứng (`Touch Input`) từ `SurfaceView` trên tablet ánh xạ ngược về màn hình mở rộng Windows.
