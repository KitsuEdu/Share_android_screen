# Danh mục Công việc & Tính năng (BACKLOG)

| ID | Tính năng / Hạng mục kỹ thuật | Ưu tiên | Milestone | Trạng thái | Phụ thuộc |
|---|---|---|---|---|---|
| BL-01 | Kiểm tra môi trường Windows, công cụ build, GPU DXGI & thiết bị ADB | P0 | Task 01 | **Done** | — |
| BL-02 | Smoke test thực tế H.264 Hardware Encoder (`1340x800 @ 30/60fps, 15 Mbps`) bằng frame tổng hợp | P0 | Task 01 | **Done** | BL-01 |
| BL-03 | Khởi tạo cấu trúc repo đa nền tảng, Git, `.gitignore` và bộ script PowerShell | P0 | Task 01 | **Done** | — |
| BL-04 | Thiết kế giao thức nhị phân USB v1 (24-byte header, HMAC auth, CRC-32, partial read/write) | P0 | Task 01 | **Done** | — |
| BL-05 | Xây dựng Windows Host v0.1 (.NET 8 WPF tiếng Việt, dò phần cứng, quản lý ADB reverse an toàn) | P0 | Task 01 | **Done** | BL-02, BL-04 |
| BL-06 | Xây dựng Android Client v0.1 (Kotlin Compose landscape, chẩn đoán `MediaCodecList`, `SurfaceView`) | P0 | Task 01 | **Done** | BL-04 |
| BL-07 | Kiểm thử thực tế giao tiếp hai chiều & đo thông lượng USB trên Samsung Galaxy Tab S9 FE | P0 | Task 01 | **Done** | BL-05, BL-06 |
| BL-08 | Tích hợp `IDisplayProvider` (Virtual Display Driver ký số + chế độ fallback màn hình sẵn có) | P0 | Task 02 | Todo | Task 01 |
| BL-09 | Tự động cấu hình Windows Display Topology sang chế độ Extend (`1340x800@60Hz`) và dọn sạch khi ngắt | P0 | Task 02 | Todo | BL-08 |
| BL-10 | Kênh vận chuyển streaming dùng `ArrayPool<byte>`, Bounded Frame Queue (chống dồn ứ độ trễ) & Backpressure | P0 | Task 03 | Todo | Task 01 |
| BL-11 | Thu nhận khung hình màn hình mở rộng bằng `DXGI Desktop Duplication` + chuyển đổi màu GPU `BGRA -> NV12` | P0 | Task 04 | Todo | BL-08 |
| BL-12 | Pipeline mã hóa H.264 phần cứng thời gian thực (tự chọn NVIDIA NVENC / AMD AMF / QSV / MF Fallback) | P0 | Task 04 | Todo | BL-02, BL-11 |
| BL-13 | Giải mã H.264 phần cứng trên Android `MediaCodec` (`KEY_LOW_LATENCY`) xuất thẳng ra `SurfaceView` | P0 | Task 04 | Todo | BL-10, BL-12 |
| BL-14 | Tối ưu Adaptive FPS & Dirty Region Detection (giảm tải CPU/GPU khi màn hình tĩnh, không loop bận) | P1 | Task 05 | Todo | BL-11, BL-12 |
| BL-15 | Tách hoặc tối ưu hiển thị con trỏ chuột độ trễ thấp và giám sát nhiệt độ pin / bộ nhớ 8 giờ | P1 | Task 05 | Todo | BL-13 |
| BL-16 | Truyền và ánh xạ tọa độ cảm ứng (DPI-aware): chạm đơn, chạm phải, kéo cửa sổ, cuộn trang, đa điểm | P1 | Task 06 | Todo | BL-13 |
| BL-17 | Hoàn thiện System Tray, Immersive Fullscreen trên Android, lưu profile thiết bị & tự động kết nối lại | P2 | Task 07 | Todo | BL-16 |
| BL-18 | Nghiên cứu & thử nghiệm Android Open Accessory Protocol (AOAP) không cần bật USB Debugging | P2 | Task 07 | Todo | BL-10 |
| BL-19 | Kiểm chứng toàn diện trên máy mục tiêu ở nhà (Core i5-12400F + RTX 4060 + Galaxy Tab A9 USB 2.0) & đóng gói v1.0 | P0 | Task 08 | Todo | BL-15, BL-16 |
