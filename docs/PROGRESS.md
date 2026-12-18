# Tiến độ Thực tế Dự án (PROGRESS)

**Cập nhật lần cuối**: `2026-12-18`  
**Phiên bản hiện tại**: `v0.6.1` (Xây dựng trên mốc `v0.5.1-stable-baseline` @ commit `ff143fa` và checkpoint `v0.6.0-pre-task06a-checkpoint` @ commit `f9462a1`)  
**Task vừa hoàn thành**: **TASK 06A — Touch Input Stability & Clean Fullscreen Experience (`v0.6.1`)** (**HOÀN TẤT 100% — `34/34` xUNIT + `6/6` JUNIT + LIVE HARDWARE `20/20` HOME/RECENTS RESUME & `10/10` START/STOP PASS, GIỮ NGUYÊN CHUẨN `~60 FPS` VIDEO & `165 Hz` CURSOR, FULLSCREEN SẠCH 100% + MENU 3 NGÓN**)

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
- [x] **Task 05A.1 (`v0.5.1`) — Sửa Lỗi Regression P0 Crash Windows Host Khi Bắt Đầu Phát Hình (`BUG-012`)**:
  - **Xác định Root Cause chính xác từ Windows Event Viewer & Bài tái hiện đa luồng**:
    - Thu thập trực tiếp Event `1026` (`.NET Runtime`: `System.AccessViolationException` tại `WiredScreen.Encoder.MediaFoundationH264VideoEncoder+IMFTransform.ProcessInput`) và Event `1000` (`Application Error`: `0xC0000005` trong `coreclr.dll` & `0xC0000374` `STATUS_HEAP_CORRUPTION` trong `ntdll.dll`), đồng thời tái hiện đúng mã thoát `0xC0000374` bằng texture D3D11 tổng hợp khi Luồng Capture gọi `CopyResource` đồng thời với Luồng Encode `VideoProcessorBlt` và các luồng C++ nội bộ của driver `AMDh264Encoder` trên cùng `ID3D11Device`.
  - **Khôi phục Đường ống An toàn `60 FPS` & Gia cố Bộ nhớ Native**:
    - Tạm vô hiệu hóa riêng cờ `CrashDiagnosticsService.EnableExperimentalGpuZeroReadback = false` (**`PENDING FIX`** cho tới khi triển khai chia sẻ bề mặt liên thiết bị `IDXGIKeyedMutex` hoặc khóa `IMFDXGIDeviceManager::LockDevice` riêng biệt), khôi phục đường ống **`CPU Staging Readback + Bilinear BT.709 (4-Slot IMFSample Ring) -> Hardware H.264 Encoder (AMDh264Encoder)`**.
    - Giữ nguyên **toàn bộ các tối ưu ổn định của Task 05A**: mã hóa phần cứng `AMDh264Encoder` gắn PCIe, điều nhịp `60 FPS` bằng `CreateWaitableTimerExW(HIGH_RESOLUTION)` + tắt `IgnoreTimerResolution` + `Dedicated MTA / MMCSS`, kênh **Independent Cursor `165 Hz`**, chế độ **Adaptive FPS**, `ArrayPool<byte>` và giải mã tức thì `releaseOutputBuffer(0L)` trên Android.
    - Nâng cấp mẫu đầu vào CPU của Async MFT thành **vòng 4 slot `(IMFMediaBuffer, IMFSample)`** và kiểm tra biên dung lượng mảng trước khối `unsafe` trong `BgraToNv12Converter.cs`.
  - **Chẩn đoán Crash 16 Giai đoạn & Kiểm thử Nghiệm thu 3 Chu kỳ USB Thực tế**:
    - Bổ sung `CrashDiagnosticsService` ghi nhật ký xoay vòng `256 KB` cho đủ 16 giai đoạn (`STAGE-01` .. `STAGE-16`), bắt toàn bộ `AppDomain`/`Dispatcher`/`TaskScheduler`/Worker exceptions và tự động phục hồi qua `stream-init.sentinel`.
    - Vượt qua **`23/23` xUnit tests** (Debug & Release, `0 Warning, 0 Error`) và **3 chu kỳ Start/Stop + đổi nguồn & độ phân giải (`1920x1080` Auto Fit, `1340x800` Tab A9 Target, `1920x1080` Moving Counter)** trực tiếp qua USB sang **Samsung Galaxy Tab S9 FE (`SM-X510`)** đạt **`60.1 – 61.1 FPS`**, `0` crash.
- [x] **Checkpoint `v0.5.1-stable-baseline` (Điểm mốc Ổn định Phục vụ Rollback An toàn)**:
  - **Kết quả Nghiệm thu Trực tiếp của Người dùng**: Đã nghiệm thu thành công phiên bản `v0.5.1` (commit nguồn `ff143fa8a403f960cc7d3b88e58651bbc7df389e`) trên **AMD Ryzen 7 5700G + AMD Radeon Graphics + Samsung Galaxy Tab S9 FE**, đánh giá độ mượt đạt **~99% so với màn hình vật lý** (`EnableExperimentalGpuZeroReadback = false`).
  - **Chưa nghiệm thu trên môi trường mục tiêu ở nhà**: **Intel Core i5-12400F + NVIDIA GeForce RTX 4060 + Samsung Galaxy Tab A9 (`1340 x 800 @ 60 Hz`, USB 2.0)** — ghi nhận trung thực là **`NOT YET VERIFIED / PENDING HOME TEST`**.
  - **Khóa Tag & Lưu trữ Bản Build Cục bộ**: Đã gắn annotated Git tag **`v0.5.1-stable-baseline`** tại commit `ff143fa` và đóng gói đầy đủ bản Release Windows Host (`v0.5.1`) + Android Client APK (`v0.5.0`) kèm bảng mã băm `SHA256SUMS.txt` & `MANIFEST.json` vào `releases/v0.5.1-stable-baseline/`.
- [x] **Task 06 (`v0.6.0`) — Hệ thống Điều khiển Cảm ứng, Bút S Pen & Bàn di Chuột Thời gian Thực qua USB**:
  - **Định hướng Màn hình Thứ Ba Chính thức**: Chốt sử dụng **DisplayPort Dummy Plug** trên GPU (Windows nhận diện trực tiếp như màn hình vật lý chuẩn cho cả Video & Touch Input; ngừng phát triển và không cài đặt `MttVDD` hay bất kỳ Virtual Display Driver bên thứ ba nào).
  - **Bảo toàn Tuyệt đối Độ ổn định Video `v0.5.1`**: Giữ nguyên `CrashDiagnosticsService.EnableExperimentalGpuZeroReadback = false` và không thay đổi logic encoder/decoder/pacing; đo thực tế qua cáp USB trên Tab S9 FE đạt nguyên **`60.1 FPS` Host & `60.1 FPS` Android Rendered (`Queue = 1`)**.
  - **Giao thức Nhị phân USB Input (`WireMessageType` `21..32`)**: Bổ sung `TOUCH_FRAME (25)` (`22B + N*18B`), `TOUCH_CANCEL_ALL (26)`, `MOUSE_MOVE (27)`, `MOUSE_BUTTON (28)`, `MOUSE_SCROLL (29)` cùng các thông điệp đồng bộ quyền/chế độ/hình học, tách rời hoàn toàn khỏi luồng video và có gộp sự kiện `MOVE` (`Coalescing`).
  - **Module `WiredScreen.Input` trên Windows & `com.wiredscreen.client.input` trên Android**:
    - **Direct Touch**: Tiêm cảm ứng đa điểm nguyên bản (tối đa **10 ngón** + **S Pen** `TOOL_TYPE_STYLUS` pressure/hover) qua Win32 `InitializeTouchInjection` / `InjectTouchInput` không cần quyền Admin, không gọi `SetCursorPos`.
    - **Trackpad**: Điều khiển con trỏ tương đối giống touchpad laptop qua Win32 `SendInput` (1 ngón di chuyển sub-pixel có gia tốc, chạm 1 ngón click trái, chạm đúp double-click, chạm đúp & giữ để kéo thả, chạm 2 ngón click phải, vuốt 2 ngón cuộn dọc/ngang, chỉnh độ nhạy & đảo chiều cuộn), kẹp chặt trong biên màn hình đang phát.
    - **View Only & Cổng Quyền Điều khiển An toàn**: Mặc định luôn ở *Chỉ xem* và tắt quyền điều khiển trên Host; chỉ nhận input khi người dùng chủ động bật *"Cho phép điều khiển từ tablet"*, kèm nút *"Ngắt điều khiển ngay"* trên PC và chip thoát nhanh `"✕"` + lớp chắn chống chạm xuyên menu `"≡"` trên Android.
    - **Ánh xạ 3 Không gian Tọa độ (`CoordinateMapper ≤ 1 px`) & Chống Kẹt Tuyệt đối**: Kiểm thử tự động trên 6 tổ hợp độ phân giải (`1920x1080`, `1920x1200`, `1340x800`, `1280x800`, `1280x720`), tọa độ âm, DPI `100%/125%/150%`, từ chối điểm chạm trên black bars và tự nhả 100% contact/nút chuột khi ngắt cáp USB.
- [x] **Task 06A (`v0.6.1`) — Ổn định Cuộn Cảm ứng, Khôi phục Vòng đời App Resume & Toàn màn hình Sạch 100%**:
  - **`BUG-01` (`BUG-015`) — Toàn màn hình Sạch 100% & Menu Ẩn 3 Ngón**: Xóa 100% nút nổi `"≡"`, badge chế độ và mọi vùng overlay trong suốt khi streaming; bật Immersive Fullscreen tự khôi phục trong `onResume` / `onWindowFocusChanged(true)`; triển khai `SimultaneousThreeFingerDetector` mở menu ẩn bằng chạm đồng thời 3 ngón (hủy sạch contact đã gửi bằng `TOUCH_CANCEL_ALL`, tự ẩn sau 5 giây, không ảnh hưởng vuốt 1 ngón hay pinch-zoom 2 ngón) kèm hướng dẫn trên màn hình chờ.
  - **`BUG-02` (`BUG-016`) — Khắc phục Cuộn Cảm ứng Không Liên tục (TikTok / Web)**: Thay biến đơn ghi đè `MOVE` bằng hàng đợi tuần tự giới hạn `orderedQueue` (`MAX_PENDING_TOUCH_MOVES = 16`), trích xuất mẫu lịch sử `MotionEvent.historySize` khi vuốt nhanh và bật `POINTER_FLAG_CONFIDENCE` trong `TouchInjectionService.cs` (vượt qua **100/100 lượt vuốt liên tiếp** không rơi `DOWN/UP`, không đảo thứ tự).
  - **`BUG-03` (`BUG-017`, P0) — Tự động Khôi phục Cảm ứng Sau App Resume**: Tách `IsHostStreamingActive` khỏi ngắt socket TCP tạm thời (`Reconnecting`), tự động đồng bộ lại `DISPLAY_GEOMETRY + INPUT_ENABLE/DISABLE + INPUT_MODE_CHANGED` ngay sau khi Android xác thực phiên mới và khóa tuần tự kết nối bằng `lifecycleMutex` (vượt qua **`20/20` chu kỳ Home -> Resume** và **`20/20` chu kỳ Recent Apps -> Resume** trực tiếp trên tablet `SM-X510` thật).
  - **`UX-01` & `Diagnostics`**: Chuyển sang Segmented Control tiếng Việt duy nhất `[ Chỉ xem ] [ Cảm ứng trực tiếp ] [ Bàn di chuột ]` trên Windows Host và tích hợp bộ đếm chẩn đoán cảm ứng cục bộ tùy chọn (mặc định `OFF`).

---

## 2. Trạng thái Nghiệm thu & Hạng mục Chờ Kiểm chứng Tiếp theo

- **Nghiệm thu Trải nghiệm Ngón tay Thực tế của Người dùng cho Task 06A (`v0.6.1`)**: **`PENDING USER VERIFICATION`** — Cả hai ứng dụng Windows Host `v0.6.1` và Android Client `v0.6.1` (trên Samsung Galaxy Tab S9 FE) đã được cài đặt, mở sẵn và kết nối USB ở trạng thái chờ an toàn (**Chỉ xem** mặc định, **chưa tự động chụp màn hình làm việc**) để người dùng trực tiếp nghiệm thu cảm giác vuốt TikTok, chạm 3 ngón mở menu ẩn và nhấn Home quay lại.
- **Environment B (Primary Target / Home — Intel Core i5-12400F + NVIDIA GeForce RTX 4060 + DisplayPort Dummy Plug + Samsung Galaxy Tab A9 USB 2.0)**: **`NOT YET VERIFIED / PENDING HOME TEST`**.
- **Tối ưu `GPU Zero-Readback` (`ID3D11VideoProcessor` chia sẻ trực tiếp với Async Hardware MFT)**: **`PENDING FIX`** (đang tắt an toàn qua feature flag `EnableExperimentalGpuZeroReadback = false`).
- **Đo Độ trễ Kính-tới-Kính Tuyệt đối (End-to-End Glass-to-Glass Camera Test)**: **`NOT MEASURED`**.
- **Level 5 (Extend Display bằng DisplayPort Dummy Plug trên PC RTX 4060 + Galaxy Tab A9 ở nhà)**: **`PENDING HOME TEST`** theo [docs/HOME_PC_SETUP.md](HOME_PC_SETUP.md).
