# Tiến độ Thực tế Dự án (PROGRESS)

**Cập nhật lần cuối**: `2026-12-18`  
**Phiên bản hiện tại**: `v0.5.0`  
**Task vừa hoàn thành**: **TASK 05A — Low Latency & Frame Pacing Optimization** (**HOÀN TẤT 100% — ĐẠT CHUẨN `60.5 FPS` GPU ZERO-READBACK + `166.4 Hz` INDEPENDENT CURSOR TRÊN THIẾT BỊ THẬT, `20/20` xUNIT + JUNIT PASS**)

---

## 1. Các Hạng mục Đã Hoàn thành Thực tế

- [x] **Task 01 (`v0.1.0`)**: Nền tảng Windows + Android, phát hiện GPU/Encoder và giao tiếp USB Loopback hai chiều (`150.71 Mbps`, `0` lỗi CRC-32).
- [x] **Task 02 + 03 + 04A (`v0.2.0`)**: Quản lý nguồn hiển thị, kênh truyền video nhị phân `BoundedChannel` + Backpressure, mã hóa H.264 phần cứng (`AMDh264Encoder`) và giải mã phần cứng Android (`c2.exynos.h264.decoder` -> `Fullscreen SurfaceView`).
- [x] **Task 04B (`v0.3.0`)**: Người dùng đã trực tiếp nghiệm thu thành công cả **Level 3 (Mirror màn hình chính Windows)** và **Level 4 (Mirror màn hình phụ vật lý)**.
- [x] **Task 04D.1 (`v0.4.0`)**: Chuẩn bị tích hợp bảo mật, khóa phiên bản `MttVDD 26.12.3` (`VERSION.lock.json`), công cụ xác minh chữ ký/catalog offline và cơ chế sao lưu/khôi phục topology 2 màn hình vật lý cho Level 5.
- [x] **Task 05A (`v0.5.0`) — Tối ưu Độ trễ Thấp, Điều nhịp 60 FPS & Con trỏ Chuột Độc lập**:
  - **Đo Baseline & Khám phá Nguyên nhân Gốc rễ (`BUG-008`, `BUG-009`, `BUG-010`)**:
    - Xác định chính xác nguyên nhân kéo cửa sổ trước đây bị kìm ở **`~31.1 FPS`** là sự kết hợp của `Thread.Sleep(1)` (thực tế ngủ `15.24 ms`) và cơ chế **`PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION`** của Windows 11 22H2+ áp lên tiến trình Host khi cửa sổ nằm sau Chrome/Figma (làm driver `AMDh264Encoder` bị gộp nhịp lên `~29.7 ms/frame`), cộng với bản sao MFT thứ hai thiếu gắn kết PCIe (`31.2 ms`).
  - **Đường ống GPU-Resident Zero-Readback (`0.08 ms` Capture + `0.15 ms` Scale/NV12)**:
    - Nâng cấp `DxgiDesktopDuplicationCapture` lên vòng 4 bề mặt VRAM `D3D11_USAGE_DEFAULT` (`0` CPU readback) và nâng cấp `MediaFoundationH264VideoEncoder` sử dụng phần cứng **`ID3D11VideoProcessor`** (Fit-Center Scaling + `BGRA -> NV12`) -> vòng 3 bề mặt `NV12` căn lề 16 -> `IMFDXGIDeviceManager` + `IMFMediaEventGenerator`, đồng thời bảo toàn 100% nhánh `CPU Fallback`.
    - Ghim encoder lên luồng `Dedicated MTA + MMCSS ("Games")`, điều nhịp bằng `CreateWaitableTimerExW(CREATE_WAITABLE_TIMER_HIGH_RESOLUTION)` và tắt `IgnoreTimerResolution` cho tiến trình Host -> nâng tốc độ truyền thực tế qua USB lên **`60.5 FPS` ổn định (`Interval P50 = 16.64 ms / P95 = 18.72 ms`, `Encode = 6.99 ms`, `CPU = 0.9%`, `RAM = 80.4 MB`)**!
  - **Kênh Con trỏ Chuột Độc lập `166.4 Hz` (`Independent Cursor`) & `Adaptive FPS`**:
    - Bổ sung giao thức nhị phân ưu tiên `CURSOR_STATE (19)` (`49 bytes` coalescing) & `CURSOR_SHAPE (20)` (khôi phục chuẩn Alpha + Monochrome XOR I-beam) vẽ trực tiếp trên `CursorOverlayView` của Android (`0` Compose recomposition, `0` hai con trỏ, tự ẩn khi sang màn hình khác).
    - Triển khai `Adaptive FPS` (hạ luồng video về `0–2 FPS`, `0.0–0.4% CPU` khi màn hình tĩnh trong khi chuột vẫn chạy mượt `166 Hz`, thức dậy `< 0.1 ms` lên `60 FPS` khi có chuyển động) kèm tùy chọn `Fixed FPS` trên giao diện.
  - **Giải mã Hiển thị Tức thì trên Android (`releaseOutputBuffer(0L)` + `60 Hz` Cadence)**:
    - Thu gọn hàng đợi Android xuống `3` gói, hiển thị ngay không chờ playback buffer, đo độc lập `Presented/Rendered FPS` (`59.8 – 60.1 FPS`) + `Interval P95` bằng `MediaCodec.OnFrameRenderedListener`, gọi `Surface.setFrameRate(60f)` và bổ sung tùy chọn khóa cửa sổ `60 Hz` trong menu nổi trên tablet `90 Hz`.

---

## 2. Trạng thái Nghiệm thu & Hạng mục Chờ Kiểm chứng Tiếp theo

- **Nghiệm thu Trực tiếp của Người dùng cho Task 05A (`TC-26`)**: **`PENDING USER VERIFICATION`** — Hai ứng dụng Windows (`v0.5.0`) và Android (`v0.5.0` trên Galaxy Tab S9 FE) đã mở sẵn và kết nối USB với cấu hình mặc định `Màn hình chính Windows (Level 3) + Auto Fit + 60 FPS + 15 Mbps + Chuột Auto (Independent) + Adaptive FPS`, sẵn sàng để người dùng bấm **Bắt đầu phát hình**.
- **Đo Độ trễ Kính-tới-Kính Tuyệt đối (End-to-End Glass-to-Glass Camera Test)**: **`NOT MEASURED`** (chưa dùng camera tốc độ cao bên ngoài; tuyệt đối không lấy USB Ping RTT làm độ trễ hiển thị).
- **Level 5 (Extend Display trên PC RTX 4060 + Galaxy Tab A9 ở nhà)**: **`PENDING HOME TEST`** theo [docs/HOME_PC_SETUP.md](HOME_PC_SETUP.md).
- **Bước tiếp theo trong lộ trình**: **Task 06** — Điều khiển cảm ứng (`Touch Input`) từ tablet về màn hình Windows.
