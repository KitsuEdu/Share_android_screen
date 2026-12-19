# Lộ trình Phát triển Chính thức (ROADMAP)

## Tổng quan Trạng thái Lộ trình

```mermaid
flowchart TD
    T1["TASK 01: Foundation, Hardware Inspection & USB PoC (HOÀN TẤT)"] --> T2["TASK 02: Display Management & Virtual Display Architecture (HOÀN TẤT KIẾN TRÚC / CHỜ CÀI DRIVER TẠI NHÀ)"]
    T2 --> T3["TASK 03: Production USB Streaming Transport (HOÀN TẤT)"]
    T3 --> T4A["TASK 04A: First Live Screen — Capture, H.264 Encode, MediaCodec Decode & Fullscreen SurfaceView (HOÀN TẤT)"]
    T4A --> T4B["TASK 04B / 05: Home Virtual Display Extend Validation & Zero-Copy D3D11 GPU Optimization"]
    T4B --> T6["TASK 06: Touch Input & Coordinate Mapping"]
    T6 --> T7["TASK 07: UI/UX Polish, System Tray, Profiles & AOAP Study"]
    T7 --> T8["TASK 08: Long-Running Validation & Release v1.0"]
```

---

## Chi tiết Tiến độ Từng Milestone

### TASK 01 — Foundation & USB Proof of Concept (**HOÀN TẤT**)
- Kiểm tra môi trường, smoke test encoder phần cứng, khởi tạo Git, xây dựng Windows Host v0.1 & Android Client v0.1, xác minh handshake HMAC + Ping + truyền nhị phân hai chiều `150.71 Mbps` trên Samsung Galaxy Tab S9 FE.

### TASK 02 — Display Management & Virtual Display (**HOÀN TẤT PHẦN MỀM — CHỜ CÀI DRIVER TRÊN PC NHÀ**)
- Đã hoàn thiện `WiredScreen.Display` (`ExistingDisplayProvider`, `VirtualDisplayProvider` tích hợp `MttVDD` IddCx UMDF2 qua XML + Named Pipe `MTTVirtualDisplayPipe`, `TestPatternProvider`, và tự động nhận biết cắm/rút màn hình).
- Phần cài đặt driver hệ thống `MttVDD` lên Windows 11 được giữ ở trạng thái `PENDING HOME TEST` để bảo toàn tuyệt đối chính sách máy tính công ty.

### TASK 03 — Production USB Transport (**HOÀN TẤT**)
- Đã nâng cấp `AdbReverseLoopbackTransport` với giao thức nhị phân mở rộng (`STREAM_CONFIG`, `STREAM_START`, `STREAM_STOP`, `VIDEO_CONFIG`, `VIDEO_FRAME`, `REQUEST_KEYFRAME`, `STREAM_STATS`, `STREAM_ERROR`), hàng đợi giới hạn 3 khung, cổng Backpressure trước khi encode, Heartbeat RTT tự động và phục hồi phiên không rò rỉ tài nguyên.

### TASK 04A — First Live Screen MVP (**HOÀN TẤT TRÊN THIẾT BỊ THẬT**)
- Đã đưa vào hoạt động thực tế toàn bộ đường ống `Windows Capture -> AMDh264Encoder (Hardware) -> USB Loopback -> Android c2.exynos.h264.decoder (Hardware) -> Fullscreen SurfaceView` trên **Samsung Galaxy Tab S9 FE** ở cả 30 FPS và 60 FPS (kiểm chứng trực tiếp với Test Pattern chuyển động và Cửa sổ WPF Windows thực tế, đồng thời hỗ trợ sẵn DXGI Desktop Duplication cho màn hình vật lý chính/phụ).

### TASK 04B & TASK 05 — Home Extend Display Validation & Deep GPU Optimization *(Tiếp theo)*
- Cài đặt `VirtualDrivers/Virtual-Display-Driver` đã ký số trên PC ở nhà (`Intel i5-12400F + NVIDIA RTX 4060`), xác nhận chế độ **Extend Display `1340 x 800 @ 60 Hz`** thực sự trên **Samsung Galaxy Tab A9 (USB 2.0)**.
- Tối ưu chuyển màu `BGRA -> NV12` trực tiếp bằng D3D11 Video Processor / Shader trên GPU (giảm CPU xuống sát 0%), hoàn thiện Dirty Rectangles và vẽ con trỏ chuột độ trễ cực thấp.

### TASK 06 — Touch Input
- Thu nhận cảm ứng trên `SurfaceView`, ánh xạ tọa độ chuẩn theo vùng Letterbox & Per-Monitor DPI về màn hình mở rộng Windows (click, right-click, drag, scroll, multi-touch).

### TASK 07 — UI/UX & Automation
- System Tray, lưu cấu hình tự động kết nối theo thiết bị và nghiên cứu thực nghiệm AOAP.

### TASK 08 — Final Testing & Release v1.0
- Kiểm thử chạy bền nhiều giờ (8h soak test) trên RTX 4060 + Galaxy Tab A9, đóng gói bộ cài và phát hành `v1.0.0`.

---

## Tính năng Thử nghiệm Đã Tạm dừng

### Independent Chrome Touch (Task 09A–09G.1) — **DEFERRED — Experimental feature archived**
- Đã dừng phát triển và khôi phục nhánh làm việc ổn định về **Task 09 (`715c6be`, `v0.9.0`)** sử dụng **Native Direct Touch** + **Trackpad** + **Independent Cursor Overlay (Task 05)**.
- Toàn bộ mã nguồn thử nghiệm (`browser-extension/`, `WiredScreen.NativeHost/`, `HybridInputRouter`, `MultiTouchGestureEngine` và lịch sử `09A–09G.1`) được bảo toàn nguyên vẹn tại nhánh Git cục bộ `archive/independent-chrome-touch` (`b3ae119`).
