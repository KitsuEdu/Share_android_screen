# Tiến độ Thực tế Dự án (PROGRESS)

**Cập nhật lần cuối**: `2026-12-18`  
**Phiên bản hiện tại**: `v0.3.0`  
**Task hiện tại**: **TASK 04B — Level 3: Real Windows Desktop Streaming** (**ĐÃ HOÀN THÀNH CODE, BUILD, DEPLOY & KHỞI CHẠY SẴN SÀNG — `PENDING USER VERIFICATION` CHO TRẢI NGHIỆM DESKTOP THỰC TẾ**)

---

## 1. Các Hạng mục Đã Hoàn thành Thực tế

- [x] **Task 01 (`v0.1.0`)**: Nền tảng Windows + Android, phát hiện GPU/Encoder và giao tiếp USB Loopback hai chiều (`150.71 Mbps`, `0` lỗi CRC-32).
- [x] **Task 02 + 03 + 04A (`v0.2.0`)**: Quản lý nguồn hiển thị (`WiredScreen.Display`), kênh truyền video nhị phân có hàng đợi giới hạn & backpressure, mã hóa H.264 phần cứng (`AMDh264Encoder`) và giải mã phần cứng Android (`c2.exynos.h264.decoder` -> `Fullscreen SurfaceView`) đạt `30.1 FPS` & `59.4 FPS` ở Level 1 & Level 2.
- [x] **Task 04B — Level 3 Real Windows Desktop Streaming (`v0.3.0`)**:
  - Hoàn thiện `DxgiDesktopDuplicationCapture` ghép chính xác con trỏ chuột phần cứng (32-bit Color Alpha, 1-bit Monochrome AND/XOR, 32-bit Masked Color), chống vẽ trùng 2 con trỏ, cập nhật con trỏ mượt ngay cả khi desktop đứng yên, hỗ trợ `PerMonitorV2` DPI Awareness và xoay hướng màn hình.
  - Nâng cấp `BgraToNv12Converter` lên nội suy song tuyến tính **2x2 Fixed-Point Bilinear Filtering** giữ độ nét chữ nhỏ của Chrome/Figma/Taskbar và giữ nguyên tỷ lệ hình ảnh (Fit Center / Letterbox, không kéo méo, không cắt cạnh desktop).
  - Kiểm chứng tự động (`11/11` xUnit tests PASS) trên tất cả các độ phân giải mục tiêu `1280x720`, `1340x800`, `1600x900`, `1920x1080`.
  - Cập nhật giao diện Windows Host v0.3 đặt **`Màn hình chính Windows (Level 3)`** (xác định động qua hệ thống `IsPrimary`) làm nguồn chọn mặc định với `Auto Fit`, `60 FPS`, `15 Mbps`, không tự mở cửa sổ thử nghiệm Level 2 và chỉ bắt đầu thu hình khi người dùng nhấn **Start Streaming**.
  - Đã build, cài APK v0.3.0 lên **Samsung Galaxy Tab S9 FE**, mở sẵn cả hai ứng dụng và kết nối sẵn kênh USB để người dùng trực tiếp nhấn **Start Streaming** nghiệm thu.

---

## 2. Hạng mục Chờ Người dùng Trực tiếp Nghiệm thu / Kiểm tra tại Nhà

- **Nghiệm thu trực quan Level 3 (Màn hình chính Windows thực tế — Chrome, Figma, Start Menu, con trỏ chuột)**: **`PENDING USER VERIFICATION`** (tuân thủ nguyên tắc bảo mật máy công ty: AI không tự bấm chụp màn hình làm việc thực tế, đã mở sẵn 2 ứng dụng ở trạng thái `Connected` để người dùng trực tiếp bấm nút *Start Streaming*).
- **Level 5 — Cài đặt `MttVDD` Virtual Display Driver & Kiểm chứng trên PC RTX 4060 + Galaxy Tab A9 (USB 2.0)**: **`PENDING HOME TEST`**.

---

## 3. Công việc Tiếp theo (Sau khi Người dùng Nghiệm thu Level 3)

- **Task 05**: Tối ưu chuyển đổi `BGRA -> NV12` trực tiếp bằng D3D11 GPU Video Processor zero-copy và tinh chỉnh hiệu năng dài hạn.
- **Task 06**: Điều khiển cảm ứng (`Touch Input`) ánh xạ tọa độ từ `SurfaceView` trên tablet ngược về màn hình Windows.
