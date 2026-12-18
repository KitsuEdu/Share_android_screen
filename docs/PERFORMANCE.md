# Ngân sách Hiệu năng và Kết quả Đo Thực tế (PERFORMANCE)

## 1. Phân biệt Rạch ròi Các Thành phần Độ trễ & FPS

1. **USB Transport RTT (`PING`/`PONG`)**: Thời gian khứ hồi gói điều khiển 8-byte qua `127.0.0.1` <-> `adb reverse` <-> USB Bulk Endpoint (đo được `~2.15 – 5.75 ms` khi đường truyền thoáng). **Tuyệt đối không** dùng con số RTT này làm End-to-End Display Latency.
2. **Các giai đoạn FPS tách biệt**:
   - **Configured FPS**: Tốc độ khung hình mục tiêu người dùng chọn (`15 / 30 / 60 FPS`).
   - **Captured FPS**: Số khung hình mới thu được từ DXGI Desktop Duplication / Window / Pattern mỗi giây.
   - **Encoded / Output FPS**: Số H.264 Access Units thực tế xuất ra từ Hardware Encoder và đưa xuống kênh USB mỗi giây.
   - **Received FPS**: Số gói `VIDEO_FRAME` Android đọc được từ socket USB mỗi giây.
   - **Decoded FPS**: Số khung hình `MediaCodec` (`c2.exynos.h264.decoder`) giải mã xong tại `dequeueOutputBuffer`.
   - **Presented / Rendered FPS**: Số khung hình thực sự được trình chiếu lên tấm nền màn hình Android đo qua phần cứng **`MediaCodec.OnFrameRenderedListener`**.
3. **Independent Cursor Update Rate (`CursorHz`)**: Tần số cập nhật con trỏ chuột độc lập qua kênh nhị phân ưu tiên 49-byte (`~166.4 Hz`, tức `~6.0 ms/nhịp`), tách rời hoàn toàn khỏi thời gian nén/giải mã video H.264.
4. **End-to-End Glass-to-Glass Display Latency**: Do đồng hồ hệ thống giữa Windows và Android chưa đồng bộ sub-millisecond và chưa dùng camera tốc độ cao bên ngoài quay trực tiếp hai màn hình cùng lúc, chỉ số kính-tới-kính tuyệt đối được ghi nhận trung thực là **`NOT MEASURED`** (ước tính tổng thời gian xử lý nội bộ các tầng `Capture 0.08 ms + GPU Scale/CSC 0.15 ms + Encode 6.99 ms + USB ~2 ms + Decode 14.80 ms + VSync ~8–11 ms` đã giảm mạnh so với kiến trúc cũ `~45–60 ms`).

---

## 2. Báo cáo So sánh Trước và Sau Tối ưu (Task 05A — `v0.4.0` vs `v0.5.0`)

*Môi trường đo trực tiếp qua cáp USB: **Environment A (Office PC)** — AMD Ryzen 7 5700G (`32 GB RAM`, `AMD Radeon Graphics WDDM 3.1`, màn hình chính `1920x1080 @ 60 Hz`) <-> `127.0.0.1:38451` (`ADB Reverse`) <-> **Samsung Galaxy Tab S9 FE** (`SM-X510`, Android 16 / API 36, `2304x1440 @ 90 Hz`, Hardware Decoder `c2.exynos.h264.decoder`). Mọi bài đo tự động đều dùng nguồn khung hình tổng hợp `1920x1080` an toàn 100%, không chụp nội dung màn hình công ty.*

### 2.1. Bảng So sánh Before vs After — Cấu hình Mục tiêu `1920x1080 -> 1340x800 @ 60 FPS (15 Mbps)`

| Metric | Before (`v0.4.0` Baseline) | After (`v0.5.0` GPU Zero-Readback + QoS) | Improvement |
|---|---|---|---|
| **Capture FPS (Windows)** | `31.1 FPS` (`30.4 – 32.1`) | **`60.5 FPS`** (`60.2 – 60.7`) | **`+94.5%` (Đạt chuẩn 60 Hz)** |
| **Encoder / Output FPS (Windows)** | `31.1 FPS` | **`60.5 FPS`** | **`+94.5%` (Xóa bỏ trần 31 FPS)** |
| **Received FPS (Android USB)** | `30.1 FPS` (`29.4 – 31.2`) | **`60.2 FPS`** (`58.4 – 61.6`) | **`+100.0%`** |
| **Presented / Rendered FPS (`OnFrameRendered`)** | `30.1 FPS` *(chỉ đo `releaseOutputBuffer`)* | **`59.8 FPS`** *(đo phần cứng `OnFrameRenderedListener`)* | **`+98.7%` (Mượt 60 FPS thật)** |
| **Capture Time (Windows)** | `3.12 ms` *(CPU Staging Readback)* | **`0.08 ms`** *(D3D11 VRAM Texture Ring)* | **Nhanh gấp `39x` (`-97.4%`)** |
| **Scaling + Color Conversion (`BGRA -> NV12`)** | `1.83 ms` (`P95 3.65 ms`, CPU Bilinear) | **`0.15 ms`** *(D3D11 Hardware VideoProcessor)* | **Nhanh gấp `12.2x` (`-91.8%`)** |
| **H.264 Hardware Encode Latency (`AMDh264Encoder`)** | `29.70 ms` *(bị kẹt EcoQoS IgnoreTimerRes)* | **`6.99 ms`** *(Dedicated MTA + MMCSS + No-Throttling)* | **Giảm `4.25x` (`-76.5%`)** |
| **Android `MediaCodec` Decode Latency** | `19.80 ms` (`14.66 – 25.32 ms`) | **`14.80 ms`** (`12.49 – 16.62 ms`) | **Giảm `5.00 ms` (`-25.3%`)** |
| **Frame Interval P50 / P95 / P99 (Windows Output)** | `~31.5 ms / ~33.8 ms / ~35.9 ms` | **`16.64 ms / 18.72 ms / 19.12 ms`** | **Bám sát chu kỳ lý thuyết `16.67 ms`** |
| **Frame Interval P95 (Android `90 Hz` Panel)** | `NOT MEASURED` | **`37.10 ms`** *(nhịp 3:2 VSync `90 Hz`; hỗ trợ khóa `60 Hz`)* | Đo thực tế từ SurfaceFlinger |
| **Queue Depth (Windows Raw / USB / Android)** | `1 – 2` / `Max 3` / `Max 6` | **`0 – 1` (Raw slot=1, USB=0..1, Android=0)** | **Triệt tiêu tích lũy frame cũ** |
| **Cập nhật Con trỏ Chuột (Cursor Channel)** | `31.1 Hz` *(ghép cứng vào video H.264)* | **`166.4 Hz` (`~6.0 ms/nhịp`, kênh ưu tiên 49B)** | **Nhanh gấp `5.3x`, tách khỏi trễ video** |
| **Cấp phát Bộ nhớ Động / Frame (.NET GC)** | `68.9 KB / frame` | **`8.5 KB / frame`** (`ArrayPool<byte>` + COM reuse) | **Giảm `87.7%` áp lực GC** |
| **CPU Usage (Windows Host Process)** | `3.2% – 13.9%` | **`0.9%`** (`0.4% – 1.7%`) | **Giảm > `70%` tải CPU** |
| **RAM Working Set (Windows / Android PSS)** | `164 – 182 MB` / `140.4 MB` | **`80.4 MB` / `138.5 MB`** | **Giảm > `50%` RAM Windows Host** |

---

### 2.2. Kết quả Đối chiếu ở Các Kịch bản Khác (`v0.5.0`)

1. **Cấu hình Full HD `1920x1080 -> 1920x1080 @ 60 FPS (15 Mbps, GPU Zero-Readback)`**:
   - **Trước tối ưu (`v0.4.0`)**: `Output FPS = 31.2 FPS`, `Capture = 3.10 ms`, `CSC = 0.95 ms`, `Encode = 29.90 ms`, `Android Rendered = 30.1 FPS`.
   - **Sau tối ưu (`v0.5.0`)**:
     - Windows Host: **`60.4 FPS` ổn định** (`60.3 – 60.5 FPS`), `Capture = 0.08 ms`, `D3D11 VideoProcessor CSC = 0.12 ms`, `Encode = 7.39 ms`, `Interval P50 = 16.77 ms / P95 = 18.47 ms`, `CPU = 0.7%`, `RAM = 85.2 MB`, `Cursor = 166.3 Hz`.
     - Android Tab S9 FE: `Received = 59.7 FPS`, **`Rendered = 60.0 – 60.3 FPS`** ở trạng thái ổn định (`t+3s..t+6s`), `Decode = 16.57 ms`, `Queue = 0`.
2. **Chế độ `Adaptive FPS` (Chuyển động `60 FPS` -> Desktop Đứng yên + Chỉ Di chuyển Chuột)**:
   - Khi có chuyển động: Đạt ngay **`60.5 FPS`** (`Encode = 6.38 – 6.60 ms`, `Interval P50 = 16.64 ms`).
   - Khi màn hình desktop đứng yên và người dùng chỉ rê chuột:
     - Luồng Video H.264 tự hạ ngay về **`Capture = 0.0 FPS` / `Keep-alive = 2.0 FPS` (`0.98 Mbps`)**, **`CPU Windows Host = 0.0% – 0.4%`**.
     - Kênh **Independent Cursor** vẫn duy trì **`166.0 Hz` (`~6 ms`)** mượt tức thì mà không cần mã hóa lại khung hình 1080p!
     - Ngay khi có frame desktop mới, `AutoResetEvent` đánh thức luồng Encode trong **`< 0.1 ms`** lên lại `60 FPS` không trễ nhịp đầu.
3. **Nhánh Dự phòng `CPU Fallback` (`BgraToNv12Converter` Bilinear + 4-Slot Pooled `IMFSample` — Đang Kích hoạt Mặc định trong `v0.5.1`)**:
   - Trong `Task 05A.1` (`v0.5.1`), do nhánh chia sẻ trực tiếp cùng một `ID3D11Device` giữa luồng Capture `CopyResource` và các luồng C++ nội bộ của `AMDh264Encoder` gây xung đột bộ nhớ native (`BUG-012`: `0xC0000005` / `0xC0000374`), cờ `EnableExperimentalGpuZeroReadback` đã được đặt mặc định về `false` (**`PENDING FIX`**).
   - Nhờ giữ nguyên toàn bộ bộ điều nhịp `60 FPS` High-Res Waitable Timer, tắt `IgnoreTimerResolution`, `Dedicated MTA + MMCSS`, kênh **Independent Cursor `165 Hz`** và **Adaptive FPS**, đường ống an toàn `CPU Staging + Bilinear BT.709 (4-Slot Ring) -> Hardware AMDh264Encoder` vẫn đạt chuẩn **`60.1 – 61.1 FPS` thực tế trên Samsung Galaxy Tab S9 FE** (`Capture = ~2.8 ms`, `CPU Bilinear CSC = ~1.7 – 3.2 ms`, `Encode = ~6.1 – 8.2 ms`, `0` crash qua nhiều chu kỳ Start/Stop liên tiếp).
   - Người dùng đã trực tiếp nghiệm thu trên desktop thực tế (kể cả khi phát video YouTube 4K), đánh giá độ mượt đạt **~99% so với màn hình vật lý** với mức tải **CPU đỉnh ~`6.5%`** và **RAM Windows Host ~`173.6 MB`**.
4. **Kiểm chứng Không Hồi quy Hiệu năng sau khi Bổ sung Hệ thống Cảm ứng Đa điểm (`v0.6.0` — Task 06)**:
   - Đường ống truyền video và con trỏ chuột độc lập `v0.5.1-stable-baseline` được giữ nguyên 100% (`EnableExperimentalGpuZeroReadback = false`).
   - Toàn bộ gói điều khiển cảm ứng (`TOUCH_FRAME` nhị phân `22B + N*18B`) và bàn di chuột (`MOUSE_MOVE` `28B`, `MOUSE_BUTTON` `22B`, `MOUSE_SCROLL` `28B`) đi qua luồng I/O tách biệt có gộp trạng thái `MOVE` (`Coalescing`), chiếm băng thông không đáng kể (`< 0.08 Mbps` ngay cả khi vuốt đa điểm ở `120–240 Hz`).
   - Kết quả đo trực tiếp qua cáp USB với **Samsung Galaxy Tab S9 FE (`SM-X510`, APK `v0.6.0`)** ở cấu hình `1920x1080 -> 1340x800 @ 60 FPS (15 Mbps)`:
     - Windows Host: **`Output FPS = 60.1 FPS`**, `Video Queue Depth = 1`, `CPU = 13.1%` (khi chạy nguồn Test Pattern tự vẽ 1080p) / `~1–6.5%` (DXGI Desktop), `0` crash.
     - Android Tab S9 FE: **`Received = 62.1 FPS` / `Decoded = 60.1 FPS` / `Rendered = 60.1 FPS`** (`c2.exynos.h264.decoder`, `RAM PSS = 151.1 MB`).
5. **So sánh Hiệu năng Trước và Sau `Task 06A` (`v0.6.0` vs `v0.6.1` — Clean Fullscreen & Touch Stability Stress Test)**:
   - Sau khi thực hiện liên tiếp **20 chu kỳ Home -> Resume + 20 chu kỳ Recent Apps -> Resume + 10 chu kỳ Stop/Start Streaming đổi độ phân giải** trên thiết bị thật **Samsung Galaxy Tab S9 FE (`SM-X510`, APK `v0.6.1`)** với nguồn tổng hợp `1340x800 @ 60 FPS`:

| Chỉ số | Trước (`v0.6.0`) | Sau (`v0.6.1` sau 50 chu kỳ stress test) | Đánh giá |
|---|---|---|---|
| **Windows Encoded / Output FPS** | `60.1 FPS` | **`61.1 FPS`** | Giữ nguyên chuẩn 60 FPS, không hồi quy |
| **Android Rendered FPS (`OnFrameRendered`)** | `60.1 FPS` | **`59.1 – 60.1 FPS`** | Mượt ổn định sau 50 lần chuyển trạng thái |
| **CPU Windows Host (Test Pattern `1340x800 @ 60 FPS`)** | `~7.5 – 13.1%` | **`7.2%`** *(DXGI Desktop giữ nguyên ~`1–6.5%`)* | Không tăng tải CPU |
| **RAM Working Set (Windows / Android PSS)** | `151 – 173.6 MB` / `151.1 MB` | **`127.1 MB` / `153.1 MB`** | Không rò rỉ bộ nhớ (Zero memory leak) |
| **Khôi phục Cảm ứng sau App Resume (`Home` / `Recents`)** | `0/20` *(mất cảm ứng do `NOT_STREAMING`)* | **`20/20` Home + `20/20` Recents (`100%`)** | Khắc phục triệt để `BUG-03` |
| **Sự kiện quan trọng bị rơi / Lỗi tiêm (`100` lượt vuốt)** | `MOVE` trung gian bị ghi đè đơn slot | **`DroppedCritical = 0` / `FailedInject = 0`** | Bảo toàn quỹ đạo vuốt & vận tốc fling (`BUG-02`) |

---

## 3. Kiểm toán Thuộc tính Phần cứng `ICodecAPI` (`AMDh264Encoder`)

Kết quả truy vấn `ICodecAPI::IsSupported` & `SetValue` thực tế được ghi nhận tự động trong log phiên stream:
- `CODECAPI_AVLowLatencyMode = true`: **`Applied`**
- `CODECAPI_AVEncMPVDefaultBPictureCount = 0` (No B-frames): **`Applied`**
- `CODECAPI_AVEncCommonMeanBitRate = 15,000,000`: **`Applied`**
- `CODECAPI_AVEncVideoForceKeyFrame = 1` (IDR on-demand): **`Applied`**
- `CODECAPI_AVEncCommonRateControlMode = CBR (0)`: **`Unsupported`** *(driver AMF điều tiết bitrate qua `MF_MT_AVG_BITRATE` + `MeanBitRate`)*
- *Lưu ý thực nghiệm*: Thuộc tính `CODECAPI_AVEncCommonQualityVsSpeed = 0` và `CODECAPI_AVScenarioInfo = DisplayRemoting (1)` **không được bật** trên `AMDh264Encoder` vì đo đạc thực tế cho thấy chúng kích hoạt bộ lập lịch nội bộ ~30 ms của driver AMD thay vì nhánh 6.9 ms.
