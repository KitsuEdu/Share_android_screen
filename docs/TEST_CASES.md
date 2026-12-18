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
| **TC-14** | Level 3 & Level 4 Nghiệm thu Trực tiếp Màn hình Chính & Màn hình Phụ Vật lý | Người dùng trực tiếp kiểm chứng truyền màn hình chính Windows (Level 3) và màn hình phụ vật lý (Level 4) kèm con trỏ chuột sang Galaxy Tab S9 FE qua USB. | Cả Level 1, 2, 3, 4 đều hoạt động tốt và đã được người dùng xác nhận nghiệm thu. | **PASS** |
| **TC-15** | Phát hiện trạng thái khi chưa cài Virtual Display Driver & chặn Named Pipe | Chạy `VirtualDisplayProvider.InspectDriverStatus()` và `EnableVirtualDisplay(dryRun: true)` trên máy chưa cài `MttVDD`. | Báo trung thực `IsDriverInstalled = false`, `IsControlPipeReachable = false`, chặn kích hoạt với mã `DRIVER_NOT_INSTALLED`, không giả lập thành công. | **PASS** |
| **TC-16** | Xác minh toàn vẹn gói `26.12.3` thực tế & cổng chặn chưa phê duyệt (`REVIEW_REQUIRED`) | Chạy `verify-vdd-package.ps1` và `VddPackageVerifier` trên gói `VirtualDisplayDriver-x64.Driver.Only.zip` thực tế khi `installationApproved = false`. | Khớp SHA-256 `9238068c...`, `DriverVer = 26.12.3.103`, chữ ký `SignPath Foundation` Valid, `MttVDD.cat` khớp PE SHA-256 của `MttVDD.dll` & `MttVDD.inf`, trả về đúng `REVIEW_REQUIRED` (không cho cài tự động). | **PASS** |
| **TC-17** | Phát hiện thiếu gói (`PACKAGE_MISSING`), sai tên (`VERSION_MISMATCH`) & sai băm (`HASH_MISMATCH`) | Kiểm thử cả script PowerShell và xUnit với đường dẫn không tồn tại, gói khác tên phiên bản và tệp ZIP dữ liệu thử nghiệm sai hash. | Bắt chính xác 100% các mã lỗi `PACKAGE_MISSING` (Exit 2), `VERSION_MISMATCH` (Exit 3) và `HASH_MISMATCH` (Exit 4). | **PASS** |
| **TC-18** | Lưu Snapshot 2 màn hình vật lý, chặn snapshot chéo máy & khôi phục ở chế độ Dry Run | Chạy `DisplayTopologySnapshotService` và `recover-display.ps1` trên cấu hình 2 màn hình vật lý thực tế + dữ liệu mô phỏng màn hình ảo mồ côi + snapshot giả lập khác `MachineFingerprint`. | Chụp đúng 2 màn hình vật lý (`DISPLAY2` Primary `1920x1080`, `DISPLAY1` Secondary `1920x1200`), phát hiện màn ảo mồ côi ở chế độ Dry Run không sửa hệ thống, từ chối 100% snapshot khác máy và bảo vệ cứng không cho đổi độ phân giải màn hình vật lý. | **PASS** |
| **TC-19** | Hồi quy Level 1–4 sau khi bổ sung Level 5 Preparation | Chạy toàn bộ `18/18` bài kiểm thử xUnit (`DisplayCatalog`, `BilinearScaler` `720p..1080p`, `MediaFoundationEncoder`, `LoopbackStreamingCoordinator`). | `18/18` bài test PASS trong `7.5s`; `Màn hình chính Windows (Level 3)` vẫn là nguồn mặc định và không bị ảnh hưởng. | **PASS** |
| **TC-20** | Kích hoạt thực tế màn hình mở rộng thứ 3 (Level 5) trên PC ở nhà (`RTX 4060 + Tab A9`) | Chuyển gói offline đã xác minh hoặc cắm HDMI/DP Dummy Plug trên PC RTX 4060 ở nhà và truyền màn hình thứ 3 `1340x800@60Hz` qua USB 2.0 sang Galaxy Tab A9. | Không cài driver trên máy công ty; chờ thực hiện trên phần cứng ở nhà theo `docs/HOME_PC_SETUP.md`. | **PENDING HOME TEST** |

---

## 3. Kiểm thử Tối ưu Độ trễ Thấp, Điều nhịp 60 FPS & Con trỏ Chuột Độc lập (Task 05A — `v0.5.0`)

| Mã TC | Tên kịch bản | Các bước thực hiện | Kết quả thực tế | Trạng thái |
|---|---|---|---|---|
| **TC-21** | Kênh ưu tiên Independent Cursor (`CURSOR_STATE` / `CURSOR_SHAPE`) gộp tọa độ cũ & giải mã BGRA->ARGB | Chạy xUnit `PriorityCursorChannel_CoalescesStalePositions_AndDeliversBinaryCursorShapeAndState` và JUnit `cursorState_and_cursorShape_binaryPackets_parseBgraToArgbCorrectly`. | Gộp chính xác 10 tọa độ liên tiếp về gói mới nhất (`seq = 10`, `49 bytes`), bảo toàn pixel `0xFF332211` và hotspot (`20/20` xUnit PASS + Kotlin JUnit PASS). | **PASS** |
| **TC-22** | Benchmark trực tiếp qua USB `1920x1080 -> 1340x800 @ 60 FPS` (GPU Zero-Readback + Independent Cursor) | Phát luồng D3D11 GPU tổng hợp `1080p` qua `ID3D11VideoProcessor` -> `AMDh264Encoder` -> USB `127.0.0.1:38451` -> Samsung Galaxy Tab S9 FE (`c2.exynos.h264.decoder`). | Tăng từ `31.1 FPS` (Baseline) lên **`60.5 FPS` Host / `59.8 FPS` Android Presented** (`Capture = 0.08 ms`, `GPU Scale+CSC = 0.15 ms`, `Encode = 6.99 ms`, `Interval P50 = 16.64 ms / P95 = 18.72 ms`, `Cursor = 166.4 Hz`, `CPU = 0.9%`, `RAM = 80.4 MB`). | **PASS** |
| **TC-23** | Benchmark trực tiếp qua USB `1920x1080 -> 1920x1080 @ 60 FPS` (Full HD GPU Zero-Readback) | Phát luồng `1080p` Full HD 60 FPS trực tiếp qua USB sang Tab S9 FE. | Tăng từ `31.2 FPS` lên **`60.4 FPS` Host / `60.0 – 60.3 FPS` Android Steady-State** (`Capture = 0.08 ms`, `GPU CSC = 0.12 ms`, `Encode = 7.39 ms`, `P95 = 18.47 ms`, `CPU = 0.7%`, `RAM = 85.2 MB`). | **PASS** |
| **TC-24** | Chế độ `Adaptive FPS` khi Desktop Đứng yên + Con trỏ Độc lập 165 Hz | Chạy 2s chuyển động 60 FPS rồi chuyển sang 4s desktop tĩnh trong khi con trỏ tiếp tục di chuyển. | Khi chuyển động đạt **`60.5 FPS`**; khi desktop tĩnh luồng video hạ ngay về `0–2 FPS` (`0.98 Mbps`, `CPU 0.0–0.4%`) nhưng kênh con trỏ vẫn chạy mượt **`166.0 Hz`**, không kẹt hình. | **PASS** |
| **TC-25** | Kiểm thử nhánh dự phòng `CPU Fallback` (`BgraToNv12Converter` Bilinear + `Fixed 60 FPS`) | Chạy `SyntheticTestPatternCapture (1920x1080)` không dùng GPU Texture ở `1340x800 @ 60 FPS` sang Tab S9 FE. | Đạt **`60.5 FPS` Host / `60.1 FPS` Android Presented** (`Capture = 2.82 ms`, `CPU Bilinear = 1.73 ms`, `Encode = 6.09 ms`, `P95 = 18.49 ms`). | **PASS** |
| **TC-26** | Nghiệm thu cảm nhận kéo thả cửa sổ & di chuyển con trỏ chuột thực tế trên Desktop Level 3/4 | Người dùng trực tiếp bấm **Bắt đầu phát hình** trên `WiredScreen.App.exe` và kéo cửa sổ Chrome/Figma + rê chuột trên màn hình chính Windows. | Hai ứng dụng đã kết nối sẵn sàng ở cấu hình `Level 3 + Auto Fit + 60 FPS + Cursor Auto + Adaptive FPS` chờ người dùng trực tiếp nghiệm thu. | **PENDING USER VERIFICATION** |
