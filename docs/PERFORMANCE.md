# Ngân sách Hiệu năng và Kết quả Đo Thực tế (PERFORMANCE)

## 1. Phân biệt Các Thành phần Độ trễ (Latency Breakdown)

Để tránh kết luận sai lệch trong quá trình phát triển ứng dụng truyền hình ảnh thời gian thực, dự án phân tách nghiêm ngặt 5 thành phần độ trễ độc lập:

1. **USB Transport Latency (Ping/Pong RTT)**: Thời gian một gói điều khiển nhỏ đi từ bộ nhớ ứng dụng Windows qua `127.0.0.1` -> `adb.exe` -> USB Bulk Endpoint -> `adbd` -> ứng dụng Android và quay ngược lại (chia đôi để ước tính 1 chiều cho gói nhỏ).
2. **Screen Capture & Color Conversion Latency**: Thời gian chờ VSync/khung hình mới từ `DXGI Desktop Duplication` + chuyển đổi `BGRA -> NV12` trên GPU *(sẽ đo ở Task 04)*.
3. **Video Encoding Latency**: Thời gian GPU/MFT nén 1 khung hình NV12 thành gói H.264 NAL *(đã đo smoke test khung tổng hợp ở Task 01)*.
4. **Video Decoding Latency**: Thời gian `MediaCodec` phần cứng trên Android giải mã gói NAL ra bộ đệm đồ họa *(sẽ đo ở Task 04)*.
5. **Display / Render Present Latency**: Thời gian từ lúc `SurfaceView` nhận buffer tới lúc tấm nền LCD của tablet thực sự phát sáng theo nhịp quét 60 Hz (`~16.67 ms/chu kỳ`) hoặc 90 Hz (`~11.11 ms/chu kỳ`).

> **Nguyên tắc bắt buộc**: Kết quả Ping USB thấp ở Task 01 chỉ chứng minh tầng vận chuyển USB đạt yêu cầu, **không** được dùng để tuyên bố độ trễ hiển thị màn hình (End-to-End Display Latency) đã đạt mục tiêu.

---

## 2. Ngân sách Hiệu năng Mục tiêu (Target Budget trên Home PC + Tab A9)

*Lưu ý: Đây là mục tiêu thiết kế cho bản hoàn chỉnh (Task 05 – Task 08), không phải số liệu streaming hiện tại.*

| Chỉ tiêu | Ngưỡng mục tiêu trên Environment B (Home) | Ghi chú kỹ thuật |
|---|---|---|
| **Mức tăng CPU trung bình trên PC** | **< 5 điểm phần trăm** | Tận dụng DXGI GPU Capture + NVIDIA NVENC + giảm FPS khi màn hình tĩnh |
| **RAM ứng dụng Windows Host** | **< 250 MB** | Sử dụng `ArrayPool<byte>` và giới hạn log ring buffer |
| **RAM ứng dụng Android Client** | **< 200 MB** | Giải mã thẳng ra `SurfaceView`, không giữ bitmap trong Heap |
| **Tốc độ khung hình khi chuyển động** | Tối thiểu **30 FPS**, mục tiêu **60 FPS** | Độ phân giải `1340 x 800` |
| **Bitrate luồng H.264** | **15 Mbps** (dao động thích ứng 8 – 25 Mbps) | Nằm gọn an toàn trong băng thông thực tế của cổng **USB 2.0** trên Tab A9 |
| **Độ trễ hiển thị đầu-cuối (End-to-End)** | **< 50 ms** | Không có hiện tượng tích lũy trễ theo thời gian |
| **Độ bền phiên chạy liên tục** | **>= 8 giờ** | Không rò rỉ bộ nhớ, không ghi file tạm ra ổ cứng |

---

## 3. Kết quả Đo Thực tế ở Task 01 — Environment A (Office PC + Tab S9 FE)

### 3.1. Kết quả Smoke Test Mã hóa Video (Khung NV12 Tổng hợp — `AMDh264Encoder`)
*Cấu hình máy đo: AMD Ryzen 7 5700G, 32 GB RAM, AMD Radeon Graphics tích hợp (WDDM 3.1), Bitrate 15 Mbps, Low-Latency ON.*

| Bộ mã hóa (MFT) | Phân loại | Độ phân giải & FPS | Số khung mẫu | Tổng thời gian | Thời gian TB / khung | Kết luận |
|---|---|---|---|---|---|---|
| `AMDh264Encoder` | **Hardware (AMF)** | `1340 x 800 @ 30 FPS` | 30 frames | 61 ms | **2.03 ms/frame** | Hoạt động trực tiếp không cần pad |
| `AMDh264Encoder` | **Hardware (AMF)** | `1340 x 800 @ 60 FPS` | 30 frames | 65 ms | **2.17 ms/frame** | Đạt yêu cầu dư tốc độ cho 60 FPS (`< 16.6 ms`) |
| `AMDh264Encoder` | **Hardware (AMF)** | `1344 x 800 @ 60 FPS` | 30 frames | 56 ms | **1.87 ms/frame** | Căn bội số 16 nhanh hơn ~14% |
| `AMDh264Encoder` | **Hardware (AMF)** | `1280 x 800 @ 60 FPS` | 30 frames | 57 ms | **1.90 ms/frame** | Cấu hình dự phòng sẵn sàng |
| `H264 Encoder MFT` | Software Fallback | `1340 x 800 @ 60 FPS` | 30 frames | 63 ms | **2.10 ms/frame** | Dự phòng CPU hoạt động ổn định |
| `Microsoft AVC DX12 Encoder` | Hardware DX12 | `1340 x 800 @ 60 FPS` | — | — | Thất bại (`0x80041000`) | Cần gắn D3D12 Device Manager riêng |

### 3.2. Kết quả Đo Kênh Truyền USB Hai chiều (`PC <-> Samsung Galaxy Tab S9 FE`)
*Phương pháp đo: Truyền qua `127.0.0.1:38451` + `adb reverse`, 30 mẫu Ping/Pong liên tiếp + 32 khối dữ liệu nhị phân tổng hợp `256 KB` có kiểm tra `CRC-32` hai chiều (tổng dung lượng kiểm chứng `24.00 MB`).*

| Chỉ số đo thực tế | Giá trị ghi nhận | Đánh giá so với yêu cầu Video 15–25 Mbps |
|---|---|---|
| **USB Ping RTT tối thiểu (Min)** | **1.19 ms** | Phản hồi tức thì khi bus USB đang rỗi |
| **USB Ping RTT trung bình (Avg)** | **15.60 ms** | Bao gồm chu kỳ lập lịch ban đầu của Coroutine & USB power state |
| **USB Ping RTT P95** | **49.05 ms** | Có nhịp thức giấc USB ban đầu; sẽ ổn định thấp hơn khi luồng streaming giữ bus hoạt động đều |
| **Thông lượng chiều PC -> Android** | **150.71 Mbps** | **Gấp ~6 – 10 lần** bitrate mục tiêu `15–25 Mbps` |
| **Thông lượng truyền tải hai chiều** | **131.50 Mbps** | Dư băng thông cho cả luồng hình ảnh lẫn sự kiện cảm ứng ngược về |
| **Lỗi toàn vẹn dữ liệu (CRC-32)** | **0 / 24.00 MB (0.00%)** | Toàn vẹn tuyệt đối |
| **Mức sử dụng CPU của Host khi truyền** | **1.91%** | Rất nhẹ, nằm sâu trong ngân sách `< 5%` |
| **Bộ nhớ RAM Working Set của Host** | **17.1 MB (UI idle) – 48.1 MB (Benchmark)** | Thấp hơn ~5 lần so với trần ngân sách `250 MB` |

---

## 4. Lưu ý Đối chiếu sang Environment B (Home PC + Galaxy Tab A9 USB 2.0)

- Trên **Samsung Galaxy Tab S9 FE** tại văn phòng, tốc độ đạt `~150 Mbps`.
- Khi chuyển sang **Samsung Galaxy Tab A9** ở nhà dùng giao tiếp **USB 2.0 High-Speed (480 Mbps lý thuyết, ~200–280 Mbps raw bulk thực tế, ~80–160 Mbps qua ADB reverse)**, băng thông vẫn lớn hơn gấp **5 đến 8 lần** mức bitrate H.264 mục tiêu **`15 Mbps`**. Tuy nhiên, bài benchmark tương tự bắt buộc phải được chạy lại trên Tab A9 ở giai đoạn kiểm chứng trên máy nhà để ghi nhận số liệu thực tế riêng của Environment B.
