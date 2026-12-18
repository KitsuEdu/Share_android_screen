# Kiến trúc Hệ thống (ARCHITECTURE)

## 1. Sơ đồ Tổng quan Hệ thống (Phiên bản v0.5 — Low-Latency GPU Pipeline & Independent Cursor)

```mermaid
flowchart LR
    subgraph WinPC["Windows Host (.NET 8 / WPF v0.5)"]
        UI["WiredScreen.App (WPF MVVM + Cursor/Pacing Controls)"]
        Core["WiredScreen.Core (Framing v1, Cursor 19/20, ArrayPool, HMAC)"]
        Disp["WiredScreen.Display (Existing + Secured Virtual MttVDD + Pattern)"]
        Cap["WiredScreen.Capture (DXGI 4-Slot VRAM + 165Hz Cursor + Window)"]
        Enc["WiredScreen.Encoder (D3D11 VideoProcessor + Async HW MFT + Dedicated Coordinator)"]
        Trans["WiredScreen.Transport (Priority Coalescing Cursor + 2-Slot Video Loopback)"]
        UI --> Core
        UI --> Disp
        UI --> Cap
        UI --> Enc
        UI --> Trans
        Disp --> Core
        Cap --> Core
        Cap --> Disp
        Enc --> Core
        Trans --> Core
    end

    subgraph UsbLink["Kênh truyền Cáp USB (100% Offline)"]
        AdbTunnel["ADB Reverse Tunnel (tcp:38451 -> 127.0.0.1:38451)"]
    end

    subgraph AndroidTab["Android Client (Kotlin / Compose / MediaCodec v0.5)"]
        Act["MainActivity (Fullscreen SurfaceView + CursorOverlayView + 60Hz Mode)"]
        Diag["DeviceDiagnosticsCollector (MediaCodecList, Display, Battery)"]
        Client["UsbLoopbackClient (Direct Cursor Sink + Socket + Stats)"]
        Dec["H264SurfaceDecoder (Immediate 0L Render + OnFrameRenderedListener)"]
        Proto["WireProtocol (24B Header + Video 16B + Binary Cursor 19/20)"]
        Act --> Diag
        Act --> Client
        Client --> Dec
        Client --> Proto
    end

    Trans <-->|"Priority Cursor + Raw H.264 Annex-B"| AdbTunnel
    AdbTunnel <-->|"USB Bulk Endpoints"| Client
```

---

## 2. Phân tách Trách nhiệm các Module Windows (`windows/`)

1. **`WiredScreen.Core`**:
   - Chứa các abstraction nền tảng (`IDeviceDiscovery`, `IDisplayProvider`, `IScreenCapture`, `IVideoEncoderProbe`, `IVideoEncoder`, `ITransport`, `IPerformanceMonitor`).
   - Định nghĩa giao thức nhị phân `WireFraming` (24-byte header chung + 16-byte video binary subheader), kiểm tra giới hạn payload 4 MiB trước khi cấp phát, `CRC-32`, xác thực phiên `HMAC-SHA256` và giám sát CPU/RAM (`PerformanceMonitor`).
2. **`WiredScreen.Display` *(Nâng cấp bảo mật — Task 04D.1)***:
   - `ExistingDisplayProvider`: Quét `IDXGIFactory1` + Win32 `EnumDisplayDevices` / `GetDpiForMonitor` để đọc toàn bộ màn hình vật lý (tên, độ phân giải, tần số quét, tỷ lệ DPI, tọa độ desktop, hướng xoay, màn hình chính/phụ).
   - `VddPackageVerifier`: Kiểm tra chỉ đọc 100% offline gói driver khóa phiên bản (`VERSION.lock.json`), đối chiếu SHA-256, `DriverVer` INF, chữ ký Authenticode X.509 và tư cách thành viên của `MttVDD.dll` + `MttVDD.inf` bên trong danh mục `MttVDD.cat` qua WinTrust `CryptCAT*`.
   - `DisplayTopologySnapshotService`: Chụp, xác thực (khóa `machineFingerprintSha256` chống áp chéo máy), phát hiện màn hình ảo mồ côi và lập kế hoạch khôi phục an toàn (Dry Run mặc định) cho cấu hình 2 màn hình vật lý qua Windows CCD (`QueryDisplayConfig`).
   - `VirtualDisplayProvider`: Nhận diện PnP `Root\MttVDD` qua `SetupAPI`/`CfgMgr32` (đã loại bỏ hoàn toàn kênh `MTTVirtualDisplayPipe` có SDDL `D:(A;;GA;;;WD)` không an toàn), cung cấp 10 trạng thái sẵn sàng Level 5 trung thực và bảo vệ cứng không cho phép thay đổi độ phân giải/vị trí của màn hình vật lý.
   - `TestPatternProvider` & `DisplaySourceCatalog`: Cung cấp các nguồn kiểm thử chủ động an toàn và hợp nhất danh mục 5 cấp độ nguồn hiển thị.
3. **`WiredScreen.Capture` *(Nâng cấp GPU Zero-Readback & Cursor — Task 05A)***:
   - `DxgiDesktopDuplicationCapture`: Thu hình màn hình vật lý/ảo qua Direct3D 11 (`BGRA | VIDEO_SUPPORT`) + vòng 4 bề mặt VRAM (`0.08 ms` zero-readback), tích hợp trích xuất con trỏ độc lập `TryPollIndependentCursor` @ `165 Hz` (hỗ trợ Color Alpha & Monochrome XOR I-beam, tự ẩn khi sang màn hình khác), kèm nhánh fallback CPU Staging + Embedded Cursor.
   - `Win32WindowCapture`: Thu hình trực tiếp cửa sổ thử nghiệm Windows thực tế (`HWND`) bằng `PW_RENDERFULLCONTENT` không dính dữ liệu công việc.
   - `SyntheticTestPatternCapture`: Vẽ khung hình kiểm thử tiếng Việt/bảng màu/đồng hồ mili-giây tốc độ cao trong RAM (`Parallel.For` + GDI DIBSection, `0` ghi đĩa).
4. **`WiredScreen.Encoder` *(Nâng cấp D3D11 VideoProcessor & Dedicated Pacing — Task 05A)***:
   - `WindowsHardwareEncoderProbe`: Dò GPU DXGI & kiểm thử khả năng mã hóa thực tế, giải phóng sạch `END_STREAMING` / `ShutdownObject`.
   - `MediaFoundationH264VideoEncoder`: Ưu tiên Hardware MFT gắn trực tiếp PCIe (`MFT_GFX_DRIVER_VERSION_ID_Attribute`), co giãn Fit-Center + chuyển màu `BGRA -> NV12` bằng phần cứng `ID3D11VideoProcessor` (`0.12–0.15 ms`) vào vòng 3 bề mặt `NV12` căn lề 16 + `IMFDXGIDeviceManager`, chạy giao thức sự kiện `IMFMediaEventGenerator`, tái sử dụng `ArrayPool<byte>` và ghi nhận báo cáo `ICodecAPI`.
   - `BgraToNv12Converter`: Nhánh dự phòng CPU Bilinear 2x2 BT.709 song song đa nhân.
   - `VideoStreamingCoordinator`: Tách 3 luồng (`Cursor 165 Hz`, `Capture -> 1-slot Latest-Frame-Wins`, `Dedicated MTA + MMCSS Encode`), điều nhịp bằng `CreateWaitableTimerExW(HIGH_RESOLUTION)` + tắt `PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION`, hỗ trợ `Adaptive FPS` & `Fixed FPS` và đo `P50/P95/P99`.
5. **`WiredScreen.Transport` *(Nâng cấp Kênh Cursor Ưu tiên — Task 05A)***:
   - `AdbClient` & `AdbReverseLoopbackTransport`: Máy chủ `127.0.0.1:38451` (`TCP_NODELAY`, buffer `256 KB` chống bufferbloat), kênh ưu tiên gộp tọa độ chuột mới nhất (`CURSOR_STATE = 19` / `CURSOR_SHAPE = 20`) xả trước hàng đợi video giới hạn `2` khung (`BoundedChannel(2)`).
6. **`WiredScreen.App` & `WiredScreen.Tests`**:
   - Ứng dụng WPF tiếng Việt kèm `SyntheticTestWindow` và bộ kiểm thử tự động xUnit bao phủ từ tầng framing tới live H.264 streaming.

---

## 3. Kiến trúc Android Client (`android/`)

- **`MainActivity` & `CursorOverlayView`**: Chế độ `FullscreenLiveVideoView` xếp chồng `CursorOverlayView` (vẽ con trỏ trực tiếp bằng Hardware Canvas qua `postInvalidateOnAnimation()`, `0` Compose recomposition) khít lên `SurfaceView` giữ nguyên tỷ lệ, hỗ trợ `Surface.setFrameRate(60f)` và nút khớp màn hình `60 Hz` tùy chọn trong menu nổi `"≡"`.
- **`H264SurfaceDecoder`**: Luồng giải mã phần cứng `THREAD_PRIORITY_URGENT_DISPLAY`, hàng đợi `3` gói, cắt lề `crop-right/crop-bottom` chuẩn xác cho bề mặt căn lề 16, trình chiếu tức thì bằng `releaseOutputBuffer(outIndex, 0L)` và đo tách biệt `Decoded FPS` với `Presented/Rendered FPS` + `Interval P95` qua `MediaCodec.OnFrameRenderedListener`.
- **`UsbLoopbackClient`**: Quản lý phiên TCP `127.0.0.1:38451` (`BufferedInputStream 128 KB`, socket buffer `256 KB`), chuyển tiếp tức thì `CURSOR_STATE` / `CURSOR_SHAPE` tới `CursorOverlayView` không qua `StateFlow`, tự xóa sạch con trỏ & decoder khi `STREAM_STOP`/mất cáp và báo cáo `STREAM_STATS` (kèm `frameIntervalP95Ms` & `displayRefreshHz`) mỗi giây.
