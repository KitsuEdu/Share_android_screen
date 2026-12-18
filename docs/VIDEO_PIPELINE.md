# Kiến trúc Pipeline Video Độ trễ Thấp (VIDEO_PIPELINE)

Tài liệu này mô tả pipeline truyền hình ảnh trực tiếp đã được **hiện thực hóa và vận hành thực tế** trong phiên bản **v0.2.0 (Task 02 + Task 03 + Task 04A)**.

---

## 1. Sơ đồ Đường ống Đang Hoạt động Thực tế

```mermaid
flowchart LR
    subgraph Sources["Nguồn Hình ảnh (WiredScreen.Display & Capture)"]
        TP["SyntheticTestPatternCapture (GDI DIB 0-Disk)"]
        WIN["Win32WindowCapture (HWND PrintWindow)"]
        DXGI["DxgiDesktopDuplicationCapture (D3D11 + IDXGIOutput1)"]
    end

    subgraph Encode["Mã hóa H.264 (WiredScreen.Encoder)"]
        GATE["Pre-Encode Backpressure Gate (Queue < 2)"]
        CSC["BgraToNv12Converter (Aspect-Ratio Fit, BT.709 Parallel)"]
        MFT["MediaFoundationH264VideoEncoder (AMDh264Encoder / NVENC / SW)"]
        NAL["H264NalParser (SPS/PPS & IDR Detection)"]
        GATE --> CSC --> MFT --> NAL
    end

    subgraph Usb["Kênh USB Loopback (WiredScreen.Transport)"]
        CH["Bounded Video Channel (Max 3 Frames)"]
        TCP["127.0.0.1:38451 -> ADB Reverse USB"]
        CH --> TCP
    end

    subgraph Android["Giải mã & Hiển thị (WiredScreen Android Client)"]
        Q["Bounded ArrayBlockingQueue (Max 6 Packets)"]
        DEC["H264SurfaceDecoder (c2.exynos.h264.decoder Low-Latency)"]
        SV["Fullscreen SurfaceView (Aspect-Ratio Preserving)"]
        Q --> DEC --> SV
    end

    TP --> GATE
    WIN --> GATE
    DXGI --> GATE
    NAL --> CH
    TCP -->|"USB Bulk"| Q
    DEC -.->|"REQUEST_KEYFRAME / STREAM_STATS"| TCP
```

---

## 2. Chi tiết Kỹ thuật Từng Tầng Đã Triển khai

### 2.1. Quản lý Nguồn & Thu nhận Khung hình (`WiredScreen.Display` + `WiredScreen.Capture`)
- **`ExistingDisplayProvider` + `DxgiDesktopDuplicationCapture`**:
  - Liệt kê toàn bộ màn hình vật lý qua `IDXGIFactory1` + `EnumDisplayDevices`/`GetDpiForMonitor` (độ phân giải, tần số quét, tỷ lệ DPI, tọa độ desktop, phân biệt màn hình chính/phụ).
  - Thu nhận khung hình bằng Direct3D 11 + `IDXGIOutput1::DuplicateOutput`, xử lý chuẩn `RowPitch` khi ánh xạ bề mặt.
  - Khi màn hình tĩnh (`DXGI_ERROR_WAIT_TIMEOUT`), **không sinh frame trùng lặp ở 60 FPS** và không dùng vòng lặp bận chiếm CPU; tự động khởi tạo lại khi gặp `DXGI_ERROR_ACCESS_LOST`.
- **`Win32WindowCapture`**: Thu nhận trực tiếp nội dung một cửa sổ Windows thực tế (`HWND` của `SyntheticTestWindow`) bằng `PW_RENDERFULLCONTENT` mà không làm lộ các cửa sổ công việc khác trên màn hình máy công ty.
- **`SyntheticTestPatternCapture`**: Sinh mẫu kiểm thử trực tiếp trong bộ nhớ RAM (nền tối/sáng, chữ tiếng Việt nhiều kích thước, lưới mảnh 1px, 8 cột màu, dải gradient, đồng hồ mili-giây, frame counter và vật thể chuyển động nhanh).

### 2.2. Chuyển đổi Không gian màu & Giữ Tỷ lệ Khung hình (`BgraToNv12Converter`)
- Chuyển đổi `BGRA32 -> NV12 (YUV 4:2:0)` theo hệ số màu **BT.709 Studio Range (`Y: 16..235, UV: 16..240`)** bằng số học dấu phẩy tĩnh song song trên nhiều nhân CPU (`Parallel.For`), không cấp phát bộ nhớ động mỗi frame.
- Tự động tính khung **Letterbox / Pillarbox giữ nguyên tỷ lệ (Aspect-Ratio Preserving)** khi kích thước nguồn khác với độ phân giải phát (ví dụ màn hình `1920x1080` phát sang cấu hình `1340x800`), đồng thời hỗ trợ căn lề macroblock (`codedWidth x codedHeight`) khi phần cứng yêu cầu bội số 16.

### 2.3. Bộ mã hóa H.264 Phần cứng (`MediaFoundationH264VideoEncoder`)
- Tự động ưu tiên phần cứng theo thứ tự: **NVIDIA NVENC -> AMD AMF (`AMDh264Encoder`) -> Intel Quick Sync -> Media Foundation Hardware khác -> Software `H264 Encoder MFT`** (ghi nhận trung thực tên và loại encoder thực tế đang chạy).
- Kích hoạt `MF_LOW_LATENCY = 1`, `CODECAPI_AVLowLatencyMode = true`, **`CODECAPI_AVEncMPVDefaultBPictureCount = 0` (tắt B-frames để loại bỏ trễ sắp xếp lại khung hình)**, `CBR` theo bitrate người dùng chọn (`5..30 Mbps`), và hỗ trợ ép phát IDR tức thì qua `CODECAPI_AVEncVideoForceKeyFrame`.
- Tự động tách và lưu đệm `SPS` (NAL 7) + `PPS` (NAL 8) chuẩn Annex-B để gửi qua gói nhị phân `VIDEO_CONFIG`.

### 2.4. Giải mã Phần cứng & Xuất hình Trực tiếp trên Android (`H264SurfaceDecoder`)
- Chạy trên luồng riêng với độ ưu tiên `THREAD_PRIORITY_DISPLAY` (tách hoàn toàn khỏi UI thread).
- Tự động chọn Hardware Decoder (trên Galaxy Tab S9 FE là **`c2.exynos.h264.decoder`**), tách `SPS -> csd-0` và `PPS -> csd-1`, bật `MediaFormat.KEY_LOW_LATENCY = 1` (API 30+) và `KEY_PRIORITY = 0`.
- Gắn trực tiếp vào `Surface` của `SurfaceView` (`releaseOutputBuffer(index, true)`) — **0% chuyển đổi qua `Bitmap`**, giữ đúng tỷ lệ hình ảnh trên toàn màn hình đen, ẩn toàn bộ thanh hệ thống (Immersive Mode), và tự hủy hoàn toàn `SurfaceView` + `MediaCodec` ngay khi nhận `STREAM_STOP` hoặc đứt cáp USB để không bao giờ lưu lại hình ảnh cũ.
