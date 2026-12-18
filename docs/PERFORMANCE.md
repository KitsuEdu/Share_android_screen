# Ngân sách Hiệu năng và Kết quả Đo Thực tế (PERFORMANCE)

## 1. Phân biệt Các Thành phần Độ trễ (Latency Breakdown)

1. **USB Transport RTT (`PING`/`PONG`)**: Thời gian khứ hồi gói điều khiển qua `127.0.0.1` <-> `adb reverse` <-> USB Bulk Endpoint (đo được `~2.15 – 4.73 ms` trong khi đang truyền video trực tiếp). **Tuyệt đối không** gọi con số này là độ trễ hiển thị đầu-cuối.
2. **Capture + Color Space Conversion Time**: Thời gian thu khung hình BGRA32 từ nguồn hiển thị.
3. **Hardware Video Encoding Time**: Thời gian chuyển đổi `BGRA -> NV12 (BT.709)` + nén phần cứng H.264 (`AMDh264Encoder` / `NVENC`) xuất ra gói Annex-B NAL.
4. **Hardware Video Decoding Time**: Thời gian từ lúc `queueInputBuffer` tới lúc `dequeueOutputBuffer` trên Android `MediaCodec` (`c2.exynos.h264.decoder`).
5. **End-to-End Display Latency**: Tổng thời gian từ lúc pixel thay đổi trên Windows tới lúc tấm nền màn hình tablet phát sáng *(do đồng hồ hệ thống giữa Windows và Android chưa đồng bộ chuẩn sub-millisecond nên không được trừ trực tiếp hai timestamp khác máy; sẽ đo khách quan bằng đồng hồ mili-giây trên màn hình + camera tốc độ cao ở Task 05/08)*.

---

## 2. Kết quả Benchmark Truyền Hình ảnh Trực tiếp qua USB (Task 02/03/04A — v0.2.0)

*Môi trường đo thực tế: **Environment A (Office PC)** — AMD Ryzen 7 5700G (32 GB RAM, AMD Radeon Graphics WDDM 3.1) truyền trực tiếp qua cáp USB (`127.0.0.1:38451`) sang **Samsung Galaxy Tab S9 FE** (`SM-X510`, Android 16 / API 36, màn hình `2304x1440 @ 90Hz`).*

### 2.1. Bảng So sánh Hiệu năng Thực tế 30 FPS vs 60 FPS (`1340 x 800`, H.264 Hardware)

| Chỉ số đo thực tế | Level 1 — 30 FPS (`1340x800`) | Level 1 — 60 FPS (`1340x800`) | Level 2 — Cửa sổ WPF Thực (`Win32WindowCapture`) | Ngân sách mục tiêu (Home) |
|---|---|---|---|---|
| **Windows Active Encoder** | `AMDh264Encoder` (**Hardware**) | `AMDh264Encoder` (**Hardware**) | `AMDh264Encoder` (**Hardware**) | Hardware Encoder |
| **Android Active Decoder** | `c2.exynos.h264.decoder` (**Hardware**) | `c2.exynos.h264.decoder` (**Hardware**) | `c2.exynos.h264.decoder` (**Hardware**) | Hardware Decoder |
| **Windows Capture / Encode / Output FPS** | **`30.2 / 30.2 / 30.2 FPS`** | **`60.4 / 60.4 / 60.4 FPS`** | `21.7 – 46.8 FPS` *(theo nhịp DWM PrintWindow)* | `30 FPS` min / `60 FPS` target |
| **Android Received / Decoded / Rendered FPS** | **`30.1 / 30.1 / 30.1 FPS`** | **`59.4 / 59.4 / 59.4 FPS`** | `22.5 – 56.3 FPS` | `30 FPS` min / `60 FPS` target |
| **Thời gian Capture TB (Windows)** | **`2.59 ms`** | **`2.04 ms`** | `14.01 – 15.84 ms` *(GDI PrintWindow sync)* | Càng thấp càng tốt |
| **Thời gian NV12 + H.264 Encode TB (Windows)** | **`7.17 ms`** | **`6.62 ms`** | `4.17 – 7.33 ms` | `< 10 ms` |
| **Thời gian MediaCodec Decode TB (Android)** | `22.43 ms` | **`13.88 ms`** | `15.71 – 17.47 ms` | `< 20 ms` |
| **Độ sâu hàng đợi USB / Android Queue** | Host `1` / Android `0` | Host `1` / Android `0` | Host `1` / Android `0` | Không dồn ứ (`<= 3`) |
| **Khung bỏ qua trước Encode (Pre-Encode Drop)** | **`0`** | **`0`** | Có điều tiết tự động khi DWM chậm | Không vỡ hình P-frame |
| **USB Ping RTT trong lúc đang phát video** | **`2.45 ms`** | **`4.73 ms`** | **`2.15 ms`** | Không bị nghẽn gói Control |
| **Mức sử dụng CPU của Windows Host** | **`1.8%`** | **`3.2%`** | **`1.7% – 3.2%`** | **`< 5.0%` (ĐẠT)** |
| **Bộ nhớ RAM Working Set của Windows Host** | **`103.6 MB`** | **`110.6 MB`** | **`217.9 MB`** *(kèm cửa sổ WPF thứ 2)* | **`< 250 MB` (ĐẠT)** |
| **Bộ nhớ RAM PSS của Android Client** | **`155.1 MB`** | **`141.7 MB`** | **`145.8 MB`** | **`< 200 MB` (ĐẠT)** |
| **Pin & Nhiệt độ Tablet khi giải mã 60 FPS** | `56%` (`26.1 °C`) | `56%` (`26.1 °C`) | `56%` (`26.1 °C`) | Mát, không quá nhiệt |

---

## 3. Kết quả Băng thông Kênh USB Nền tảng (Đã đo ở Task 01)

- **Thông lượng thô qua `127.0.0.1:38451` + `adb reverse`**: Chiều `PC -> Android` đạt **`150.71 Mbps`**, hai chiều đạt **`131.50 Mbps`**, lỗi `CRC-32 = 0 / 24.00 MB`.
- **Đối chiếu với Bitrate Video thực tế**: Ở chế độ `30 FPS` luồng H.264 tiêu thụ **`15.10 Mbps`** và ở `60 FPS` họa tiết chuyển động cao tiêu thụ ~`15–30 Mbps` (người dùng tùy chỉnh được `5 / 10 / 15 / 20 / 25 / 30 Mbps` trên UI), nằm gọn trong năng lực truyền tải thực tế của cáp USB mà không gây nghẽn gói điều khiển (`RTT` vẫn giữ ở `2.15 – 4.73 ms`).
