# Kiến trúc Hệ thống (ARCHITECTURE)

## 1. Sơ đồ Tổng quan Hệ thống (Phiên bản v0.2 — Live USB Video Streaming)

```mermaid
flowchart LR
    subgraph WinPC["Windows Host (.NET 8 / WPF)"]
        UI["WiredScreen.App (WPF MVVM + SyntheticTestWindow)"]
        Core["WiredScreen.Core (Models, Framing v1, CRC32, HMAC)"]
        Disp["WiredScreen.Display (Existing + Virtual MttVDD + TestPattern)"]
        Cap["WiredScreen.Capture (DXGI D3D11 + Win32Window + Pattern)"]
        Enc["WiredScreen.Encoder (BgraToNv12 + MF H.264 + StreamingCoordinator)"]
        Trans["WiredScreen.Transport (AdbClient + Bounded Queue Loopback 127.0.0.1)"]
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

    subgraph AndroidTab["Android Client (Kotlin / Compose / MediaCodec)"]
        Act["MainActivity (Compose Dashboard + Immersive Fullscreen SurfaceView)"]
        Diag["DeviceDiagnosticsCollector (MediaCodecList, Display, Battery)"]
        Client["UsbLoopbackClient (Coroutines Socket + Stats Reporter)"]
        Dec["H264SurfaceDecoder (MediaCodec HW Low-Latency Worker)"]
        Proto["WireProtocol (24B Header + 16B Video SubHeader)"]
        Act --> Diag
        Act --> Client
        Client --> Dec
        Client --> Proto
    end

    Trans <-->|"Control + Raw H.264 Annex-B"| AdbTunnel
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
3. **`WiredScreen.Capture` *(Mới — Task 04A)***:
   - `DxgiDesktopDuplicationCapture`: Thu hình màn hình vật lý/ảo qua Direct3D 11 + `IDXGIOutput1::DuplicateOutput`, xử lý `DXGI_ERROR_WAIT_TIMEOUT` (nghỉ khi màn hình tĩnh), tự phục hồi `DXGI_ERROR_ACCESS_LOST`, xử lý đúng `RowPitch` và giải phóng sạch COM resources.
   - `Win32WindowCapture`: Thu hình trực tiếp cửa sổ thử nghiệm Windows thực tế (`HWND`) bằng `PW_RENDERFULLCONTENT` không dính dữ liệu công việc.
   - `SyntheticTestPatternCapture`: Vẽ khung hình kiểm thử tiếng Việt/bảng màu/đồng hồ mili-giây tốc độ cao trong RAM (`Parallel.For` + GDI DIBSection, `0` ghi đĩa).
4. **`WiredScreen.Encoder` *(Nâng cấp — Task 04A)***:
   - `WindowsHardwareEncoderProbe`: Dò GPU DXGI & kiểm thử khả năng mã hóa thực tế.
   - `BgraToNv12Converter`: Chuyển đổi không gian màu BT.709 Studio Range song song đa nhân, tự căn khung Letterbox/Pillarbox giữ nguyên tỷ lệ khung hình.
   - `MediaFoundationH264VideoEncoder` & `H264NalParser`: Mã hóa H.264 AVC thời gian thực (`AMDh264Encoder` trên AMD / `NVENC` trên NVIDIA / Software fallback), tắt B-frames, bật Low-Latency, ép IDR động và chuẩn hóa `SPS/PPS` Annex-B.
   - `VideoStreamingCoordinator`: Điều phối nhịp FPS chính xác, cổng Backpressure trước khi encode và tự động đồng bộ lại cấu hình khi Android reconnect.
5. **`WiredScreen.Transport` *(Nâng cấp — Task 03)***:
   - `AdbClient` & `AdbReverseLoopbackTransport`: Máy chủ `127.0.0.1:38451`, hàng đợi video giới hạn 3 khung (`BoundedChannel`), tách luồng ưu tiên gói điều khiển, Heartbeat Ping tự động và thống kê lưu lượng/reconnect.
6. **`WiredScreen.App` & `WiredScreen.Tests`**:
   - Ứng dụng WPF tiếng Việt kèm `SyntheticTestWindow` và bộ kiểm thử tự động xUnit bao phủ từ tầng framing tới live H.264 streaming.

---

## 3. Kiến trúc Android Client (`android/`)

- **`MainActivity`**: Tự động chuyển giữa giao diện điều khiển 2 cột (khi chờ kết nối / chờ phát hình) và chế độ **`FullscreenLiveVideoView`** ẩn toàn bộ thanh công cụ/System Bars khi nhận `STREAM_START`. Tự động hủy `SurfaceView` ngay khi nhận `STREAM_STOP` hoặc đứt kết nối USB để không bao giờ treo ở frame cũ.
- **`H264SurfaceDecoder`**: Luồng giải mã phần cứng chuyên biệt (`THREAD_PRIORITY_DISPLAY`), tách `SPS`/`PPS` vào `csd-0`/`csd-1`, bật `KEY_LOW_LATENCY`, hàng đợi giới hạn 6 gói kèm cơ chế xin `REQUEST_KEYFRAME` tự phục hồi, xuất thẳng ra `SurfaceView` không qua `Bitmap`.
- **`UsbLoopbackClient`**: Quản lý phiên TCP `127.0.0.1:38451`, tự động reconnect có backoff và báo cáo `STREAM_STATS` thực tế (FPS nhận/giải mã/hiển thị, tên decoder, thời gian decode, RAM PSS, pin & nhiệt độ) mỗi giây về Windows Host.
