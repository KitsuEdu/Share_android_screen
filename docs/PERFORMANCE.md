# Báo cáo Hiệu năng & Độ ổn định Dài hạn — WiredScreen (`v0.11.0` / Task 11.1)

## 1. Cấu hình phần cứng thực tế
- **OS**: Microsoft Windows 11 Pro (Build 26300, 64-bit)
- **CPU**: Intel Core i5-12400F (6 nhân / 12 luồng)
- **GPU**: NVIDIA GeForce RTX 4060 (Driver `32.0.16.1088`)
- **Màn hình**: `\\.\DISPLAY3` (Primary, `1920×1080`), `\\.\DISPLAY1` (`1920×1080`), `\\.\DISPLAY2` (UGREEN Dummy Plug, `1920×1200@60Hz`)
- **Tablet**: Samsung Galaxy Tab S9 FE (`SM-X510`, kết nối USB)
- **Cấu hình giữ nguyên**: `SchemaVersion=3`, `AutoPresentOnUsb=False`, `Fps=60`, `Bitrate=25 Mbps`, `AdaptiveFps=True`, `SharpeningEnabled=False`, `DirectTouch`

## 2. Dữ liệu thô cục bộ (CSV / JSON)
Lưu tại `%LOCALAPPDATA%\WiredScreen\diagnostics\benchmarks\task11_1\`:
- `converter-v0103.json`, `converter-v0110.json`
- `adaptive-v0110.json`
- `leak20-v0110.json`
- `motion-v0103.json`, `motion-v0110.json`
- `host-B01_TRAY_IDLE_5M.{csv,json}`
- `host-B02_CONNECTED_IDLE_3M.{csv,json}`
- `host-B03_STATIC_STREAM_3M.{csv,json}`
- `host-B04_MOTION_STREAM_3M.{csv,json}`
- `host-B05_TRAY_STREAM_3M.{csv,json}`
- `host-B06_LONG_30M.{csv,json}`

## 3. So sánh A/B có kiểm soát (`v0.10.3` vs `v0.11.0`)

### 3.1. Controlled Motion Pipeline (`1920×1200@60fps`, `25 Mbps`, NVENC, `SyntheticTestPatternCapture`, 3 lần × `30s` warmup + `60s` đo)

| Run | `v0.10.3` CPU Avg / Med / P95 / WS / FPS / Conv / Enc / Drop | `v0.11.0` CPU Avg / Med / P95 / WS / FPS / Conv / Enc / Drop |
|---|---|---|
| **Run 1** | `14.25%` / `14.35%` / `16.85%` / `147.7 MB` / `60.9` / `1.65 ms` / `7.61 ms` / `117` | `13.03%` / `12.96%` / `15.58%` / `147.2 MB` / `60.8` / `2.24 ms` / `7.36 ms` / `11` |
| **Run 2** | `14.04%` / `13.91%` / `17.37%` / `168.3 MB` / `60.9` / `1.69 ms` / `8.10 ms` / `7` | `12.95%` / `12.71%` / `16.30%` / `167.4 MB` / `60.8` / `2.04 ms` / `7.77 ms` / `386` |
| **Run 3** | `14.04%` / `14.36%` / `16.37%` / `171.5 MB` / `61.0` / `2.26 ms` / `7.60 ms` / `5` | `12.26%` / `11.94%` / `15.53%` / `168.8 MB` / `60.8` / `1.64 ms` / `8.08 ms` / `164` |

| Chỉ số (Median 3 lần) | `v0.10.3` | `v0.11.0` | Chênh lệch | Kết luận |
|---|---:|---:|---:|---|
| **CPU Avg** | `14.04%` | **`12.95%`** | **`-1.09%` (`-7.8%`)** | **Cải thiện rõ rệt** (`MEASURED`) |
| **CPU Median** | `14.35%` | **`12.71%`** | **`-1.64%` (`-11.4%`)** | **Cải thiện rõ rệt** (`MEASURED`) |
| **CPU P95** | `16.85%` | **`15.58%`** | **`-1.27%` (`-7.5%`)** | **Cải thiện** (`MEASURED`) |
| **Working Set** | `168.3 MB` | `167.4 MB` | `-0.9 MB` | Tương đương |
| **Client Recv FPS** | `60.9` | `60.8` | `-0.1` | Giữ nguyên mục tiêu 60 FPS |
| **DroppedPreEncode (tự sinh)** | `5–117` (med `7`) | `11–386` (med `164`) | Tăng trên nguồn tự sinh | Cần theo dõi riêng trên nguồn DXGI VSync thực tế |

### 3.2. Micro-benchmark `BgraToNv12Converter` (`30` warmup + **`300` frame**, buffer đầu vào cố định)

| Độ phân giải | `v0.10.3` Avg / P95 / P99 / **Cpu/F** / Alloc/F | `v0.11.0` Avg / P95 / P99 / **Cpu/F** / Alloc/F | Chênh lệch Cpu/F & Wall Avg | SHA-256 Bit-Exact |
|---|---|---|---|---|
| **1340×800** | `1.058` / `2.037` / `2.473` / **`5.781 ms`** / `3777 B` | **`0.637`** / `1.254` / `1.866` / **`2.917 ms`** / `3257 B` | **CPU `-49.5%`**, **Wall `-39.8%`** | `70A7E533D1654854` ✅ |
| **1920×1200** | `1.720` / `2.986` / `3.501` / **`9.375 ms`** / `3654 B` | `1.816` / `3.635` / `4.537` / **`4.479 ms`** / `3191 B` | **CPU `-52.2%`**, Wall `+5.6%` | `AB15BE5CD6F6CEB0` ✅ |
| **2304×1440** | `2.349` / `5.057` / `5.671` / `7.188 ms` / `3540 B` | `2.330` / `4.700` / `5.340` / `9.635 ms` / `3421 B` | CPU `+34.0%`, Wall `-0.8%` | `D4CC85B086F9BAB8` ✅ |
| **2560×1600** | `2.781` / `5.195` / `6.041` / **`12.969 ms`** / `3755 B` | `3.555` / `6.408` / `6.985` / **`11.302 ms`** / `3337 B` | **CPU `-12.9%`**, Wall `+27.8%` | `1A043A3EB3A624C1` ✅ |

*Phân tích kỹ thuật*: giới hạn `Math.Clamp(Environment.ProcessorCount, 1, 8)` giúp **cắt một nửa tổng thời gian CPU & giảm ~450 B/frame allocation** ở `1340×800` và `1920×1200`, nhưng ở `2560×1600` chỉ tận dụng 8/12 luồng nên **Wall Avg tăng từ `2.781 → 3.555 ms`**. Đề xuất Task sau: thử bỏ trần `8` (dùng `ProcessorCount`) và đo lại ở `2560×1600`.

## 4. Benchmark các trạng thái Host thực tế (`v0.11.0`, đủ thời lượng)

| Kịch bản | Bắt đầu → Kết thúc | Thời lượng thực | Mẫu | CPU Avg | CPU P95 | WS Avg | Private Avg | GPU 3D | GPU Encode | GPU Copy |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| **B01 — Tray Idle** *(tablet cắm cáp, không mở phiên)* | `09:57:24 → 10:02:24` | `300.3 s` | `74` | **`0.05%`** | **`0.03%`** | `164.1 MB` | **`104.8 MB`** | **`0%`** | **`0%`** | **`0%`** |
| **B02 — Connected Idle** | `10:02:34 → 10:05:36` | `182.4 s` | `45` | **`0.12%`** | **`0.10%`** | `214.6 MB` | **`133.2 MB`** | **`0%`** | **`0%`** | **`0%`** |
| **B03 — Static Streaming** *(màn hình tĩnh sạch trên `DISPLAY2`)* | `10:05:43 → 10:08:45` | `182.4 s` | `45` | **`0.60%`** | **`1.03%`** | `288.1 MB` | **`269.1 MB`** | **`0%`** | **`0.99%`** | **`0.09%`** |
| **B04 — Motion Streaming** *(`1920×1200@60fps`, `DISPLAY2`)* | `10:08:54 → 10:11:57` | `183.3 s` | `45` | `7.55%` | `8.98%` | **`304.7 MB`** | `293.5 MB` | `5.66%` | `21.13%` | `3.02%` |
| **B05 — Tray Streaming** *(cùng nội dung B04, ẩn xuống Tray)* | `10:11:58 → 10:15:01` | `183.1 s` | `45` | `7.66%` | **`8.71%`** | **`304.8 MB`** | `295.0 MB` | `5.74%` | `22.30%` | `3.12%` |
| **B06 — Long Term `30m`** *(xem chi tiết mục 5)* | `10:15:34 → 10:45:38` | `1804.4 s` | `255` | `3.60%` | `8.05%` | `250.1 MB` | `215.4 MB` | `2.67%` | `11.14%` | `1.38%` |

## 5. Kết quả B06 (`30 phút`) — Ghi nhận trung thực
| Mốc thời gian | CPU | WS | Private | Threads | Handles | GPU Encode | Trạng thái |
|---|---:|---:|---:|---:|---:|---:|---|
| **Phút 0** | `14.57%` | `268.1 MB` | `255.9 MB` | `69` | `1285` | `21.89%` | Đang streaming |
| **Phút 5** | `6.56%` | `268.2 MB` | `258.7 MB` | `61` | `1263` | `29.09%` | Đang streaming |
| **Phút 10** | `8.05%` | `268.6 MB` | `259.6 MB` | `59` | `1299` | `21.74%` | Đang streaming |
| **Phút 15** | `7.25%` | `272.9 MB` | `264.0 MB` | `60` | `1330` | `15.08%` | Đang streaming |
| **Phút 20** | **`0.04%`** | **`228.8 MB`** | **`166.1 MB`** | **`23`** | **`994`** | **`0%`** | Đã tự dừng sạch sau Lock Screen (`10:30:52`) |
| **Phút 25** | **`0%`** | `229.5 MB` | `166.6 MB` | `22` | `997` | **`0%`** | Idle sạch |
| **Phút 30** | **`0%`** | `227.8 MB` | `168.5 MB` | `22` | `981` | **`0%`** | Idle sạch |

*Nguyên nhân dừng ở `10:30:52` (phút `15m19s`)* — xác nhận từ `host-streaming-stages.log`:
- Windows tự khóa màn hình / Secure Desktop khiến `DXGI DuplicateOutput` trả `0x80070005` (`E_ACCESSDENIED`).
- **Hành vi thực tế**: WiredScreen **không crash**, tự gọi `StopStreamingAsync("Dừng do lỗi thu/phát hình")`, giải phóng `60→22` threads, `1330→981` handles, `264→166.1 MB` Private, GPU `0%`, CPU `0%`.
- **Phân loại**: **`PARTIAL`** cho 30 phút streaming liên tục không gián đoạn (15m19s streaming + 14m41s idle sau Lock Screen); để nghiệm thu đủ 30 phút active streaming cần tạm tắt auto-lock Windows trong lúc đo.

## 6. Kiểm tra Memory Leak — 20 chu kỳ Start/Stop full pipeline (`NO GC.Collect()`)
| Cycle | WS | Private | Managed Heap *(no GC)* | Threads | Handles | GPU Ded / Shr | GC (0/1/2) |
|---|---:|---:|---:|---:|---:|---:|---|
| **C01** | `90.0 MB` | `83.7 MB` | `14.02 MB` | `29` | `533` | `0 / 0 MB` | `1 / 1 / 1` |
| **C05** | `118.6 MB` | `104.7 MB` | `14.51 MB` | `30` | `552` | `0 / 0 MB` | `2 / 2 / 2` |
| **C10** | `129.7 MB` | `115.0 MB` | `16.52 MB` | `30` | `556` | `0 / 0 MB` | `8 / 7 / 7` |
| **C15** | `102.0 MB` | `69.3 MB` | `14.57 MB` | `30` | `565` | `0 / 0 MB` | `13 / 12 / 12` |
| **C20** | `115.6 MB` | `99.6 MB` | **`14.82 MB`** | **`30`** | `568` | **`0 / 0 MB`** | `19 / 18 / 17` |

- **Managed Heap**: `+0.80 MB` sau 20 chu kỳ (không rò rỉ managed).
- **Threads**: `29 → 30` (không rò rỉ thread).
- **GPU VRAM sau Stop**: `0 / 0 MB` (giải phóng sạch).
- **Handles**: `533 → 568` (`+35` sau 20 chu kỳ, tốc độ giảm dần `+19 → +4 → +9 → +3` — cần theo dõi nếu có rò rỉ driver/event nhỏ ở chuỗi dài hơn).

## 7. Kiểm tra Adaptive FPS (`adaptive-v0110.json`)
- **Static**: `1.67 fps` (`~0 Mbps`).
- **Wakeup Latency (Static → Motion)**: **`41.21 ms`** (không black screen, không cần di chuột).
- **Motion**: `54.4 fps`.

## 8. Quy trình đo Game (`G01–G06`) — `PENDING USER VERIFICATION`
Để người dùng tự nghiệm thu game thật (giữ cùng cảnh, FPS cap, độ phân giải, lặp 3 lần mỗi trạng thái): chạy [benchmark-performance.ps1](file:///g:/Work/Share_android_screen/scripts/diagnostics/benchmark-performance.ps1) cho `G01` (không chạy Host, UGREEN off) → `G02` (Host ở Tray) → `G03` (UGREEN on, chưa stream) → `G04` (stream tĩnh) → `G05` (stream chuyển động) → `G06` (stream + video trình duyệt).

---

## 9. Kết quả Xác minh Cuối cùng — TASK 11.2 (`v0.11.0`)

Dữ liệu thô lưu tại `%LOCALAPPDATA%\WiredScreen\diagnostics\benchmarks\task11_2\`. Không sửa production pipeline.

### 9.1. High-Resolution Converter Regression (`converter5-stripes.json`, 5 lần × 300 frame, khớp `SHA-256` 100%) — **`PASS`**
| Độ phân giải | `Prod (8 dải)` Median Avg (Range) | P95 | Cpu/F | `Proto (12 dải)` Median Avg | Cpu/F | Kết luận |
|---|---:|---:|---:|---:|---:|---|
| **1340×800** | `0.411 ms` (`0.390–0.432`) | `0.460 ms` | **`2.656 ms`** | `0.335 ms` | `2.812 ms` | **`PASS`** |
| **1920×1200** | `0.808 ms` (`0.802–1.067`) | `0.890 ms` | **`5.365 ms`** | `0.636 ms` | `5.365 ms` | **`PASS`** |
| **2304×1440** | `1.184 ms` (`1.178–1.200`) | `1.327 ms` | **`7.865 ms`** | `0.921 ms` | `8.333 ms` | **`PASS`** |
| **2560×1600** | **`1.589 ms`** (`1.500–1.817`) | `2.036 ms` | **`10.365 ms`** | `1.717 ms` | `10.833 ms` | **`PASS`** *(bác bỏ nghi vấn regression)* |

### 9.2. Memory Leak — 100 chu kỳ Start/Stop full NVENC pipeline (`leak100.json`, **NO `GC.Collect()`**) — **`PASS`**
| Cycle | WS | Private | Managed Heap *(no GC)* | Threads | Handles | GDI / USER | GPU Ded/Shr |
|---|---:|---:|---:|---:|---:|---:|---:|
| **C001** | `85.1 MB` | `80.1 MB` | `13.56 MB` | `29` | `533` | `1 / 4` | `0 / 0 MB` |
| **C010** | `131.3 MB` | `117.1 MB` | `14.11 MB` | `31` | `554` | `1 / 12` | `0 / 0 MB` |
| **C030** | `121.8 MB` | `86.3 MB` | `14.40 MB` | `32` | `570` | `1 / 16` | `0 / 0 MB` |
| **C060** | `132.0 MB` | `111.4 MB` | `14.54 MB` | `32` | `571` | `1 / 16` | `0 / 0 MB` |
| **C100** | `129.5 MB` | `97.3 MB` | **`14.49 MB`** | **`32`** | **`572`** | **`1 / 16`** | **`0 / 0 MB`** |

- Từ `C030 → C100` (70 chu kỳ sau warmup): Handles **`+2`** (`570 → 572`), GDI **`1 → 1`**, USER **`16 → 16`**, Threads **`32 → 32`**, Heap **`+0.09 MB`**, GPU VRAM **`0 / 0 MB`** → **chứng minh `+37` handles ở `C001 → C030` là cache khởi tạo 1 lần, không phải leak.**

### 9.3. Frame Pacing & `DroppedPreEncode` (`pacing-*.json`, `30s` warmup + `60s` đo) — **`PASS`**
| Cấu hình | FPS nhận | DroppedPreEncode (%) | Avg | Med | P95 | P99 | Max | `>20ms` | `>33.3ms` | `>50ms` | `>100ms` |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| **`1340×800@60`** | **`60.00`** | **`0` (`0.00%`)** | `16.67` | `16.70` | `18.75` | `20.81` | `31.18 ms` | `63` | **`0`** | **`0`** | **`0`** |
| **`1920×1200@60` (R1)** | **`60.00`** | `1` (`0.03%`) | `16.67` | `16.66` | `18.40` | `19.68` | `25.76 ms` | `24` | **`0`** | **`0`** | **`0`** |
| **`1920×1200@60` (R2)** | **`59.98`** | `5` (`0.14%`) | `16.67` | `16.67` | `18.16` | `19.27` | `30.81 ms` | `15` | **`0`** | **`0`** | **`0`** |
| **`1920×1200@60` (R3)** | **`60.00`** | `10` (`0.28%`) | `16.67` | `16.67` | `17.54` | `18.41` | `24.94 ms` | `12` | **`0`** | **`0`** | **`0`** |
| **`2304×1440@60`** | **`59.93`** | `342` (`8.69%`) | `16.68` | `16.66` | `18.28` | `19.88` | `25.11 ms` | `30` | **`0`** | **`0`** | **`0`** |

- **Nguyên nhân `DroppedPreEncode` đã xác minh**: `VideoStreamingCoordinator.cs:872` cộng gộp `staleRawDrops` (ghi đè chủ động **Latest-Frame-Wins** để giữ độ trễ thấp) + `droppedTransportBackpressure`. Ở cả 3 độ phân giải không có **bất kỳ frame nào `>33.3 ms`, `>50 ms`, `>100 ms`** (`1920×1200@60` chỉ drop `0.03–0.28%`).

### 9.4. Adaptive FPS (`adaptive50.json`, 50 lần chuyển `Static → Motion → Static`) — **`PASS`**
- **Wakeup Latency**: Avg `52.21 ms` | **P50 `40.80 ms`** | **P95 `54.57 ms`** | P99/Max `359.96 ms` (1 outlier).
- **Phục hồi FPS**: `100ms = 36.4` → `500ms = 54.7` → `1000ms = 57.2 fps` (ổn định `58–59 fps`).
- *Nguyên nhân `54.4 fps` ở Task 11.1*: do `Thread.Sleep(14–16ms)` bên trong capture giả lập `AdaptiveTestCapture` (nguồn 60 FPS thật đạt `60.00 FPS`).

### 9.5. Kết luận chốt phiên bản
- **Đủ điều kiện chốt `v0.11.0`?** **CÓ** (`PASS` toàn bộ: Converter, 100-cycle Zero Leak, Frame Pacing, Adaptive FPS, Controlled Motion A/B, B01–B05).
- **Có cần `v0.11.1` trước Task 12?** **KHÔNG bắt buộc.** (Có thể ghi nhận nhỏ cho Task sau: tách `StaleRawOverwrites` khỏi `TransportBackpressureDrops` trong telemetry.)
- **Còn `PENDING USER VERIFICATION`**: `B06` full `30 phút` active streaming không bị Windows Lock Screen (cần người dùng giữ phiên Windows mở khóa) và benchmark game `G01–G06`.

---

## 10. Định nghĩa Bộ đếm Drop & Diagnostics (`v1.0.0-rc1` / Task 12)

Từ `v1.0.0-rc1`, `HostStreamStatistics` tách riêng các bộ đếm drop (không thay đổi pipeline, giữ `DroppedPreEncodeFrames` để tương thích ngược):

| Chỉ số | Nguồn / Tầng | Ý nghĩa kỹ thuật | Có phải lỗi USB? |
|---|---|---|---|
| **`StaleRawOverwrites`** | Pre-encode (`Latest-Frame-Wins`) | Khung hình thô mới ghi đè khung thô cũ chưa kịp encode nhằm giữ độ trễ thấp nhất khi nguồn phát nhanh hơn encoder. | **Không** (hành vi giảm latency chủ động). |
| **`TransportBackpressureDrops`** | Pre-encode / Transport gate | Khung hình bị bỏ qua do hàng đợi gửi USB đang đầy / quá tải băng thông. | Có thể là tín hiệu nghẽn USB. |
| **`EncoderDrops`** | Hardware/Software H.264 Encoder | Khung hình bị encoder bỏ qua hoặc không xuất ra sample hợp lệ (hiện báo `0` trên nhánh bình thường). | **Không** (phía encoder GPU/CPU). |
| **`DecoderDrops`** *(Client telemetry, dự phòng)* | Android `MediaCodec` | Khung hình bị decoder bỏ qua khi giải mã trễ. | **Không** (phía tablet). |
| **`PresentationDrops`** *(Client telemetry, dự phòng)* | Android `SurfaceView` | Khung hình đã giải mã nhưng không kịp trình chiếu đúng VSync. | **Không** (phía hiển thị tablet). |

Báo cáo chẩn đoán ẩn danh (`CopySanitizedReportAsync`) hiển thị tách biệt `StaleRawOverwrites`, `TransportBackpressureDrops`, `EncoderDrops` và `DroppedPreEncodeFrames`.
