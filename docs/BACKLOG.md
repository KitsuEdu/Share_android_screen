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
| BL-08 | Xây dựng `WiredScreen.Display`: `ExistingDisplayProvider`, `TestPatternProvider` & `VirtualDisplayProvider` (`MttVDD` IddCx) | P0 | Task 02 | **Done** *(Chờ cài driver trên PC nhà)* | Task 01 |
| BL-09 | Cài đặt & kiểm chứng thực tế tạo màn hình mở rộng độc lập `1340x800@60Hz` với `MttVDD` trên PC RTX 4060 ở nhà | P0 | Task 02 / 04B | **Pending Home Test** | BL-08 |
| BL-10 | Nâng cấp USB Transport: tách gói Control/Video, `BoundedChannel(3)`, Pre-Encode Backpressure & Heartbeat | P0 | Task 03 | **Done** | Task 01 |
| BL-11 | Xây dựng `WiredScreen.Capture`: `DxgiDesktopDuplicationCapture`, `Win32WindowCapture` & `SyntheticTestPatternCapture` | P0 | Task 04A | **Done** | BL-08 |
| BL-12 | Xây dựng `MediaFoundationH264VideoEncoder` (Low-Latency, 0 B-frames, IDR động) & `BgraToNv12Converter` giữ tỷ lệ | P0 | Task 04A | **Done** | BL-02, BL-11 |
| BL-13 | Xây dựng `H264SurfaceDecoder` trên Android (`MediaCodec` HW -> `SurfaceView` toàn màn hình, xóa sạch frame cũ khi dừng) | P0 | Task 04A | **Done** | BL-10, BL-12 |
| BL-14 | Tối ưu chuyển đổi `BGRA -> NV12` trực tiếp bằng D3D11 GPU Video Processor / Shader & Dirty Rectangles nâng cao | P1 | Task 05 | Todo | BL-11, BL-12 |
| BL-15 | Tách hoặc tối ưu hiển thị con trỏ chuột độ trễ thấp và giám sát nhiệt độ pin / bộ nhớ 8 giờ | P1 | Task 05 | Todo | BL-13 |
| BL-16 | Truyền và ánh xạ tọa độ cảm ứng (DPI-aware): chạm đơn, chạm phải, kéo cửa sổ, cuộn trang, đa điểm | P1 | Task 06 | Todo | BL-13 |
| BL-17 | Hoàn thiện System Tray, lưu profile thiết bị & tự động kết nối lại mượt mà | P2 | Task 07 | Todo | BL-16 |
| BL-18 | Nghiên cứu & thử nghiệm Android Open Accessory Protocol (AOAP) không cần bật USB Debugging | P2 | Task 07 | Todo | BL-10 |
| BL-19 | Kiểm chứng toàn diện trên máy mục tiêu ở nhà (Core i5-12400F + RTX 4060 + Galaxy Tab A9 USB 2.0) & đóng gói v1.0 | P0 | Task 08 | Todo | BL-09, BL-15, BL-16 |
