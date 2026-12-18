# Kiến trúc Pipeline Video Độ trễ Thấp (VIDEO_PIPELINE)

> **Lưu ý phạm vi:** Tài liệu này thiết lập thiết kế kỹ thuật chuẩn cho toàn bộ đường truyền hình ảnh sẽ được hiện thực hóa ở **Task 04 & Task 05**, dựa trên các kết quả kiểm thử phần cứng thực tế đã xác nhận trong **Task 01**.

---

## 1. Sơ đồ Luồng Xử lý Khung hình Đầu-Cuối

```mermaid
flowchart LR
    subgraph GPU_Win["Không gian GPU Windows (Ưu tiên Zero-Copy)"]
        VD["Màn hình mở rộng ảo (1340x800 @ 60Hz)"]
        DDA["DXGI Desktop Duplication (ID3D11Texture2D BGRA)"]
        CSC["D3D11 Video Processor (BGRA -> NV12 trên GPU)"]
        HWENC["Hardware H.264 Encoder (NVENC / AMD AMFLowLatency)"]
        VD --> DDA --> CSC --> HWENC
    end

    subgraph CPU_Win["Không gian RAM Windows (Buffer Pool)"]
        QUEUE["Bounded Frame Queue (Tối đa 1-2 gói NAL)"]
        LOOP["TCP Loopback 127.0.0.1 -> ADB USB"]
        HWENC --> QUEUE --> LOOP
    end

    subgraph Android_Dev["Máy tính bảng Android"]
        SOCK["Coroutine Socket Reader (Pooled ByteBuffer)"]
        MC["MediaCodec HW H.264 Decoder (c2.exynos / MTK)"]
        SV["SurfaceView (Hardware Composer Direct Render)"]
        SOCK --> MC --> SV
    end

    LOOP -->|"USB 2.0 / 3.0"| SOCK
```

---

## 2. Chi tiết Từng Công đoạn

### 2.1. Thu nhận màn hình (Screen Capture — Task 04)
- Sử dụng **DXGI Desktop Duplication API (`IDXGIOutputDuplication`)** gắn trực tiếp vào đầu ra của màn hình mở rộng thứ hai.
- Chỉ thu nhận khi có sự thay đổi thực sự thông qua vùng bẩn (**Dirty Rects / Move Rects**) và metadata con trỏ chuột (`DXGI_OUTDUPL_POINTER_POSITION`).
- **Adaptive FPS**: Khi màn hình tĩnh (ví dụ người dùng đang đọc tài liệu trên tablet), không lặp capture/encode vô ích ở 60 FPS; chỉ gửi gói giữ nhịp nhẹ hoặc lặp lại IDR/P-frame khi cần, giúp CPU/GPU giảm về gần 0%.
- **Tuyệt đối không** dùng `GDI BitBlt` + lưu file ảnh tạm hay nén PNG/JPEG từng khung hình làm pipeline chính.

### 2.2. Chuyển đổi không gian màu & Mã hóa H.264 (Video Encoding — Task 01 & Task 04)
- Kết quả smoke test thực tế ở Task 01 trên máy văn phòng cho thấy:
  - **`AMDh264Encoder` (Hardware MFT)** mã hóa trực tiếp độ phân giải `1340 x 800 @ 60 FPS, 15 Mbps` đạt tốc độ trung bình **~2.03 – 2.17 ms/frame**.
  - Trên máy mục tiêu ở nhà (**NVIDIA GeForce RTX 4060**), bộ chọn tự động sẽ ưu tiên **NVIDIA NVENC H.264** ở chế độ `Ultra-Low Latency` (`No B-Frames`, `Infinite GOP / Intra-Refresh`, `CBR/VBR 15 Mbps`).
- Chuyển đổi từ `BGRA32` (đầu ra DXGI) sang `NV12` sẽ thực hiện ngay trên GPU thông qua `ID3D11VideoProcessor` hoặc DirectX Shader để **tránh đọc ngược khung hình thô từ GPU về CPU (GPU-to-CPU readback)**.
- Xử lý độ phân giải lẻ `1340 x 800`: Nếu một số driver yêu cầu kích thước bề mặt chia hết cho 16 (`1344 x 800`), tầng chuyển đổi sẽ pad 4 cột điểm ảnh bên phải và gắn thông tin crop SPS để Android hiển thị đúng tỷ lệ `1340 x 800` sắc nét, không méo chữ.

### 2.3. Hàng đợi Giới hạn & Điều tiết Tắc nghẽn (Bounded Queue & Backpressure — Task 03/04)
- Trên kết nối USB 2.0 của Galaxy Tab A9, nếu để hàng đợi không giới hạn (unbounded queue), chỉ cần một nhịp nghẽn ngắn cũng sẽ làm độ trễ bị dồn ứ lên hàng trăm mili-giây.
- WiredScreen áp dụng **Bounded Frame Queue (tối đa 2 khung)**:
  - Nếu khâu truyền USB chưa kịp đẩy khung P-frame cũ đi và có khung mới tới, hệ thống đánh dấu cần đồng bộ lại (yêu cầu encoder phát Instantaneous Decoder Refresh - IDR frame tiếp theo) thay vì xếp chồng hàng chục frame cũ.
  - Sử dụng `ArrayPool<byte>` tái sử dụng bộ đệm, không cấp phát mảng mới ở mỗi khung hình (`0 GC Gen2 allocation` trong vòng lặp nóng).

### 2.4. Giải mã và Hiển thị trên Android (Decoding & Rendering — Task 04)
- Sử dụng `MediaCodec` ở chế độ phần cứng (trên Tab S9 FE đã xác nhận `c2.exynos.h264.decoder` hỗ trợ `1340x800 @ 60fps` và cờ `FEATURE_LowLatency`; trên Tab A9 chip MediaTek Helio G99 hỗ trợ phần cứng `c2.mtk.avc.decoder`).
- Khởi tạo decoder gắn thẳng vào `Surface` của `SurfaceView`:
  - Gửi gói `SPS/PPS` (CSD-0 / CSD-1) ngay khi bắt đầu stream.
  - Bật `KEY_LOW_LATENCY = 1` (Android 11+) và `KEY_OPERATING_RATE = 60` để ép bộ giải mã xuất khung hình ngay khi giải mã xong (`releaseOutputBuffer(index, true)`), không giữ lại trong reorder buffer (do luồng mã hóa không dùng B-frame).
