# Kiến trúc Hệ thống (ARCHITECTURE)

## 1. Sơ đồ Tổng quan Hệ thống

```mermaid
flowchart LR
    subgraph WinPC["Windows Host (.NET 8 / WPF)"]
        UI["WiredScreen.App (WPF MVVM)"]
        Core["WiredScreen.Core (Models, Framing, CRC32, HMAC)"]
        Enc["WiredScreen.Encoder (DXGI + MF/AMF/NVENC Probe)"]
        Trans["WiredScreen.Transport (AdbClient + Loopback 127.0.0.1)"]
        UI --> Core
        UI --> Enc
        UI --> Trans
        Enc --> Core
        Trans --> Core
    end

    subgraph UsbLink["Kênh truyền Cáp USB (100% Offline)"]
        AdbTunnel["ADB Reverse Tunnel (tcp:38451 -> 127.0.0.1:38451)"]
    end

    subgraph AndroidTab["Android Client (Kotlin / Compose)"]
        Act["MainActivity (Compose Landscape + SurfaceView)"]
        Diag["DeviceDiagnosticsCollector (MediaCodecList, Display, Battery)"]
        Client["UsbLoopbackClient (Coroutines Socket 127.0.0.1)"]
        Proto["WireProtocol (24B Header, CRC32, HMAC)"]
        Act --> Diag
        Act --> Client
        Client --> Proto
    end

    Trans <-->|"TCP 127.0.0.1:38451"| AdbTunnel
    AdbTunnel <-->|"USB Bulk Endpoints"| Client
```

---

## 2. Kiến trúc Windows Host (`windows/`)

Windows Host được chia thành 4 module sản phẩm và 1 module kiểm thử độc lập:

### 2.1. `WiredScreen.Core`
- **Không phụ thuộc giao diện hay Win32 UI**, biên dịch chuẩn `net8.0`.
- Chứa định nghĩa trạng thái máy (`ConnectionState`), hồ sơ cấu hình (`StreamProfile`: `TAB_A9_TARGET`, `AUTO_NATIVE`), kết quả chẩn đoán phần cứng và kết quả đo băng thông (`UsbBenchmarkResult`).
- Hiện thực bộ đóng gói nhị phân `WireFraming` với header cố định **24 bytes Big-Endian**, kiểm tra chữ ký `WSRN` (`0x5753524E`), chống tràn bộ nhớ (`MaxPayloadSize = 4 MiB`), đọc/ghi chính xác qua stream phân mảnh, tính toán `CRC-32` chuẩn IEEE 802.3 và xác thực phiên `HMAC-SHA256`.

### 2.2. `WiredScreen.Encoder`
- Chịu trách nhiệm phát hiện phần cứng đồ họa và đánh giá năng lực mã hóa H.264 thực tế (`WindowsHardwareEncoderProbe`).
- Sử dụng `IDXGIFactory1::EnumAdapters1` để đọc chính xác Vendor ID (`0x10DE` NVIDIA, `0x1002` AMD, `0x8086` Intel) cùng dung lượng VRAM riêng/chia sẻ.
- Nạp thử động `amfrt64.dll` và `nvEncodeAPI64.dll` qua `NativeLibrary.TryLoad` — đảm bảo chạy trên máy AMD không bao giờ văng lỗi thiếu DLL NVIDIA và ngược lại.
- Khởi tạo từng Media Foundation H.264 MFT, cấu hình `MF_LOW_LATENCY`, bơm 12 khung hình NV12 tổng hợp ở độ phân giải mục tiêu `1340x800 @ 60fps, 15 Mbps` để đo tốc độ mã hóa thực tế trước khi đề xuất encoder tối ưu.

### 2.3. `WiredScreen.Transport`
- `AdbClient`: Tự động dò vị trí `adb.exe` từ biến môi trường hoặc SDK cục bộ, liệt kê thiết bị vật lý (loại bỏ kết nối TCP/IP Wi-Fi và emulator), truy vấn độ phân giải/mật độ điểm ảnh, và chỉ tạo/xóa `adb -s <serial> reverse tcp:38451 tcp:38451` trên đúng thiết bị người dùng chọn.
- `AdbReverseLoopbackTransport`: Mở `TcpListener` gắn chặt vào `IPAddress.Loopback` (`127.0.0.1`), từ chối mọi kết nối không xuất phát từ loopback, điều phối luồng xác thực, Ping/Pong và đo thông lượng hai chiều an toàn đa luồng (`SemaphoreSlim` cho luồng ghi, `ConcurrentDictionary` khớp `MessageId`).

### 2.4. `WiredScreen.App`
- Ứng dụng WPF theo mô hình MVVM (`MainViewModel` + `RelayCommand`).
- Toàn bộ lệnh gọi ADB, kiểm thử GPU/MFT và truyền tải socket chạy bất đồng bộ trên ThreadPool; kết quả đẩy về giao diện qua `Dispatcher` giúp cửa sổ luôn phản hồi tức thì.
- Vùng nhật ký kỹ thuật sử dụng hàng đợi vòng (`Queue<string>` giới hạn tối đa 300 dòng) để bộ nhớ không tăng dần khi treo máy cả ngày.

---

## 3. Kiến trúc Android Client (`android/`)

- **`MainActivity` & Jetpack Compose UI**: Khóa hướng xoay ngang linh hoạt (`sensorLandscape`), tự thích ứng bố cục 2 cột trên mọi kích thước tablet (từ 8.7 inch `1340x800` của Tab A9 tới 10.9 inch `2304x1440` của Tab S9 FE). Tự động bật `FLAG_KEEP_SCREEN_ON` chỉ khi đang ở trạng thái `CONNECTED` và giải phóng ngay khi ngắt kết nối.
- **`DeviceDiagnosticsCollector`**: Quét `MediaCodecList(ALL_CODECS)` để lọc các bộ giải mã `video/avc`, phân biệt hardware decoder (`isHardwareAccelerated && !isSoftwareOnly`, ví dụ `c2.exynos.h264.decoder` hoặc MediaTek/Qualcomm hardware decoder trên Tab A9), kiểm tra cờ `FEATURE_LowLatency` và kiểm chứng `areSizeAndRateSupported(1340, 800, 60.0)`.
- **`UsbLoopbackClient`**: Quản lý socket trong `CoroutineScope(SupervisorJob() + Dispatchers.IO)`. Tự động dừng toàn bộ coroutine và đóng socket trong `onStop()` để không chạy ngầm gây hao pin.
- **Chuẩn bị `SurfaceView`**: Đã tích hợp sẵn tab khung `SurfaceView` kèm `SurfaceHolder.Callback` để Task 04 gắn trực tiếp vào `MediaCodec.configure(format, surface, null, 0)`.

---

## 4. Sơ đồ Tuần tự Luồng Kết nối và Kiểm thử USB (Task 01)

```mermaid
sequenceDiagram
    participant Win as Windows Host (127.0.0.1:38451)
    participant ADB as ADB Reverse Tunnel (USB)
    participant Tab as Android Client (localhost:38451)

    Win->>Win: Bind TcpListener(127.0.0.1, 38451)
    Win->>ADB: adb -s <serial> reverse tcp:38451 tcp:38451
    Tab->>ADB: Connect TCP 127.0.0.1:38451
    ADB->>Win: Forward Loopback Connection
    Tab->>Win: HELLO (protocolId, clientNonce, HMAC_Client)
    Win->>Win: Kiểm tra protocolId & HMAC_Client
    Win->>Tab: HELLO_ACK (accepted=true, sessionId, HMAC_Host, profileId)
    Tab->>Tab: Xác minh HMAC_Host & clientNonceEcho
    par Đồng bộ thông tin hai chiều
        Win->>Tab: DEVICE_INFO + CAPABILITIES (Host)
        Tab->>Win: DEVICE_INFO + CAPABILITIES (Android MediaCodec)
    end
    Win->>Tab: PING (msgId, timestampTicks)
    Tab->>Win: PONG (msgId, timestampTicks)
    Win->>Tab: TEST_DATA (CRC32 + Synthetic Binary Payload)
    Tab->>Win: TEST_RESULT (receivedBytes, computedCrc32, valid=true)
    Win->>Tab: DISCONNECT (reason)
    Win->>ADB: adb -s <serial> reverse --remove tcp:38451
```

---

## 5. Lộ trình Mở rộng Kiến trúc cho Task 02 – Task 06

```mermaid
flowchart LR
    VDD["Task 02: IDisplayProvider (Virtual Display)"] --> CAP["Task 04: IScreenCapture (DXGI Duplication)"]
    CAP --> ENC["Task 04: IVideoEncoder (NVENC / AMF Hardware H.264)"]
    ENC --> USB["Task 03: ITransport (Bounded Queue USB Stream)"]
    USB --> DEC["Task 04: Android MediaCodec HW Decoder"]
    DEC --> SURF["Task 04: SurfaceView Direct Render"]
    TOUCH["Task 06: Android Touch Events"] --> USB
    USB --> INJ["Task 06: IInputController (Windows Input Injection)"]
```
