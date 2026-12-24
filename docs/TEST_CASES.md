# Kịch bản và Kết quả Kiểm thử Thực tế (TEST_CASES)

## Task 17 — Virtual Display Lifecycle & Emergency Recovery

| Hạng mục | Trạng thái | Chi tiết |
|---|---|---|
| Kiểm tra PnP, CCD (`QDC_ALL_PATHS` / `QDC_ONLY_ACTIVE_PATHS`), WMI EDID, `vdd_settings.xml`, startup/process/service | **LIVE PASS** | 2 physical active (`LG IPS FULLHD`, `Mi Monitor`), 2 inactive available (`UGREEN`, `VDD by MTT` `<count>1</count>`), 3 non-present cũ, 0 TwinDesk |
| Sao lưu XML/SHA256/settings/bindings/snapshot | **LIVE PASS** | Lưu tại `.local/backups/task17-pre/` |
| Build Debug & Release (`WiredScreen.sln`) | **AUTOMATED PASS** | `0 Warning, 0 Error` |
| Full regression xUnit (`--blame-hang-timeout 30s -v normal`) | **AUTOMATED PASS** | `157/157 PASS` (`10.60s`), gồm `Task17VirtualDisplayLifecycleTests` (atomic journal, tamper checksum, PID reuse, pre-reboot power-loss simulation, 10-cycle journal transitions, UI state labels & priority) |
| Smoke test `WiredScreen.App.exe --recover-only` (không có journal) | **LIVE PASS** | Exit code `0`, không để lại tiến trình chạy nền |
| End Task sống + watchdog `--watch-virtual-session` trên bản Release mới | **NOT TESTED** | Chưa triển khai đè bản đang cài `%LOCALAPPDATA%\Programs\WiredScreen` (`1.0.0-rc2`) |
| 10 chu kỳ Start/Stop & 5 lần mở lại UI trực tiếp với tablet thật | **NOT TESTED** | Chờ người dùng cài/mở bản Release mới và nghiệm thu thực tế |
| Chuyển Virtual Display → Mirror / UGREEN trên bản mới | **NOT TESTED** | Giữ nguyên logic đã có; chưa chạy lại live với bản Release mới |
| Kiểm chứng `--recover-displays` bằng thao tác UI trực tiếp | **NOT TESTED** | Build sạch; chưa mở cửa sổ kiểm tra thủ công trong phiên này |
| Nghiệm thu Galaxy Tab A9 (USB 2.0) | **BLOCKED** | Không có thiết bị Tab A9 kết nối trên máy hiện tại |

## Task 14E.1 · 1.1.0-alpha.7

- Xem [ma trận T01–T18](TASK_14E1_VALIDATION.md) và kết quả kiểm tra rollback cô lập.

## Task 14E — 1.1.0-alpha.6

- Xem [ma trận T01–T30](TASK_14E_VALIDATION.md). Kiểm tra driver, CCD và tablet qua ADB trên PC nhà. Đường cài driver và triển khai APK mới lên tablet còn BLOCKED.

## Task 14D.2 — 1.1.0-alpha.5

- LIVE PASS cho PnP/CCD, binding, topology vật lý và native 1:1. Windows 137/137, Android 6/6, không skip. Xem [kết quả Task 14D.2](VIRTUAL_DISPLAY_ALPHA5_TESTS.md).

## Task 14D.1 — 1.1.0-alpha.4

- Auto giữ độ chi tiết khi chọn mode tương thích. XML gốc được sao lưu; dự thảo chưa áp dụng vì thiếu đường reload và rollback đã phê duyệt. Xem [kết quả Task 14D.1](VIRTUAL_DISPLAY_ALPHA4_TESTS.md).

## Task 14D — 1.1.0-alpha.3

- Alpha lấy kích thước nguồn DXGI cho thẻ chất lượng và xác minh mode màn hình ảo công bố bằng CCD. Live: Tab S9 FE nhận 1152×720 @ 60 Hz từ target ảo, dừng về inactive. Xem [kết quả và giới hạn](VIRTUAL_DISPLAY_ALPHA3_TESTS.md).

## Task 14C.1 — Discovery và lifecycle qua UI alpha.2

Năm lượt Start/Stop và năm lần mở lại khi target inactive đều đạt. Đã kiểm tra One-click từ inactive, Dừng trong khay, thoát khi phát và mode ưu tiên 60 Hz. Xem [chi tiết T01–T20](VIRTUAL_DISPLAY_ALPHA2_TESTS.md).

## Task 14C — CCD và vòng đời alpha

Windows Release 133/133, Android Debug 6/6. Live CCD, DXGI, trình chiếu USB và Direct Touch đã được xác minh trên AMD/S9 FE. Các kịch bản chưa nghiệm thu phần cứng nằm trong [ma trận Task 14C](VIRTUAL_DISPLAY_TESTS.md).

## Task 14B — TwinDesk Quit và phát độc lập

| Kiểm tra | Kết quả |
|---|---|
| Quit từ khay hệ thống | **PASS** — 12 tiến trình ứng dụng/helper xuống 0. MttVDD vẫn OK, màn hình ảo còn trong CCD và DXGI. |
| Phát bằng RC2 sau Quit | **PASS** — Phiên phát mới có xác nhận khung hình Android. Người dùng xác nhận cảm ứng và con trỏ. Qua 5 phút theo dõi không ghi nhận lỗi dừng phát. |
| Frame drops trong phiên | Host hiển thị `7.580` khung bỏ trước encode tích lũy ở mẫu cuối. Bộ đếm drop phía Android là `0` trong các mẫu UI. |
| Bật/tắt CCD và mode custom | **NOT TESTED** — Chỉ quan sát topology. Bốn mode mục tiêu không có trong danh sách mode hiện tại. |
| GPU Encode riêng | **NOT MEASURED** — Driver GPU công bố engine `Video Codec` chung. |

## Kiểm tra bản build cục bộ `v1.0.0-rc2` (`723612c`)

| Kiểm tra | Kết quả |
|---|---|
| Windows Release rebuild và metadata của EXE | **PASS** — 0 cảnh báo, 0 lỗi, `ProductVersion` khớp phiên bản và commit. |
| Windows xUnit Release | **PASS** — 129/129. |
| Android `assembleDebug` và `testDebugUnitTest` | **PASS** — APK `1.0.0-rc2` (`versionCode=13`), 6/6 kiểm thử đạt. |
| Khởi chạy Windows và trình chiếu USB với tablet | **NOT TESTED** — Phạm vi lần này là build cục bộ và kiểm thử tự động. |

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
| **TC-26** | Nghiệm thu cảm nhận kéo thả cửa sổ & di chuyển con trỏ chuột thực tế trên Desktop Level 3/4 (`v0.5.1-stable-baseline`) | Người dùng trực tiếp bấm **Bắt đầu phát hình** trên `WiredScreen.App.exe` (`v0.5.1`) và kéo cửa sổ + phát YouTube 4K trên màn hình Windows. | Người dùng trực tiếp nghiệm thu đạt độ mượt **~99% so với màn hình vật lý**, CPU đỉnh khi phát YouTube 4K chỉ ~`6.5%`, RAM Host ~`173.6 MB`, `0` crash. | **PASS (USER VERIFIED)** |

---

## 4. Kiểm thử Điều khiển Cảm ứng, S Pen, Bàn di chuột & Bảo mật Input (Task 06 — `v0.6.0`)

| Mã TC | Tên kịch bản | Các bước thực hiện | Kết quả thực tế | Trạng thái |
|---|---|---|---|---|
| **TC-27** | Toán học ánh xạ 3 không gian tọa độ (`CoordinateMapper`) trên 6 tổ hợp độ phân giải, tọa độ âm, DPI & black bars | Kiểm thử xUnit + JUnit trên `1920x1080`, `1920x1200`, `1340x800` (padding `1344x800`), `1280x800`, `1280x720`, tọa độ âm `(-1920, -1200)`, DPI `100%/125%/150%` ở 9 điểm (4 góc, tâm, 4 cạnh) và vùng black bars. | Sai số toán học trong vùng nội dung **`≤ 1 px`** ở toàn bộ 9 vị trí, khóa cứng trong biên màn hình đích (`0%` trỏ nhầm màn khác) và **từ chối 100%** điểm chạm bắt đầu trên dải viền đen Letterbox/Pillarbox. | **PASS** |
| **TC-28** | **TEST 03 — View Only & Host Permission Gate** | Mặc định mở phiên `v0.6.0` (chưa bật *"Cho phép điều khiển từ tablet"*), gửi gói `TOUCH_FRAME` nhắm vào nút trên `SyntheticTestWindow`. | `InputController` từ chối hoàn toàn (`DroppedOrRejectedEvents++`, `WM_POINTER = 0`, `ButtonClicks = 0`), không ảnh hưởng cửa sổ hay con trỏ Windows. | **PASS** |
| **TC-29** | **TEST 01 — Direct Touch (Native `InjectTouchInput`, Multi-touch 2 ngón & S Pen Stylus)** | Bật quyền điều khiển cho riêng `SyntheticTestWindow`, gửi chạm đơn vào nút, chạm `Stylus` (`pressure=720`) vào ô nhập liệu và thao tác 2 ngón đồng thời (`Pinch/Spread`). | Cửa sổ WPF nhận chuỗi sự kiện `Win32 WM_POINTER` thực tế (`Down=4, Update=4, Up=4`), nút bấm tăng bộ đếm `BUTTON CLICKED #1`, nhận đúng cờ `StylusDetectedInSession = true` và `ActiveTouchContacts` tăng lên `2` rồi về `0` sạch sẽ, không gọi `SetCursorPos`. | **PASS (Automated WPF) / PENDING USER VERIFICATION (Ngón tay & S Pen thật)** |
| **TC-30** | **TEST 02 & TEST 04 — Trackpad Mode (`SendInput`) & Kẹp Biên Đa Màn hình** | Chuyển sang chế độ `Trackpad`, gửi di chuyển tương đối sub-pixel `1/256` tới nút, gửi `Click`, gửi `Scroll (-240)`, sau đó gửi cú vuốt lớn `+5000 px`. | Con trỏ di chuyển khớp chính xác tới tâm nút `(740, 356)`, kích hoạt `BUTTON CLICKED #2`, nhận đúng `WHEEL = -240`, và khi vuốt lớn `+5000 px` con trỏ bị **kẹp chặt tại góc trong `(1119, 739)`** của vùng đích, không thoát sang màn hình khác. | **PASS (Automated WPF) / PENDING USER VERIFICATION (Cảm giác vuốt tay thật)** |
| **TC-31** | **TEST 05 — Chống kẹt chuột & cảm ứng khi đứt cáp USB đột ngột** | Giữ `MOUSE_BUTTON (Left, Down)` đang kéo thả rồi đóng đột ngột socket TCP (mô phỏng rút cáp USB) và kết nối lại. | Ngay khi socket đứt, `InputController` tự nhả nút chuột trái (`HeldMouseButtonsMask = 0`) và hủy toàn bộ contact (`ActiveTouchContacts = 0`); khi kết nối lại không phát lại thao tác cũ. | **PASS** |
| **TC-32** | **TEST 06 — Hồi quy Hiệu năng Video 60 FPS trên Samsung Galaxy Tab S9 FE (`v0.6.0`)** | Cài APK `v0.6.0` lên Galaxy Tab S9 FE (`SM-X510`), xác nhận đồng bộ `INPUT_CAPABILITIES (MaxTouchPoints=10, Stylus=True)` và phát luồng `1920x1080 -> 1340x800 @ 60 FPS` qua USB. | Host duy trì **`60.1 FPS`** (`Queue = 1`, `CPU = 13.1%`), Tablet giải mã & hiển thị **`60.1 FPS`** (`c2.exynos.h264.decoder`, `RAM = 151.1 MB`), `EnableExperimentalGpuZeroReadback = false` giữ nguyên, `0` crash. | **PASS** |

---

## 5. Kiểm thử Ổn định Cảm ứng, Vòng đời Resume & Toàn màn hình Sạch (Task 06A — `v0.6.1`)

| Mã TC | Tên kịch bản | Các bước thực hiện | Kết quả thực tế | Trạng thái |
|---|---|---|---|---|
| **TC-33** | **`BUG-01` — Menu ẩn chạm đồng thời 3 ngón tay (`SimultaneousThreeFingerDetector`) & Fullscreen sạch** | Kiểm thử JUnit `simultaneousThreeFingerDetector_triggersOnlyOnTrueSimultaneous3Fingers_andNeverInterferesWithSwipeOrPinch`: (1) vuốt nhanh 1 ngón, (2) pinch-zoom 2 ngón rồi chạm ngón thứ 3, (3) chạm đồng thời 3 ngón trong `45 ms`. | Vuốt 1 ngón và pinch-zoom 2 ngón đi qua với độ trễ `0 ms` và **không** mở nhầm menu; chạm đồng thời 3 ngón kích hoạt `TRIGGER_MENU_AND_CANCEL_CONTACTS` (gửi `TOUCH_CANCEL_ALL` hủy contact cũ) và nuốt phần còn lại của cử chỉ; khi đóng menu không còn bất kỳ overlay/nút nổi nào trên cây UI. | **PASS (JUnit) / PENDING USER VERIFICATION (Chạm 3 ngón tay thực tế)** |
| **TC-34** | **`BUG-02` — 100 lượt vuốt liên tiếp có kiểm soát (nhanh/ngắn, chậm/dài, đổi hướng lên/xuống)** | Chạy xUnit `Controlled100ConsecutiveSwipes_PreserveStrictOrdering_ZeroDroppedCriticalEvents_AndZeroResidualContacts` và JUnit `touchInputSender_preservesStrictDownMovesUpOrdering_across100Swipes_andBoundsCongestedMoves`. | Hoàn thành **100/100 lượt vuốt** với đúng `100 DOWN`, đầy đủ chuỗi `MOVE` trung gian đơn điệu và `100 UP`; `DroppedCriticalEvents = 0`, `ActiveContactCount = 0`, chặn đứng 100% gói `MOVE` trễ đến sau `UP`. | **PASS (Automated 100 Swipes) / PENDING USER VERIFICATION (Vuốt TikTok thực tế)** |
| **TC-35** | **`BUG-03` (P0) — 20 lần Home -> Resume & 20 lần Recent Apps -> Resume trên thiết bị thật `SM-X510`** | Phát luồng `1340x800 @ 60 FPS` sang Galaxy Tab S9 FE (`v0.6.1`) với chế độ `DirectTouch`, dùng ADB kích hoạt liên tiếp `20x KEYCODE_HOME -> Resume` và `20x KEYCODE_APP_SWITCH -> Resume`, cộng với kịch bản thu hồi quyền về *Chỉ xem* trên PC khi Android đang ở background. | Đạt **`20/20` chu kỳ Home** và **`20/20` chu kỳ Recent Apps** tự động kết nối lại, xác thực HMAC mới và đồng bộ lại `DISPLAY_GEOMETRY + INPUT_ENABLE` ngay lập tức (`ResumeRecoveryCount` tăng chuẩn xác, `ActiveTouchContacts = 0` khi vào background); khi PC thu hồi quyền lúc Android ở background, Android quay lại bị khóa chặt ở *Chỉ xem* và từ chối tự nâng quyền. | **PASS (Verified on Real SM-X510)** |
| **TC-36** | **10 lần Stop / Start Streaming liên tiếp kèm đổi độ phân giải (`1280x720` <-> `1340x800`) & Đo CPU/RAM** | Chạy 10 chu kỳ dừng/phát luồng liên tiếp trên thiết bị thật `SM-X510` ngay sau 40 chu kỳ chuyển ứng dụng. | Đạt **`10/10` chu kỳ PASS**, Host `61.1 FPS`, Android `59.1 FPS`, `CPU Host = 7.2%`, `RAM Host = 127.1 MB`, `RAM Android = 153.1 MB`, `0` crash, `0` rò rỉ tài nguyên. | **PASS (Verified on Real SM-X510)** |

---

## 6. Kiểm thử Task 06B — NVIDIA RTX 4060 + DisplayPort Dummy Plug + 3 Màn hình (`v0.6.2`)

| Mã TC | Tên kịch bản | Các bước thực hiện | Kết quả thực tế | Trạng thái |
|---|---|---|---|---|
| **TC-37** | **Regression Suite xUnit (`46/46`) & Android JUnit (`6/6`)** | Chạy toàn bộ `Task06BRegressionTests` (cờ `BuildPointerFlags`, khóa tọa độ `UP`, hoàn tác khi `InjectTouchInput` thất bại, đa điểm, tọa độ âm `DISPLAY1`, màn hình dưới primary `DISPLAY2`, mixed DPI `100%/125%/150%`, letterbox, `RecommendForDevice`, `WM_DISPLAYCHANGE`, và `HardwareEncoder_ForceKeyframeOnSubsequentFrame_AlwaysEmitsIdr` trên RTX 4060). | **`46/46` xUnit PASS**, **`6/6` Android JUnit PASS**, Windows Release build `0 Warning, 0 Error`, Android `assembleDebug` PASS. | **PASS** |
| **TC-38** | **10 chu kỳ Start/Stop Streaming trên Dummy Plug tĩnh (`\\.\DISPLAY2`, Adaptive FPS, không di chuyển chuột)** | Phát `DISPLAY2` (`(312,1080) 1280x800 @ 60Hz`, `NVIDIA H.264 Encoder MFT`) sang Galaxy Tab S9 FE (`SM-X510`) 10 lần liên tiếp mà không di chuyển chuột hay click. | **`10/10` PASS**: thời gian nhận xác nhận khung hình đầu tiên trung bình **`838.2 ms`** (chu kỳ 2–10 đạt `610–721 ms`), **`Android Drop = 0`** ở cả 10 chu kỳ. | **PASS (Verified on Real RTX 4060 + SM-X510)** |
| **TC-39** | **Home -> Resume trên Android khi đang phát Dummy Plug tĩnh** | Đang phát `DISPLAY2` sang `SM-X510`, gửi `KEYCODE_HOME`, chờ `1.2 s` rồi mở lại app. | Tự động kết nối lại, giải mã và hiển thị lại khung hình sau `1196.7 ms`, **`Android Drop = 0`**. | **PASS (Verified on Real RTX 4060 + SM-X510)** |
| **TC-40** | **Direct Touch trực tiếp trên cửa sổ test an toàn đặt tại Dummy Plug (`DISPLAY2`)** | Tạo cửa sổ test an toàn của dự án phủ đúng `DISPLAY2` (`(312,1080) 1280x800`), tiêm chạm 5 điểm (tâm + 4 góc kèm tọa độ `UP` lệch nhẹ) và 1 cú vuốt dọc 10 bước qua `TouchInjectionService`. | **`5/5` chạm PASS**, **`10/10` bước vuốt PASS**, **`0` lỗi `Win32=87`**, `ActiveContactCount = 0` sau khi kết thúc, không tác động 2 màn hình vật lý (`DISPLAY1`, `DISPLAY3`). | **PASS (Automated Safe Window) / PENDING USER VERIFICATION (Ngón tay thật, kéo thả cửa sổ, chuyển đổi Direct Touch <-> Trackpad)** |

---

## 7. Kiểm thử Task 06C — Kiểm toán Binary, Native Touch E2E, Chặn Khung Đen Pointer-Only & Tự động Kết nối USB (`v0.6.3`)

| Mã TC | Tên kịch bản | Các bước thực hiện | Kết quả thực tế | Trạng thái |
|---|---|---|---|---|
| **TC-41** | **Phase B & Phase A — Kiểm toán C++ `<windows.h>` vs C# Struct + 4 Bài Native Touch Độc lập (`TEST A1..A4`)** | Biên dịch chương trình C++ x64 in `sizeof`/`offsetof` của `POINTER_INFO` & `POINTER_TOUCH_INFO` đối chiếu C#; chạy cửa sổ độc lập đếm `WM_POINTERDOWN/UPDATE/UP` trên Màn hình chính (`A1` Tap, `A2` Swipe) và Dummy Plug `DISPLAY2` (`A3` Minimal Tap & Swipe, `A4` `TouchInjectionService`). | Khớp 100% từng byte cả 23 trường (`96B` / `144B`); `A1` (`Down=1, Up=1`), `A2` (`Down=1, Update=8, Up=1`), `A3` (`Down=2, Update=8, Up=2`), `A4` (`Down=1, Update=6, Up=1`), `Win32Error = 0` tuyệt đối. | **PASS** |
| **TC-42** | **End-to-End Android -> USB -> Windows Direct Touch Thực tế trên Dummy Plug (`DISPLAY2`)** | Bật `DirectTouch` + `Chẩn đoán cảm ứng` trên `v0.6.3`, phủ `SafeWindow` đúng biên `DISPLAY2` (`(312,1080) 1280x800`), phát chạm & vuốt thật từ màn hình tablet `SM-X510` qua cáp USB + thử thêm `Home -> Resume` rồi chạm lại. | **`Received = 44, Injected = 44, FailedNative = 0, LastWin32Err = 0, DroppedGate = 0, ActiveAfter = 0`**; `SafeWindow` trên `DISPLAY2` nhận đúng tâm `(952, 1480)` và vuốt `(952, 1276)`; sau `Home -> Resume` tự khôi phục trong `80 ms` và chạm tiếp thành công (`FailedNative = 0`). | **PASS (Verified E2E on Real Hardware) / PENDING USER VERIFICATION (Ngón tay thật & rút/cắm cáp vật lý)** |
| **TC-43** | **12 Chu kỳ Start/Stop Streaming A/B (10 Adaptive + 2 Fixed) trên Dummy Plug Tĩnh (`DISPLAY2`)** | Khởi chạy 10 chu kỳ `Adaptive FPS` và 2 chu kỳ `Fixed FPS` trên `DISPLAY2` tĩnh không di chuyển chuột, đo thời gian phản hồi khung hình render đầu tiên từ Android. | **`12/12` PASS**: `Adaptive FPS` trung bình **`544.3 ms`** (chu kỳ 2–10 đạt **`389.4 – 468.8 ms`**), **`Drop = 0`** ở toàn bộ 10 chu kỳ Adaptive; `Fixed FPS` đạt `382.0 – 440.6 ms`. | **PASS (Verified on Real RTX 4060 + SM-X510)** |
| **TC-44** | **Tự động Kết nối USB Chỉ Bằng Nút Windows (Không Chạm Bất kỳ Nút Nào Trên Android)** | Kiểm thử 3 kịch bản trên thiết bị thật `SM-X510`: (1) Mở Android trước 4s chờ rồi Windows bấm Kết nối; (2) Windows Ngắt kết nối rồi Kết nối lại; (3) Windows mở tunnel trước rồi mở Android. | Cả **3/3 kịch bản tự kết nối hoàn tất** mà không chạm nút trên Android: Kịch bản 1 = **`322 ms`**, Kịch bản 2 = **`264 ms`**, Kịch bản 3 = **`767 ms`**. | **PASS (Verified on Real SM-X510)** |

---

## 8. Kiểm thử Task 07 — Tối ưu Chất lượng Hình ảnh, Độ nét Văn bản & Benchmark Độ phân giải Cao (`v0.7.0`)

| Mã TC | Tên kịch bản | Các bước thực hiện | Kết quả thực tế | Trạng thái |
|---|---|---|---|---|
| **TC-45** | **Bypass 1:1, Ma trận BT.709 Studio Range, Chống Halo Bicubic/Lanczos/Area, Luma Sharpening & `StreamResolutionPlanner` (`62/62` xUnit)** | Chạy bộ kiểm thử `Task07ImageQualityTests` + toàn bộ regression suite xUnit & Android JUnit. | **`62/62` xUnit PASS** + Android JUnit PASS: Bàn cờ `1x1 px` giữ đúng `Y=16 / Y=235` không nhòe; Trắng `(255,255,255)` ra đúng `(Y=235, Cb=128, Cr=128)`; Clamped Bicubic/Lanczos `0` pixel vọt quá `[16..235]`; Luma Sharpen không khuếch đại nhiễu nền phẳng; `Native Tablet` bỏ trần `1920x1200` và không upscale vô ích khi nguồn `<` tablet. | **PASS** |
| **TC-46** | **Phase 09 Live E2E Hardware Benchmark Cấu hình A / B / C / D qua USB (`RTX 4060 -> SM-X510`)** | Đo trực tiếp 4 cấu hình chuẩn ở `60 FPS` qua cáp USB sang Galaxy Tab S9 FE (`2304x1440`) mà không tự thay đổi độ phân giải màn hình Windows: **A** (`1280x800@15M`), **B** (`1920x1200@20M`), **C** (`2304x1440@30M`), **D** (`2560x1600@35M`). | Tất cả đạt **`~60 FPS`** với H.264 **High Profile**: **A**: `59.7 FPS` (`High@L4.0`, `CSC=0.56ms, Enc=3.22ms`); **B**: `59.9 FPS` (`High@L5.0`, `CSC=1.16ms, Enc=7.57ms`); **C (`2304x1440` 1:1)**: **`60.0 FPS`** (`High@L5.1`, `DecCrop=2304x1440, Surf=2304x1440`, `CSC=1.93ms, Enc=8.69ms, Dec=16.80ms`); **D (`2560x1600`)**: **`60.9 FPS`** (`High@L5.1`, `CSC=1.81ms, Enc=11.44ms`). | **PASS (Verified on Real RTX 4060 + SM-X510)** |
| **TC-47** | **A/B Single-Variable Benchmark (`2560x1600 -> 2304x1440`: Bilinear vs Bicubic vs Lanczos vs Sharpen Low vs Bitrate)** | Giữ cố định mọi thông số và chỉ thay đổi từng biến một trên luồng `2560x1600 -> 2304x1440 @ 60 FPS` truyền thật sang `SM-X510`. | `BilinearFast`: `59.5 FPS` (`CSC=3.97ms`); **`BicubicCatmullRom` (Mặc định chọn)**: **`60.8 FPS`** (`CSC=7.39ms, Enc=7.96ms, Drop=1`); `Lanczos2`: `58.0 FPS`; `Bicubic + SharpLow`: `57.6 FPS` (`CSC=9.04ms`). Chứng minh `BicubicCatmullRom` (Sharpness `Off`) giữ trọn `60 FPS` với độ nét cạnh chữ tối ưu. | **PASS (Verified on Real RTX 4060 + SM-X510)** |
| **TC-48** | **Hồi quy First-Frame Tĩnh, Adaptive FPS & Tọa độ Cảm ứng Direct Touch Sau Khi Đổi Độ phân giải sang `2304x1440`** | (1) Phát Dummy Plug `DISPLAY2` (`1280x800`) ở `Adaptive FPS`; (2) Chuyển độ phân giải stream lên `2304x1440`, đặt cửa sổ an toàn `500x360` lên `DISPLAY2` tại `(552,1260..1052,1620)` và tiêm chạm tâm qua `CoordinateMapper` + `TouchInjectionService`. | (1) `FirstAck = 434.1 – 665.6 ms`, nghỉ tĩnh `1.9 FPS`, **`CPU = 0.3 – 0.5%`**, `Drop = 0`; (2) Ánh xạ trúng đích `(802, 1440)`, `Down=True(err=0), Up=True(err=0)`, cửa sổ nhận **`LocalPos = (250.0, 180.0)`** (sai số `0.0 px`). | **PASS (Automated E2E) / PENDING USER VERIFICATION (So sánh độ nét trực quan trên `2560x1600 @ 200%` / `2304x1440`)** |

---

## 9. Kiểm thử Task 08 — Smart Display & Dummy Plug Management (`v0.8.0`)

| Mã TC | Tên kịch bản | Các bước thực hiện | Kết quả thực tế | Trạng thái |
|---|---|---|---|---|
| **TC-49** | **Bộ 30 Kịch bản Unit Tests Mock `IDisplayConfigurationBackend` (`Task08SmartDisplayTests`)** | Chạy toàn bộ test suite `T01..T30` bao gồm 2 màn vật lý, Dummy active/inactive/unplugged, trùng EDID/path (`AMBIGUOUS`), đổi cổng GPU (`HIGH CONFIDENCE`), đổi Primary, mode fallback, tọa độ âm, `SDC_VALIDATE` fail, Apply fail, Rollback ok/fail, snapshot hỏng, external topology change, USB disconnect 15s grace & reconnect cancel, Start/Stop nhanh, crash marker PID/StartTime, profile switch 2 tablet cùng model. | Toàn bộ `91/91` xUnit tests PASS (`0` lỗi, `0` cảnh báo). | **UNIT TEST PASSED** |
| **TC-50** | **Read-Only Hardware Display Discovery & `SDC_VALIDATE` Dry Run trên PC RTX 4060** | Chạy công cụ chỉ đọc `AuditDisplay08` gọi `QueryDisplayConfig(QDC_ALL_PATHS)` + `DisplayConfigGetDeviceInfo` + `SetDisplayConfig(SDC_VALIDATE)` (tuyệt đối không gọi `SDC_APPLY`). | Phát hiện đúng 3 màn hình active (`Mi Monitor DISPLAY3` Primary `XMI-23C3` `1920x1080@60Hz`, `LG IPS FULLHD DISPLAY1` `GSM-5AB8` `1920x1080@59.94Hz` tại `(-1920,0)`, `UGREEN DISPLAY2` `UGR-C775` `1920x1200@60Hz` `114` modes tới `4096x2160@60Hz` tại `(0,1080)`); cả 2 lượt `SDC_VALIDATE` trả **`Passed=True, Win32=0`**; Snapshot SHA-256 `Valid=True`. | **DRY RUN PASSED** |
| **TC-51** | **Liên kết Dummy Plug, Apply/Restore thực tế & Crash Recovery trực tiếp** | Người dùng bấm **Liên kết màn hình** chọn Dummy Plug, chạy **Xem trước thay đổi**, chủ động bật **Quản lý tự động**, thử Start/Stop và rút/cắm USB thực tế. | Không tự thay đổi topology Windows trước khi người dùng xác nhận. | **PENDING USER VERIFICATION** |

## Kiểm tra khởi chạy sau c0ec727

Windows Debug đạt 136/137 hai lần, test ConvertDirect1To1_1920x1200 đạt khi chạy riêng. Android unit test đạt. APK mới trên tablet BLOCKED do chữ ký, streaming NOT TESTED vì chỉ kiểm tra mở ứng dụng.
