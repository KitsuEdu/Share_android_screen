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
| BL-09 | Tạo màn hình mở rộng độc lập thứ 3 `1340x800@60Hz` bằng **DisplayPort Dummy Plug** trên PC RTX 4060 ở nhà (thay cho MttVDD) | P0 | Task 08 | **Pending Home Test** | BL-08 |
| BL-10 | Nâng cấp USB Transport: tách gói Control/Video, `BoundedChannel(3)`, Pre-Encode Backpressure & Heartbeat | P0 | Task 03 | **Done** | Task 01 |
| BL-11 | Xây dựng `WiredScreen.Capture`: `DxgiDesktopDuplicationCapture`, `Win32WindowCapture` & `SyntheticTestPatternCapture` | P0 | Task 04A | **Done** | BL-08 |
| BL-12 | Xây dựng `MediaFoundationH264VideoEncoder` (Low-Latency, 0 B-frames, IDR động) & `BgraToNv12Converter` giữ tỷ lệ | P0 | Task 04A | **Done** | BL-02, BL-11 |
| BL-13 | Xây dựng `H264SurfaceDecoder` trên Android (`MediaCodec` HW -> `SurfaceView` toàn màn hình, xóa sạch frame cũ khi dừng) | P0 | Task 04A | **Done** | BL-10, BL-12 |
| BL-14 | Tối ưu chuyển đổi `BGRA -> NV12` trực tiếp bằng D3D11 GPU Video Processor (cô lập 2 D3D11Device qua `KeyedMutex` — `PENDING FIX`) | P2 | Future | Deferred (`EnableExperimentalGpuZeroReadback = false`) | BL-11, BL-12 |
| BL-15 | Tách kênh con trỏ chuột độc lập `165 Hz` (`CURSOR_STATE`/`CURSOR_SHAPE`) & điều nhịp High-Res `60 FPS` (`v0.5.1-stable-baseline`) | P0 | Task 05A / 05A.1 | **Done (~99% độ mượt vật lý)** | BL-13 |
| BL-16 | Điều khiển cảm ứng thời gian thực (`Direct Touch` 10 ngón + S Pen cơ bản, `Trackpad`, `View Only`, `CoordinateMapper ≤ 1px`, chống kẹt USB) | P0 | Task 06 (`v0.6.0`) | **Done (Chờ người dùng nghiệm thu ngón tay/S Pen thật)** | BL-13 |
| BL-17 | Hoàn thiện System Tray, lưu profile thiết bị & tự động kết nối lại mượt mà | P2 | Task 10–10.3 | **Done** (`v0.10.3`) | BL-16 |
| BL-18 | Nghiên cứu & thử nghiệm Android Open Accessory Protocol (AOAP) không cần bật USB Debugging | P2 | Post-v1.0 | **Deferred** | BL-10 |
| BL-19 | Đóng gói phát hành `v1.0.0-rc1` (Portable ZIP, Onboarding, Lock/Unlock, Drop Counters, Inno Setup script) & nghiệm thu đa phần cứng | P0 | Task 12 (`v1.0.0-rc1`) / Task 13 (`v1.0.0`) | **In Progress** (`v1.0.0-rc1` `ARTIFACT CREATED`; `Setup.exe` `BLOCKED` thiếu `ISCC.exe`; đa phần cứng `PENDING`) | BL-09, BL-15, BL-16 |
| BL-20 | **Dummy Plug Management**: Nhận diện nhanh màn hình Dummy Plug, gợi ý đặt độ phân giải `1340x800@60Hz` và tự thu cửa sổ về màn chính khi rút cáp tablet | P2 | Future | Backlog | BL-09 |
| BL-21 | **Control Deck**: Bảng phím tắt nhanh / macro công việc (Undo, Redo, Copy, Paste, Zoom, Media) tùy chọn trên cạnh màn hình tablet | P3 | Future | Backlog | BL-16 |
| BL-22 | **Hybrid Mode (Stylus + Finger Touch)**: Phân tách thông minh S Pen vẽ/chọn chi tiết và ngón tay cuộn/pan đồng thời + bút vẽ chuyên sâu (`PT_PEN`) | P3 | Future | Backlog | BL-16 |
| BL-23 | **Multi-Device Support**: Kết nối và quản lý đồng thời nhiều tablet Android qua các cổng USB riêng biệt | P3 | Future | Backlog | BL-10, BL-16 |
