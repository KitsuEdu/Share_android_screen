# Kiến trúc Pipeline Video & Con trỏ Độ trễ Thấp (VIDEO_PIPELINE)

Tài liệu này mô tả pipeline truyền hình ảnh và con trỏ chuột độ trễ thấp đã được **tối ưu hóa và kiểm chứng thực tế trên thiết bị** trong phiên bản **v0.5.0 (Task 05A — Low Latency & Frame Pacing Optimization)**.

---

## 1. Sơ đồ Đường ống Song song Độ trễ Thấp (`v0.5.0`)

```mermaid
flowchart LR
    subgraph WinCapture["1. Thu nhận trên Windows (Decoupled Workers)"]
        CUR["Independent Cursor Worker (165 Hz Win32 + Alpha/XOR)"]
        DXGI["DxgiDesktopDuplicationCapture (4-Slot VRAM BGRA Ring, 0.08 ms)"]
        FALL["Win32Window / TestPattern (CPU BGRA Fallback)"]
        SLOT["Atomic 1-Slot Latest-Frame-Wins (AutoResetEvent Wake < 0.1 ms)"]
        DXGI --> SLOT
        FALL --> SLOT
    end

    subgraph WinEncode["2. Xử lý GPU & Mã hóa H.264 (Dedicated MTA + MMCSS)"]
        VP["D3D11 VideoProcessor (Fit-Center Scale + BGRA->NV12, 0.15 ms)"]
        NV12["3-Slot 16-Aligned VRAM NV12 Ring + IMFDXGIDeviceManager"]
        MFT["Async Hardware H.264 MFT (AMDh264Encoder / NVENC, ~7.0 ms)"]
        CPUCSC["CPU Fallback: BgraToNv12Converter (2x2 Bilinear) + Pooled Sample"]
        VP --> NV12 --> MFT
        CPUCSC --> MFT
    end

    subgraph UsbLink["3. Vận chuyển USB Ưu tiên (127.0.0.1:38451 -> ADB Reverse)"]
        PRIO["Priority Coalescing Cursor Slot (49-byte CURSOR_STATE)"]
        VQ["Bounded Video Queue (Max 2 Frames, Single-Write ArrayPool)"]
        PRIO --> SOCK["TCP_NODELAY Loopback Socket (256 KB Buffer)"]
        VQ --> SOCK
    end

    subgraph AndroidOut["4. Giải mã & Hiển thị Tức thì trên Android"]
        AQ["Tight ArrayBlockingQueue (Max 3 Access Units)"]
        DEC["H264SurfaceDecoder (KEY_LOW_LATENCY + releaseOutputBuffer(0L))"]
        SV["SurfaceView (Surface.setFrameRate(60f) + 60Hz Window Option)"]
        OV["CursorOverlayView (Direct Hardware Canvas, 0 Compose Recomp)"]
        AQ --> DEC --> SV
    end

    SLOT --> VP
    SLOT -.->|"Fallback"| CPUCSC
    CUR --> PRIO
    MFT --> VQ
    SOCK -->|"CURSOR_STATE / SHAPE"| OV
    SOCK -->|"VIDEO_FRAME"| AQ
    DEC -.->|"OnFrameRenderedListener Metrics + IDR Recovery"| SOCK
```

---

## 2. Chi tiết Kỹ thuật Các Cải tiến Cốt lõi ở `v0.5.0`

### 2.1. Điều nhịp Đơn điệu & Khắc phục Trần 31 FPS của Windows 11 (`VideoStreamingCoordinator`)
- **Tách rời 3 luồng độc lập**:
  1. `Cursor Worker (~165 Hz)`: Lấy mẫu và đẩy tọa độ con trỏ chuột mỗi `~6 ms` hoàn toàn độc lập với luồng video.
  2. `Capture Worker`: Đón khung hình mới theo nhịp DWM VSync và ghi vào **ô đơn nguyên tử `Latest-Frame-Wins` (sức chứa đúng `1` frame raw)** kèm tín hiệu `AutoResetEvent` — tuyệt đối không bao giờ tích lũy hàng đợi khung hình thô.
  3. `Dedicated MTA + MMCSS Encode Worker`: Khởi tạo và vận hành `MediaFoundationH264VideoEncoder` cố định trên một luồng MTA duy nhất có đăng ký `AvSetMmThreadCharacteristicsW("Games")`.
- **Loại bỏ hoàn toàn `Thread.Sleep(1)` & Chống Background Timer Throttling**:
  - Thay `Thread.Sleep(1)` (vốn ngủ lố `15.24 ms` trên Windows) bằng đồng hồ đơn điệu `Stopwatch.GetTimestamp()` + `CreateWaitableTimerExW(..., CREATE_WAITABLE_TIMER_HIGH_RESOLUTION)` (ngủ thật không tốn CPU, chỉ `SpinWait` tinh `0.30 ms` cuối).
  - Gọi `SetProcessInformation(ProcessPowerThrottling)` tắt cờ `PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION` và `EXECUTION_SPEED` cho tiến trình Host (không dùng Realtime Priority), giữ cho driver phần cứng `AMDh264Encoder` luôn chạy ở **`~6.99 ms/frame` (`60.5 FPS`)** ngay cả khi người dùng đang kéo thả cửa sổ Chrome/Figma ở foreground.
- **Hỗ trợ `Adaptive FPS` (mặc định) và `Fixed FPS`**:
  - Ở chế độ `Adaptive FPS`: khi màn hình tĩnh (hoặc chỉ có chuột di chuyển ở chế độ Independent Cursor), luồng video nghỉ ở `0–2 FPS` (`0.0% – 0.4% CPU`) và thức dậy tức thì trong `< 0.1 ms` lên đúng `60 FPS` ngay ở khung chuyển động đầu tiên.

### 2.2. Đường ống GPU-Resident Zero-Readback (`DxgiDesktopDuplicationCapture` + `MediaFoundationH264VideoEncoder`)
- Thay vì `GPU -> Staging Texture -> CPU Map/Copy 8.3 MB -> CPU Bilinear Scaling -> CPU BGRA-to-NV12 -> Upload lại GPU`:
  - `DxgiDesktopDuplicationCapture` tạo D3D11 Device với cờ `BGRA_SUPPORT | VIDEO_SUPPORT (0x820)` + `ID3D10Multithread` và copy khung hình DWM trực tiếp trong VRAM vào vòng **4 bề mặt `ID3D11Texture2D` (`0.08 ms`)**.
  - `MediaFoundationH264VideoEncoder` gắn `IMFDXGIDeviceManager` lên cùng D3D11 Device, dùng phần cứng **`ID3D11VideoProcessor`** thực hiện thu phóng giữ nguyên tỷ lệ (**Fit-Center / Letterbox**) kiêm chuyển không gian màu `BGRA -> NV12` trong **`0.12 – 0.15 ms`** vào vòng **3 bề mặt `NV12` căn lề macroblock 16** (`1344x800`, `1920x1088`), rồi bọc bằng `MFCreateDXGISurfaceBuffer` nạp thẳng vào Async Hardware MFT qua `IMFMediaEventGenerator` (`METransformNeedInput` / `METransformHaveOutput`).
  - Tự động chọn đúng biến thể Hardware MFT gắn trực tiếp PCIe (`MFT_GFX_DRIVER_VERSION_ID_Attribute`) và tái sử dụng toàn bộ bộ đệm gói H.264 qua `ArrayPool<byte>.Shared` (giảm cấp phát bộ nhớ động từ `68.9 KB/frame` xuống **`8.5 KB/frame`**).
  - Vẫn bảo toàn 100% nhánh `CPU Fallback` (`BgraToNv12Converter` Bilinear 2x2) cho `Win32WindowCapture`, `SyntheticTestPatternCapture`, màn hình xoay dọc `90°/270°` và Software Encoder.

### 2.3. Kênh Con trỏ Chuột Độc lập Độ trễ Thấp (`Independent Cursor`)
- Hỗ trợ 3 chế độ cấu hình trên giao diện: **`Auto` (mặc định)**, **`Independent`**, và **`Embedded`**.
- Trích xuất con trỏ hệ thống ở `165 Hz` bằng kỹ thuật dựng hai nền Đen/Trắng qua `DrawIconEx`, bảo toàn chính xác kênh Alpha của con trỏ màu và tự tạo viền tương phản rõ nét cho con trỏ soạn thảo văn bản XOR (`I-beam`), con trỏ kéo giãn (`Resize`) và mũi tên (`Pointer`).
- Tự động ẩn overlay trên tablet ngay khi chuột di chuyển sang màn hình vật lý khác hoặc khi ứng dụng Windows chuyển sang vẽ software cursor (không bao giờ bị hai con trỏ).
- Trên Android, `CursorOverlayView` ánh xạ tọa độ chuẩn hóa `[0..10000]` khớp chính xác vào vùng nội dung thực tế bên trong khung Letterbox (`sourceWidth x sourceHeight` bên trong `streamWidth x streamHeight`) và yêu cầu vẽ lại bằng `postInvalidateOnAnimation()` trên Hardware Canvas mà **không gây bất kỳ đợt Jetpack Compose Recomposition nào**.

### 2.4. Giải mã & Hiển thị Tức thì trên Android (`H264SurfaceDecoder`)
- Thu gọn hàng đợi đầu vào từ `6` xuống **`3` gói** chống tích lũy độ trễ, chạy trên luồng `THREAD_PRIORITY_URGENT_DISPLAY`.
- Không dùng đồng hồ khác miền (cross-clock domain) của Windows làm playback timestamp; dùng synthetic monotonic PTS cục bộ kết hợp **`codec.releaseOutputBuffer(outIndex, 0L)`** buộc SurfaceFlinger hiển thị khung hình ngay ở nhịp VSync kế tiếp thay vì giữ frame trong bộ đệm phát video.
- Gọi `Surface.setFrameRate(fps, FRAME_RATE_COMPATIBILITY_FIXED_SOURCE)` (Android 11+) kèm tùy chọn khóa cửa sổ ứng dụng ở `60 Hz` (`preferredDisplayModeId`) trên các màn hình tablet `90 Hz / 120 Hz` (như Tab S9 FE `90 Hz`) để triệt tiêu hiện tượng giật nhịp 3:2 pulldown khi kéo cửa sổ 60 FPS.
- Đo độc lập `Decoded FPS` và **`Presented / Rendered FPS` + `Interval P95`** thực tế thông qua phần cứng `MediaCodec.OnFrameRenderedListener`.

---

## 3. Tối ưu Chất lượng Hình ảnh & Độ nét Văn bản ở `v0.7.0` (Task 07)

### 3.1. Chuỗi Độ phân giải 15 Công đoạn & Loại bỏ Trần Ngầm `1920x1200`
- Trước `v0.7.0`, chế độ `Auto Fit` kẹp ngầm độ phân giải ở `1920x1200`, dẫn tới nguồn `2560x1600 @ Scale 200%` bị co giãn 2 lần liên tiếp (`2560x1600 -> 1920x1200` bằng Bilinear trên Windows rồi `1920x1200 -> 2304x1440` bằng SurfaceFlinger trên Galaxy Tab S9 FE).
- Từ `v0.7.0`, `StreamResolutionPlanner` cung cấp 4 chế độ minh bạch:
  1. **`Native Tablet` (Mặc định khuyên dùng)**: Đọc động độ phân giải vật lý thực tế của tablet (`2304x1440` trên Tab S9 FE, `1340x800` trên Tab A9). Nếu nguồn lớn hơn tablet -> downscale đúng **1 lần**; nếu nguồn bằng tablet -> **0 lần resize (Pixel-Perfect 1:1)**; nếu nguồn nhỏ hơn tablet -> **không upscale vô ích trước encoder** (giữ nguyên độ phân giải nguồn và báo rõ trên bảng chẩn đoán).
  2. **`Original Source`**: Giữ nguyên 1:1 độ phân giải nguồn Windows (tới `2560x1600`+) nếu Encoder/Decoder phần cứng hỗ trợ.
  3. **`Auto Fit`**: Bỏ trần ngầm `1920x1200`; chỉ giới hạn theo màn hình tablet thực tế (nếu đã kết nối) và trần phần cứng Encoder/Decoder mà không bao giờ upscale vượt nguồn.
  4. **`Custom`**: Đầy đủ `2560x1600`, `2304x1440`, `1920x1200`, `1920x1080`, `1680x1050`, `1600x900`, `1340x800`, `1280x800`, `1280x720` kèm cơ chế fallback tự động và thông báo nguyên nhân rõ ràng nếu phần cứng không hỗ trợ.

### 3.2. Bộ lọc Scaling & Chuyển màu BT.709 Studio Range (`BgraToNv12Converter`)
- **Bypass 1:1 Spatial Filter**: Khi `srcWidth == activeW && srcHeight == activeH`, bỏ qua 100% phép nội suy không gian (`0.56 – 1.93 ms/frame`), giữ nguyên tuyệt đối đường kẻ `1px` và bàn cờ `1x1 pixel`.
- **2-Pass Separable 1-Byte Luma Clamped Catmull-Rom Bicubic** (`AutoAdaptive` khi tỷ lệ `> 0.52x`) & **Subpixel Area/Box Resampling** (khi thu nhỏ sâu `<= 0.52x`):
  - Căn tâm điểm ảnh chuẩn `(d + 0.5) * scale - 0.5` và **kẹp biên lân cận cục bộ `[min..max]`** trên cả hai lượt ngang/dọc, giữ nét chữ mảnh tiếng Việt / UI Figma sắc cạnh hơn Bilinear mà **triệt tiêu 100% hiện tượng quầng trắng (halo/ringing)** quanh chữ đen.
- **Ma trận BT.709 Studio Range (`16..235`) Cân bằng Trắng Tuyệt đối**:
  - Sửa hệ số `Cb` thành `-26*R - 86*G + 112*B` (tổng bằng `0`, trắng tinh `(255,255,255)` ra đúng `Y=235, Cb=128, Cr=128`, đen `(0,0,0)` ra đúng `Y=16, Cb=128, Cr=128`).
  - Gắn tường minh `MF_MT_YUV_MATRIX = MFVideoTransferMatrix_BT709 (1)` + `MF_MT_VIDEO_NOMINAL_RANGE = MFNominalRange_16_235 (2)` trên Windows và `KEY_COLOR_STANDARD = COLOR_STANDARD_BT709` + `KEY_COLOR_RANGE = COLOR_RANGE_LIMITED` trên Android `MediaFormat` để không bị xám chữ đen hoặc kẹp cháy nền trắng.
- **Optional Edge-Guarded Luma Sharpening (`Off` mặc định / `Low` / `Medium` / `High`)**: Chỉ tác động trên mặt phẳng độ sáng `Y` với ngưỡng chống nhiễu nền phẳng (`|diff| <= 2`) và chống halo, không làm lệch màu icon.

### 3.3. H.264 High Profile (`100`), Post-Motion Quality Settling & Exact Integer-Pixel `SurfaceView`
- **H.264 High Profile (`eAVEncH264VProfile_High = 100`)**: Bật biến đổi `8x8 DCT` và ma trận lượng tử hóa thích ứng của chuẩn High Profile (tự động fallback nếu MFT không hỗ trợ) kèm trình đọc SPS thực tế (`High@L4.0`, `High@L5.0`, `High@L5.1`) và dải lựa chọn Bitrate `5 .. 50 Mbps` (khuyên dùng `25 Mbps` cho Tab S9 FE `2304x1440` và `15 Mbps` cho Tab A9 `1340x800` USB 2.0).
- **Post-Motion Quality Settling trong `Adaptive FPS`**: Ngay khi người dùng ngừng cuộn nhanh, `VideoStreamingCoordinator` phát bổ sung **2 khung P-frame làm nét hậu chuyển động** (cách nhau `36 ms`) trước khi nghỉ về `0–2 FPS`, xóa sạch hiện tượng giữ lại khung hình có QP thô sau khi cuộn mà không cần spam IDR keyframe.
- **Exact Physical-Pixel `SurfaceView` (`ExactPixelAspectFrameLayout`)**: Thay thế phép nhân `Dp` số thực của Jetpack Compose bằng phép đo số nguyên pixel vật lý trong `onMeasure` (chốt khớp `availW x availH` khi sai lệch `<= 1 px`), đảm bảo luồng `2304x1440` trên màn `2304x1440` đạt đúng `SurfaceView = 2304x1440` (`0` SurfaceFlinger scaling).

### 3.4. Đánh giá YUV 4:2:0, ClearType & Định hướng HEVC / YUV 4:4:4 Tương lai
- **Giới hạn vật lý của H.264 NV12 (`YUV 4:2:0`) đối với ClearType**: Vì kênh màu `Cb/Cr` có độ phân giải bằng 1/2 chiều ngang và 1/2 chiều dọc so với kênh sáng `Y`, văn bản nhỏ có màu rực (đỏ tươi trên nền xanh/đen) hoặc rìa subpixel RGB của Windows ClearType sẽ có độ sắc biên màu thấp hơn văn bản đen-trắng (vốn nằm hoàn toàn trên kênh `Y` full-resolution). Tuy nhiên, khi đạt **Pixel Mapping 1:1 trên kênh Luma `Y`** (ví dụ Dummy Plug đặt ở `2304x1440` hoặc `2560x1600 -> 2304x1440` Bicubic), `95%+` giao diện làm việc thực tế (văn bản đen/xám trên nền sáng, trắng trên nền tối, đường kẻ 1px, khung Figma/Chrome) đã đạt độ sắc nét rất cao với độ tương thích phần cứng 100% trên cả NVIDIA, AMD, Exynos (Tab S9 FE) và Helio G99 (Tab A9).
- **Đánh giá HEVC (`H.265`) & `YUV 4:4:4`**:
  - `YUV 4:4:4` không được hỗ trợ phổ biến trên bộ giải mã phần cứng `MediaCodec` của các dòng tablet tầm trung Android (`c2.exynos.h264.decoder` / MediaTek), nếu rơi về giải mã phần mềm ở `2304x1440 @ 60 FPS` sẽ tăng mạnh độ trễ và nhiệt độ pin.
  - `HEVC Main Profile (4:2:0)` có thể giảm ~25% bitrate ở `2304x1440`, nhưng trên băng thông USB thực tế (`~150 Mbps`) H.264 High Profile ở `25–30 Mbps` chỉ chiếm `< 20%` dung lượng đường truyền với độ trễ giải mã thấp và ổn định nhất. Do đó dự án giữ **H.264 High Profile NV12 BT.709** làm chuẩn mặc định cho `v0.7.0`.
