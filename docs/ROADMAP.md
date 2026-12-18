# Lộ trình Phát triển Chính thức (ROADMAP)

Dự án **WiredScreen** được chia thành **8 giai đoạn (Tasks/Milestones)** rõ ràng, mỗi giai đoạn có sản phẩm chạy được và tiêu chí hoàn thành (Definition of Done) kiểm chứng được.

---

## Tổng quan Lộ trình

```mermaid
flowchart TD
    T1["TASK 01: Foundation, Hardware Inspection & USB PoC (Hiện tại)"] --> T2["TASK 02: Virtual Display & Extend Mode"]
    T2 --> T3["TASK 03: Production USB Streaming Transport"]
    T3 --> T4["TASK 04: Video Streaming MVP (DXGI -> H.264 -> SurfaceView)"]
    T4 --> T5["TASK 05: Performance, Latency & Thermal Optimization"]
    T5 --> T6["TASK 06: Touch Input & Coordinate Mapping"]
    T6 --> T7["TASK 07: UI/UX Polish, System Tray, Profiles & AOAP Study"]
    T7 --> T8["TASK 08: Long-Running Validation & Release v1.0"]
```

---

## Chi tiết Từng Milestone & Definition of Done (DoD)

### TASK 01 — Foundation & USB Proof of Concept *(Đang hoàn tất)*
- **Nội dung**: Kiểm tra thực tế môi trường Windows & Android, smoke test H.264 hardware encoder bằng frame tổng hợp, dựng cấu trúc repo + Git, xây dựng Windows Host v0.1 + Android Client v0.1, chứng minh giao tiếp hai chiều qua cáp USB (`127.0.0.1:38451`) và hoàn thiện bộ 19 tài liệu dự án.
- **DoD**: Cả 2 app build/chạy thành công trên máy thật & Samsung Galaxy Tab S9 FE; handshake HMAC, Ping/Pong, truyền khối dữ liệu hai chiều `0` lỗi CRC-32; dọn sạch tunnel khi ngắt kết nối; clone sang máy khác build lại được ngay.

### TASK 02 — Virtual Display
- **Nội dung**: Đánh giá & tích hợp `IDisplayProvider` cho Virtual Display Driver đã ký số (kèm chế độ fallback dùng màn hình phụ có sẵn để test không cần Admin), bật chế độ Extend Display, cấu hình độ phân giải `1340x800 @ 60Hz`, kiểm tra DXGI nhìn thấy màn hình ảo và tự động thu hồi màn hình an toàn khi ngắt kết nối.
- **DoD**: Windows nhận diện màn hình mở rộng độc lập, kéo cửa sổ sang được, ngắt kết nối cửa sổ tự quay về màn hình chính.

### TASK 03 — Production USB Transport
- **Nội dung**: Nâng cấp kênh truyền USB lên kiến trúc tách kênh điều khiển (control/input ưu tiên cao) và kênh video (bounded frame queue, zero-allocation `ArrayPool`, backpressure, giám sát heartbeat tự động khôi phục phiên mượt mà).
- **DoD**: Chịu được tốc độ bơm gói liên tục 15–30 Mbps không tăng RAM, rút/cắm lại cáp tự khôi phục phiên sạch sẽ.

### TASK 04 — Video Streaming MVP
- **Nội dung**: Hiện thực `DXGI Desktop Duplication`, chuyển màu NV12 trên GPU, mã hóa H.264 phần cứng (AMF trên máy AMD / NVENC trên máy NVIDIA), đóng gói NAL SPS/PPS/IDR/P-frame truyền qua USB sang Android `MediaCodec` phần cứng và xuất trực tiếp lên `SurfaceView` toàn màn hình.
- **DoD**: Máy tính bảng hiển thị nội dung độc lập của màn hình thứ hai Windows theo thời gian thực.

### TASK 05 — Performance Optimization
- **Nội dung**: Hiện thực Adaptive FPS (giảm tải khi màn hình tĩnh), Dirty Region detection, tối ưu vẽ con trỏ chuột, tinh chỉnh thông số low-latency GOP/bitrate cho USB 2.0 trên Tab A9, giám sát nhiệt độ pin và bộ nhớ.
- **DoD**: Đạt ngân sách hiệu năng trên máy mục tiêu (CPU tăng `< 5%`, RAM Host `< 250 MB`, RAM Android `< 200 MB`, độ trễ đầu-cuối `< 50 ms`, không tích lũy độ trễ).

### TASK 06 — Touch Input
- **Nội dung**: Thu nhận sự kiện chạm từ `SurfaceView` trên tablet, quy đổi chính xác tọa độ theo tỷ lệ khung hình & Per-Monitor DPI Scaling của màn hình mở rộng Windows, hỗ trợ chạm đơn (left click), nhấn giữ/hai ngón (right click), kéo thả cửa sổ (drag) và cuộn (scroll).
- **DoD**: Điều khiển mượt các ứng dụng trên màn hình mở rộng trực tiếp bằng cảm ứng trên tablet mà không làm nhảy sai vị trí chuột ở màn hình chính.

### TASK 07 — UI/UX & Automation
- **Nội dung**: Hoàn thiện giao diện Windows (System Tray, tự kết nối khi nhận diện đúng tablet tin cậy, cài đặt bitrate/FPS/độ phân giải), hoàn thiện chế độ Immersive Fullscreen ẩn thanh điều hướng trên Android, và nghiên cứu thực nghiệm giao thức **AOAP (Android Open Accessory Protocol)** để đánh giá khả năng kết nối không cần bật USB Debugging.
- **DoD**: Trải nghiệm cắm cáp tự nhận liền mạch, báo cáo kết luận thực nghiệm AOAP rõ ràng.

### TASK 08 — Final Testing & Release v1.0
- **Nội dung**: Kiểm thử tích hợp toàn diện trên **Environment B (Home PC RTX 4060 + Samsung Galaxy Tab A9 qua USB 2.0)**, chạy kiểm thử độ bền liên tục nhiều giờ (soak test), đóng gói bản phát hành Windows + APK ký chuẩn và hoàn tất hướng dẫn sử dụng cuối.
- **DoD**: Vượt qua toàn bộ test case P0/P1 trên Galaxy Tab A9, phát hành Release v1.0 ổn định.
