# Ma trận Tương thích Phần cứng & Hệ điều hành (COMPATIBILITY)

## 1. Tương thích GPU & Video Encoder trên Windows

| Hãng / Dòng GPU | Môi trường đại diện | Cách phát hiện | Encoder ưu tiên | Trạng thái xác minh | Ghi chú tương thích |
|---|---|---|---|---|---|
| **AMD Radeon (iGPU / dGPU)** | **Environment A (Office)**: Ryzen 7 5700G + Radeon Graphics (`0x1638`) | DXGI Vendor `0x1002` + `NativeLibrary.TryLoad("amfrt64.dll")` | `AMDh264Encoder` (Media Foundation HW / AMF v1.4.31.0) | **Đã kiểm chứng thực tế (PASS)** | Hỗ trợ trực tiếp `1340x800 @ 30/60fps` không cần pad; căn lề `1344x800` tăng thêm ~14% tốc độ. |
| **NVIDIA GeForce (RTX / GTX)** | **Environment B (Home)**: GeForce RTX 4060 (8 GB VRAM) | DXGI Vendor `0x10DE` + `NativeLibrary.TryLoad("nvEncodeAPI64.dll")` | NVIDIA NVENC H.264 MFT / NVENC SDK Low-Latency | Sẵn sàng kiến trúc *(Chờ đo trên máy nhà)* | Tuyệt đối không nạp cứng `nvEncodeAPI64.dll` khi chạy trên máy AMD. |
| **Intel Graphics (UHD / Iris / Arc)** | Máy tính xách tay / PC văn phòng khác | DXGI Vendor `0x8086` | Intel Quick Sync H.264 MFT | Hỗ trợ tự động qua MF | Tự động xếp ưu tiên sau dGPU rời nếu máy có cả iGPU + dGPU. |
| **CPU Software Fallback** | Mọi máy Windows 10/11 64-bit | `MFTEnumEx` (`H264 Encoder MFT`) | Microsoft Software `H264 Encoder MFT` | **Đã kiểm chứng thực tế (PASS)** | Đảm bảo ứng dụng luôn hoạt động ngay cả khi driver GPU bị lỗi encoder. |

---

## 2. Tương thích Máy tính bảng Android

| Hạng mục | Samsung Galaxy Tab A9 (Mục tiêu chính) | Samsung Galaxy Tab S9 FE (Thiết bị phát triển) | Giải pháp tương thích trong mã nguồn |
|---|---|---|---|
| **Mã thiết bị / SoC** | MediaTek Helio G99 (`arm64-v8a`) | Exynos 1380 (`SM-X510`, `s5e8835`, `arm64-v8a`) | Không dùng mã native gắn cứng vi kiến trúc riêng; ưu tiên Kotlin + chuẩn Android `MediaCodec`. |
| **Độ phân giải Landscape** | **`1340 x 800` px** (tỷ lệ ~16.75:10) | **`2304 x 1440` px** (tỷ lệ 16:10, 280 dpi) | Giao diện Jetpack Compose dùng trọng số linh hoạt (`weight`, `fillMaxSize`, cuộn dọc), không hardcode pixel; có sẵn cả 2 profile `TAB_A9_TARGET` và `AUTO_NATIVE`. |
| **Tần số quét màn hình** | `60 Hz` | `90 Hz` (hỗ trợ `90 / 60 / 30 Hz`) | Đọc động `Display.refreshRate` và công bố trong gói `DEVICE_INFO`. |
| **Phiên bản Android** | Android 13 / 14 / 15+ | **Android 16 (API 36)** (đã xác minh thực tế) | Thiết lập `minSdk = 26`, `compileSdk = 34`, kiểm tra điều kiện phiên bản `Build.VERSION.SDK_INT` cho các cờ API 29/30+. |
| **Hardware H.264 Decoder** | `c2.mtk.avc.decoder` (MediaTek HW) | `c2.exynos.h264.decoder` (Exynos HW — đã xác minh hỗ trợ `LowLatency` & `1340x800@60`) | Duyệt động `MediaCodecList(ALL_CODECS)` theo MIME `video/avc` + `isHardwareAccelerated`, không hardcode tên `c2.exynos.*` hay `c2.mtk.*`. |
| **Chuẩn USB** | **USB 2.0** (Type-C connector) | USB 2.0 (Type-C connector trên dòng FE) | Khống chế bitrate mục tiêu `15 Mbps` (dư an toàn dưới ngưỡng ~130–150 Mbps đo thực tế qua cáp USB). |
| **Tính năng USB Accessory** | Hỗ trợ chuẩn Android | Đã xác nhận có `android.hardware.usb.accessory` | Có thể nghiên cứu mở rộng AOAP ở Task 07. |

---

## 3. Tương thích Hệ điều hành & Môi trường Doanh nghiệp

- **Windows**: Tương thích Windows 10 (1903+) và Windows 11 64-bit (đã kiểm chứng thực tế trên Windows 11 Pro Build `26300`).
- **Chế độ USB của Android**: Hoạt động tốt trên cả chế độ `MTP + ADB` lẫn `PTP + ADB` (thực tế trên Tab S9 FE đang chạy ổn định ở `sys.usb.state = ptp,adb`).
- **Mạng & Tường lửa**: Do chỉ bind `127.0.0.1` và đi qua đường hầm USB của ADB, ứng dụng không kích hoạt cảnh báo mở cổng mạng LAN của Windows Defender Firewall và không bị ảnh hưởng bởi VPN doanh nghiệp / Tailscale đang chạy trên máy.
