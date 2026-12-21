# Nhật ký Quyết định Kiến trúc Kỹ thuật (DECISIONS / ADR)

## Task 14E.1 · 1.1.0-alpha.7

- Trình ghi và sao lưu XML chạy theo quyền tài khoản hiện tại. Helper chỉ nâng quyền để restart đúng MttVDD đã kiểm tra catalog và PnP.

## Task 14E — Giới hạn đề xuất và phê duyệt gói driver

- Chỉ dùng cặp kích thước/FPS cùng được một decoder phần cứng công bố. Android cũ thiếu dữ liệu mới vẫn giữ đường cấu hình hiện tại.
- VDD Alpha 6 chẩn đoán chỉ đọc. Phê duyệt phân phối, cài đặt và phục hồi qua quản trị là điều kiện của giao dịch driver mới.

## Task 14D.2 — 1.1.0-alpha.5

- Áp dụng candidate XML ngoài repo bằng giao dịch có backup và xác nhận hậu kiểm. Chỉ restart instance PnP đã xác minh. Giữ nguyên pipeline trong khi đo từng giai đoạn. Xem [kết quả Task 14D.2](VIRTUAL_DISPLAY_ALPHA5_TESTS.md).

## Task 14D.1 — 1.1.0-alpha.4

- Auto giữ độ chi tiết khi chọn mode tương thích. XML gốc được sao lưu; dự thảo chưa áp dụng vì thiếu đường reload và rollback đã phê duyệt. Xem [kết quả Task 14D.1](VIRTUAL_DISPLAY_ALPHA4_TESTS.md).

## Task 14D — 1.1.0-alpha.3

- Alpha lấy kích thước nguồn DXGI cho thẻ chất lượng và xác minh mode màn hình ảo công bố bằng CCD. Live: Tab S9 FE nhận 1152×720 @ 60 Hz từ target ảo, dừng về inactive. Xem [kết quả và giới hạn](VIRTUAL_DISPLAY_ALPHA3_TESTS.md).

## Task 14C.1 — Phân biệt tùy chọn quản lý với quyền runtime

Lưu phương thức, Auto Manage, stop policy, mode ưu tiên và thông số quan sát gần nhất trong settings experimental. Khôi phục tùy chọn khi mở lại, rồi xét binding, xung đột và proof CCD trước khi bật quản lý thực tế. Lần đầu xác nhận quản lý mặc định đề xuất tắt target khi dừng, giữ nguyên policy nếu người dùng đã chọn.

## Task 14C — Một target MttVDD được cấp riêng bằng CCD

Bản alpha dùng binding PnP/CCD chính xác và kiểm chứng vòng đời live trước khi bật quản lý. Apply tạm thời giữ nguyên các active path khác. Marker checksum chứa baseline và trạng thái dự kiến để từ chối hoàn tác nếu topology đổi bên ngoài hoặc máy đã reboot. Dùng lại timer USB, capture, encoder và input hiện có. Hồ sơ và build được tách khỏi RC2.

## Đề xuất Task 14C — Vòng đời đường hiển thị cho một màn hình đã được cấp riêng

Dùng MttVDD `25.7.23` đã có làm mốc kiểm chứng CCD. Nếu được phê duyệt thử thay đổi topology, chỉ quản lý đường hiển thị mà người dùng cấp riêng cho WiredScreen. Xác minh danh tính target, dùng `SDC_VALIDATE` trước khi áp dụng tạm thời, kiểm tra các đường vật lý và hoàn tác phần thay đổi thuộc phiên. Khi target biến mất, quyền truy cập bị từ chối hoặc mode chưa có, báo trạng thái và dừng thao tác. Chưa phê duyệt thay driver, dùng kênh điều khiển của driver hoặc phân phối gói.

## Build cục bộ `v1.0.0-rc2`

Build lại Windows Release vào thư mục `bin/Release/net8.0-windows` của ứng dụng để cập nhật đúng tệp người dùng đang mở. Truyền `SourceRevisionId` để có thể đối chiếu phiên bản EXE với commit nguồn. Dùng cấu hình Debug cho bước kiểm tra Android cục bộ.

## ADR-001: Sử dụng ADB Reverse TCP Loopback (`127.0.0.1`) làm kênh USB giai đoạn đầu
- **Quyết định**: Sử dụng `TcpListener(IPAddress.Loopback, 38451)` trên Windows kết hợp `adb -s <serial> reverse tcp:38451 tcp:38451`.
- **Lý do**: Hoạt động 100% offline qua cáp USB, không chạm mạng LAN/Firewall công ty, không cần cài USB filter driver và đạt thông lượng thực tế `~150 Mbps` (dư gấp ~10 lần luồng H.264 `15 Mbps`).

---

## ADR-002: Phát hiện và Kiểm thử Thực tế Hardware Encoder qua DXGI + Media Foundation + `NativeLibrary.TryLoad`
- **Quyết định**: Luôn dùng `NativeLibrary.TryLoad` cho DLL hãng GPU và chạy smoke test khung NV12 thực tế để chọn encoder vượt qua bước xuất gói H.264 (`AMDh264Encoder` trên AMD, `NVENC` trên NVIDIA), lọc bỏ các MFT chưa sẵn sàng như `Microsoft AVC DX12 Encoder` (`0x80041000`).

---

## ADR-003: Chọn .NET 8.0 LTS (WPF) cho Windows và Kotlin + Jetpack Compose + `SurfaceView` cho Android
- **Quyết định**: Kết hợp `.NET 8.0 LTS` (WPF MVVM) ở phía Host với `Kotlin 2.0 + Compose + SurfaceView` ở phía Android để vừa giữ mức tiêu thụ RAM thấp vừa xuất hình trực tiếp từ phần cứng `MediaCodec` ra Hardware Composer.

---

## ADR-004: Khóa Lưu lượng Android về Loopback bằng `network_security_config.xml`
- **Quyết định**: Cấm toàn bộ cleartext traffic ra mạng ngoài, chỉ cho phép duy nhất `127.0.0.1` và `localhost`.

---

## ADR-005: Chọn `VirtualDrivers/Virtual-Display-Driver` (MttVDD — MIT, IddCx UMDF2) với Chính sách Version Pinning Nghiêm ngặt
- **Quyết định**: Khóa cố định phiên bản `26.12.3` (full commit `baae153a41ab5f2fae47a29268456116ecc12599`, gói `VirtualDisplayDriver-x64.Driver.Only.zip`, SHA-256 `9238068c6288e05445381e7bfb111d71e1a554d44f5f9293d5156d181c83c066`) trong `VERSION.lock.json` với `"installationApproved": false` mặc định; từ chối cài trên máy công ty (`REJECTED`) và chỉ cho phép cài thủ công có điều kiện trên máy cá nhân ở nhà (`APPROVE WITH CONDITIONS`).

---

## ADR-006: Loại bỏ Khung hình Trước Khi Mã hóa (Pre-Encode Frame Drop) để Bảo toàn Chuỗi Tham chiếu H.264
- **Quyết định**: Giới hạn hàng đợi truyền USB xuống tối đa 3 khung (`BoundedChannel(3)`) và kiểm tra ngưỡng `PendingVideoQueueDepth >= 2` **trước khi đưa khung hình BGRA mới vào bộ mã hóa H.264**.
- **Lý do**: Trong H.264 Low-Latency (IPPP..., không dùng B-frame), mỗi P-frame đều tham chiếu tới khung đã mã hóa liền trước. Nếu mã hóa xong rồi mới vứt bỏ một P-frame trong hàng đợi mạng, toàn bộ các P-frame sau đó sẽ giải mã sai gây vỡ hình cho tới kỳ IDR tiếp theo. Việc chặn ngay trước cửa encoder giúp chuỗi tham chiếu H.264 liền mạch 100% đồng thời ngăn chặn triệt để hiện tượng dồn ứ độ trễ trên USB 2.0.

---

## ADR-007: Vô hiệu hóa Kênh Điều khiển Named Pipe `MTTVirtualDisplayPipe` & Bắt buộc Display Topology Snapshot
- **Quyết định**: Gỡ bỏ hoàn toàn việc gửi lệnh qua `\\.\pipe\MTTVirtualDisplayPipe` khỏi `VirtualDisplayProvider`, đồng thời xây dựng `DisplayTopologySnapshotService` + `scripts/recovery/recover-display.ps1` (mặc định Dry Run, khóa `machineFingerprintSha256`).
- **Lý do**: Kiểm toán trực tiếp `MttVDD/Driver.cpp:2399` ở bản `26.12.3` cho thấy Named Pipe được tạo với SDDL `D:(A;;GA;;;WD)` (cho phép mọi tiến trình `Everyone` gọi lệnh đổi cấu hình/reload driver không kiểm tra quyền Admin), và bản `26.12.3` chưa tích hợp bản vá watchdog `e0fc5ef` (Issue `#531`). Việc dùng cấu hình XML tĩnh tối giản kết hợp Windows CCD API + Snapshot khôi phục theo máy giúp triệt tiêu bề mặt tấn công IPC và bảo vệ tuyệt đối 2 màn hình vật lý.

---

## ADR-008: Đường ống GPU-Resident Zero-Readback (`D3D11 VideoProcessor -> IMFDXGIDeviceManager`) & Điều nhịp Chống Windows 11 Background Timer Throttling
- **Quyết định**:
  1. Giữ toàn bộ khung hình desktop trong VRAM (`4-slot D3D11 BGRA Ring -> ID3D11VideoProcessor Fit-Center Scaling + BGRA->NV12 -> 3-slot Macroblock-Aligned NV12 Ring -> MFCreateDXGISurfaceBuffer -> Hardware H.264 MFT`), đồng thời giữ nguyên nhánh `BgraToNv12Converter` (CPU Bilinear + `ArrayPool<byte>`) làm phương án dự phòng tự động cho Window Capture / Software Encoder.
  2. Tách rời 3 luồng chuyên biệt (`Cursor 165 Hz`, `Capture VSync -> 1-slot Atomic Latest-Frame-Wins`, `Dedicated MTA + MMCSS Encode Worker`), điều nhịp theo đồng hồ đơn điệu bằng `CreateWaitableTimerExW(CREATE_WAITABLE_TIMER_HIGH_RESOLUTION)` và tắt `PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION` cho tiến trình Host (tuyệt đối không dùng Realtime Process Priority).
- **Lý do**: Loại bỏ hoàn toàn bước copy `8.3 MB/frame` qua PCIe/CPU RAM (giảm `Capture + Scale/CSC` từ **`4.95 ms` xuống `0.23 ms`**, giảm CPU Host xuống **`0.9%`**) và khắc phục triệt để cơ chế gộp xung nhịp 15.6 ms của Windows 11 khi người dùng thao tác trên cửa sổ ứng dụng khác, giữ tốc độ truyền ổn định ở **`60.5 FPS` (`P50 = 16.64 ms`)** trên cả GPU AMD AMF lẫn kiến trúc Media Foundation của NVIDIA NVENC.

---

## ADR-009: Kênh Truyền Con trỏ Chuột Độc lập Độ trễ Cực Thấp (`CURSOR_STATE` / `CURSOR_SHAPE` Coalescing Channel)
- **Quyết định**: Tách con trỏ chuột phần cứng khỏi khung hình H.264 ở chế độ mặc định `Auto` / `Independent`, truyền qua hai gói nhị phân chuyên biệt `CURSOR_STATE (19)` (`49 bytes` cả header, có cơ chế ghi đè nguyên tử chỉ giữ tọa độ mới nhất — *Latest-Position-Wins Coalescing*) và `CURSOR_SHAPE (20)` (chỉ gửi khi hình dạng con trỏ thay đổi), vẽ trực tiếp bằng `CursorOverlayView` (Hardware Canvas) trên Android và hỗ trợ fallback `Embedded` khi có software cursor.
- **Lý do**: Khi rê chuột, mắt người cực kỳ nhạy với độ trễ `35–55 ms` của chuỗi nén/giải mã video H.264. Việc truyền tọa độ chuột độc lập ở tần số **`~166 Hz`** vượt trước hàng đợi video giúp con trỏ trên tablet phản hồi tức thì theo tay, đồng thời cho phép chế độ **Adaptive FPS** hạ luồng video xuống `0–2 FPS` (`0.0–0.4% CPU`) khi desktop đứng yên mà chuột vẫn di chuyển mượt 166 Hz.

---

## ADR-010: Chốt Sử dụng DisplayPort Dummy Plug làm Phương án Chính Tạo Màn hình Mở rộng Thứ Ba (Ngừng Phát triển Driver Bên Thứ Ba)
- **Quyết định**: Chuyển phương án chính thức tạo màn hình thứ 3 độc lập tại nhà sang **DisplayPort / HDMI Dummy Plug** cắm trực tiếp vào GPU RTX 4060; ngừng phát triển và không cài đặt `MttVDD` hay bất kỳ Virtual Display Driver bên thứ ba nào.
- **Lý do**: Dummy Plug được phần cứng GPU và Windows 11 nhận diện 100% như một màn hình vật lý chuẩn (`ExistingDisplayProvider`), hoạt động mượt mà với toàn bộ pipeline DXGI Desktop Duplication, Hardware H.264, Independent Cursor và Native Touch Injection mà không tốn công bảo trì driver kernel/UMDF ngoài, không phát sinh rủi ro watchdog hay kênh IPC Named Pipe.

---

## ADR-011: Sử dụng Windows Native Touch Injection (`InitializeTouchInjection` / `InjectTouchInput`) cho Direct Touch & Cổng Quyền Điều khiển Mặc định Khóa (`View Only`)
- **Quyết định**:
  1. Chế độ **Direct Touch** sử dụng API cảm ứng nguyên bản `InitializeTouchInjection(10, TOUCH_FEEDBACK_INDIRECT)` + `InjectTouchInput` (`PT_TOUCH`) truyền qua giao thức nhị phân `TOUCH_FRAME (25)` có gộp `MOVE` (`Coalescing`), không dùng JSON và không gọi `SetCursorPos`.
  2. Chế độ **Trackpad** sử dụng Win32 `SendInput` (`INPUT_MOUSE` 64-bit union chuẩn) với độ mịn sub-pixel `1/256` và kẹp cứng con trỏ trong biên hình chữ nhật của màn hình đang phát.
  3. Mặc định mọi phiên mới đều ở chế độ **`Chỉ xem (View Only)`** và **tắt quyền điều khiển trên Windows Host** (`IsHostInputAllowed = false`), chỉ mở khi người dùng chủ động tích *"Cho phép điều khiển từ tablet"*.
- **Lý do**: Tiêm `PT_TOUCH` nguyên bản cho phép hỗ trợ trọn vẹn đa điểm 10 ngón (cuộn quán tính, pinch-to-zoom), áp lực bút S Pen và giữ con trỏ chuột vật lý tự nhiên hơn nhiều so với giả lập chuột, đồng thời không cần quyền Administrator và đảm bảo an toàn tuyệt đối khi mở ứng dụng trên máy làm việc.

---

## ADR-012: Kiến trúc Độ nét Hình ảnh 1:1 (`Native Tablet`, 2-Pass Luma Clamped Bicubic, H.264 High Profile BT.709 & Exact-Pixel `SurfaceView`)
- **Quyết định**:
  1. Gỡ bỏ giới hạn ngầm `1920x1200` của `Auto Fit`; bổ sung chế độ mặc định **`Native Tablet`** (khớp động độ phân giải pixel vật lý của tablet, không bao giờ upscale vô ích trước encoder khi nguồn nhỏ hơn màn hình tablet) và **`Original Source 1:1`**.
  2. Trong `BgraToNv12Converter`, bypass hoàn toàn spatial filter khi `src == dst` (`1:1`), và sử dụng bộ lọc **2-Pass Separable 1-Byte Luma Clamped Catmull-Rom Bicubic** (kết hợp `AreaBox` khi thu nhỏ sâu `<= 0.52x`) cùng ma trận **BT.709 Studio Range (`16..235`)** đồng bộ metadata hai đầu Windows/Android.
  3. Nâng encoder lên **H.264 High Profile (`100`)**, bổ sung **2 khung P-frame làm nét hậu chuyển động (`Post-Motion Quality Settling`)** trong `Adaptive FPS`, và đo `SurfaceView` trên Android bằng số nguyên pixel vật lý (`ExactPixelAspectFrameLayout`) thay vì `Dp` số thực.
- **Lý do**: Triệt tiêu hiện tượng co giãn kép (`2560x1600 -> 1920x1200 -> 2304x1440`) và sai số làm tròn `1 px` của Compose `Dp` từng kích hoạt bộ lọc Bilinear toàn màn hình trên tablet, đồng thời giữ thời gian xử lý CPU `2560x1600 -> 2304x1440` chỉ ở `~6.5–7.4 ms/frame` (đạt trọn `60.8 FPS` thực tế qua USB, không tạo quầng trắng halo quanh chữ và giữ `EnableExperimentalGpuZeroReadback = false` ổn định tuyệt đối).

## Kiểm tra khởi chạy sau c0ec727

Giữ bản Android đã cài để bảo toàn dữ liệu vì APK Debug khác chữ ký và APK Release chưa ký.
