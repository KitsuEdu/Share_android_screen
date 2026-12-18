# Kịch bản và Kết quả Kiểm thử Thực tế (TEST_CASES)

Tài liệu này ghi nhận trung thực toàn bộ các bài kiểm thử đã thực hiện trên **Environment A (Office PC — AMD Ryzen 7 5700G + Samsung Galaxy Tab S9 FE `SM-X510`)** qua cả hai đợt phát triển (`v0.1.0` và `v0.2.0`).

---

## 1. Kiểm thử Nền tảng & Giao thức USB (Task 01)

| Mã TC | Tên kịch bản | Kết quả thực tế | Trạng thái |
|---|---|---|---|
| **TC-01** | Phát hiện GPU DXGI & dò runtime AMF/NVENC an toàn không crash | Nhận đúng `AMD Radeon(TM) Graphics` + `amfrt64.dll` v1.4.31.0, bỏ qua NVENC an toàn. | **PASS** |
| **TC-02** | Smoke test mã hóa H.264 phần cứng ở `1340x800` | `AMDh264Encoder` xuất gói H.264 thành công; lọc bỏ `Microsoft AVC DX12 Encoder` lỗi `0x80041000`. | **PASS** |
| **TC-03** | Build & khởi chạy ứng dụng Windows Host | Build `0 Warning, 0 Error`, UI phản hồi mượt không khóa luồng giao diện. | **PASS** |
| **TC-04** | Framing phân mảnh (Partial Read 5–7 bytes) & CRC-32 | Cả xUnit (.NET 8) và JUnit (Kotlin) đều vượt qua 100%. | **PASS** |
| **TC-05** | Bảo vệ thiết bị Android không liên quan khi deploy | Tự động dừng an toàn khi cổng USB chỉ cắm điện thoại Xiaomi 14T Pro. | **PASS** |
| **TC-06** | Đo Ping/Pong RTT & thông lượng nhị phân hai chiều 24 MB | `150.71 Mbps` PC->Tablet, `131.50 Mbps` hai chiều, `0` lỗi CRC-32. | **PASS** |

---

## 2. Kiểm thử Display Management, Video Streaming & First Live Screen (Task 02 + 03 + 04A)

| Mã TC | Tên kịch bản | Các bước thực hiện | Kết quả thực tế | Trạng thái |
|---|---|---|---|---|
| **TC-07** | Nhận diện danh sách màn hình thực tế & trạng thái Virtual Display | Khởi tạo `DisplaySourceCatalog.RefreshSources()` trên máy văn phòng 2 màn hình. | Nhận diện chính xác 2 màn hình vật lý (`DISPLAY1: 1920x1200@60Hz Secondary`, `DISPLAY2: 1920x1080@60Hz Primary`, DPI `100%`), 2 nguồn thử nghiệm chủ động và báo rõ `Virtual Display` ở trạng thái `UNVERIFIED (PENDING HOME TEST)`. | **PASS** |
| **TC-08** | Level 1 Live Video @ 30 FPS qua USB (`1340x800`, 15 Mbps) | Phát `SyntheticTestPatternCapture` -> `AMDh264Encoder` -> USB `127.0.0.1:38451` -> `c2.exynos.h264.decoder` -> `SurfaceView` trên Tab S9 FE. | Tablet hiển thị toàn màn hình mượt **`30.1 FPS`**, chữ tiếng Việt nền sáng/tối sắc nét, 8 cột màu & gradient chuẩn xác, thấy đủ 4 cạnh viền xanh (`0% crop`), đồng hồ ms & frame counter chạy liên tục (`#000125 -> #000187`). CPU Host **`1.8%`**, RAM Host **`103.6 MB`**, RAM Android **`155.1 MB`**. | **PASS** |
| **TC-09** | Level 1 Live Video @ 60 FPS qua USB (`1340x800`) | Nâng cấu hình phát lên `60 FPS` và đo thống kê hai đầu. | Host đạt **`60.4 FPS`** (`CPU 3.2%`, `RAM 110.6 MB`, `Queue 1`, `Drop 0`); Tablet giải mã & hiển thị **`59.4 FPS`** (`Decode 13.88 ms`, `RAM 141.7 MB`), `0` cảnh báo lỗi `MediaCodec`. | **PASS** |
| **TC-10** | Level 2 Capture Cửa sổ Windows Thực tế (`SyntheticTestWindow`) | Mở cửa sổ WPF `SyntheticTestWindow` trên Windows, thu hình qua `Win32WindowCapture` và phát trực tiếp sang Tab S9 FE. | Cửa sổ WPF thực tế trên Windows (kèm thanh tiêu đề, chữ tiếng Việt 12.5pt, đồng hồ ms, 2 khối chuyển động) hiển thị trực tiếp và sắc nét trên màn hình Samsung Galaxy Tab S9 FE. | **PASS** |
| **TC-11** | Kiểm tra `Start / Stop Streaming` & xóa sạch khung hình cũ | Đang phát video toàn màn hình trên tablet thì gọi `StopStreamingAsync` từ Windows Host. | Tablet thoát ngay khỏi chế độ toàn màn hình, giải phóng `MediaCodec` + hủy `SurfaceView`, **không bị treo ở frame cuối**, quay về bảng trạng thái `Đã kết nối — Chờ phát hình`. | **PASS** |
| **TC-12** | Disconnect / Reconnect & bảo toàn ADB Reverse Tunnel sau khi stream | Ngắt kết nối phần mềm sau khi phát video, kiểm tra `adb reverse --list` rồi kết nối lại. | Cổng `tcp:38451` được dọn sạch (giữ nguyên các cổng `47800/47802` khác trên máy), phiên mới tự động reconnect thành công (`Ping RTT = 10.54 – 14.64 ms`), `logcat` `0` crash. | **PASS** |
| **TC-13** | Kiểm thử tự động Bilinear Scaler & Encoder ở `720p/800p/900p/1080p` | Bơm nguồn tổng hợp `1920x1080` qua `BgraToNv12Converter` (Bilinear 2x2) + `AMDh264Encoder` ở `1280x720`, `1340x800`, `1600x900`, `1920x1080`. | Toàn bộ 4 cấu hình độ phân giải đều khởi tạo và xuất gói H.264 + SPS/PPS thành công (`11/11` xUnit PASS). | **PASS** |
| **TC-14** | Level 3 Nghiệm thu Trực tiếp Màn hình Chính Windows & Con trỏ chuột | Mở sẵn `WiredScreen.App.exe` (chọn mặc định `Màn hình chính Windows (Level 3)`, `Auto Fit`, `60 FPS`, `15 Mbps`, trạng thái `Connected`), người dùng tự tay nhấn `2. Bắt đầu phát hình` và mở Chrome/Figma/di chuyển chuột. | Ứng dụng Windows & Android đã kết nối sẵn qua USB chờ người dùng nhấn nút nghiệm thu trực tiếp. | **PENDING USER VERIFICATION** |
| **TC-15** | Level 5 Màn hình Mở rộng Ảo (`MttVDD` IddCx) & PC RTX 4060 + Tab A9 | Cài `VirtualDrivers/Virtual-Display-Driver` trên PC ở nhà, bật Extend `1340x800@60Hz` và phát qua USB 2.0 sang Galaxy Tab A9. | Không cài driver trên máy công ty; phần cứng Environment B đặt ở nhà. | **PENDING HOME TEST** |
