# Ma trận Tương thích Phần cứng & Hệ điều hành (COMPATIBILITY)

## 1. Tương thích GPU & Live H.264 Video Encoder trên Windows

| Hãng / Dòng GPU | Môi trường đại diện | Cách phát hiện | Encoder ưu tiên | Trạng thái xác minh thực tế | Ghi chú kỹ thuật |
|---|---|---|---|---|---|
| **AMD Radeon (iGPU / dGPU)** | **Environment A (Office)**: Ryzen 7 5700G + Radeon Graphics (`0x1638`) | DXGI Vendor `0x1002` + `NativeLibrary.TryLoad("amfrt64.dll")` | **`AMDh264Encoder`** (Media Foundation Hardware / AMF v1.4.31.0) | **ĐÃ STREAM TRỰC TIẾP 30 & 60 FPS (PASS)** | Phát trực tiếp `1340x800 @ 30/60 FPS, 15 Mbps` sang tablet với 0 B-frames, Low-Latency ON; tự pad `1344x800` kèm SPS crop `1340x800` bên trong phần cứng. |
| **NVIDIA GeForce (RTX / GTX)** | **Environment B (Home)**: GeForce RTX 4060 (8 GB VRAM) | DXGI Vendor `0x10DE` + `NativeLibrary.TryLoad("nvEncodeAPI64.dll")` | **NVIDIA NVENC H.264 Hardware MFT** | Kiến trúc Auto-Select sẵn sàng *(Chờ đo trên máy nhà)* | Tự động được xếp hạng ưu tiên cao nhất (`PriorityRank = 0`) ngay khi chạy trên PC RTX 4060 mà không sửa code. |
| **Intel Graphics (UHD / Iris / Arc)** | Laptop / PC Intel iGPU | DXGI Vendor `0x8086` | Intel Quick Sync H.264 MFT | Hỗ trợ tự động qua MF | Tự xếp sau card rời nếu máy có cả iGPU + dGPU. |
| **CPU Software Fallback** | Mọi máy Windows 10/11 64-bit | `MFTEnumEx` (`H264 Encoder MFT`) | Microsoft Software `H264 Encoder MFT` | **Đã kiểm chứng thực tế (PASS)** | Có thể chọn thủ công trong danh sách Encoder trên UI để đối chiếu hoặc dự phòng khi lỗi driver GPU. |

---

## 2. Tương thích Máy tính bảng Android & Hardware Video Decoder

| Hạng mục | Samsung Galaxy Tab A9 (Mục tiêu chính) | Samsung Galaxy Tab S9 FE (Thiết bị phát triển) | Giải pháp tương thích đã triển khai |
|---|---|---|---|
| **Mã thiết bị / SoC** | MediaTek Helio G99 (`arm64-v8a`) | Exynos 1380 (`SM-X510`, `s5e8835`, `arm64-v8a`) | Quét động `MediaCodecList(ALL_CODECS)`, tự chọn hardware decoder không phải `.secure`. |
| **Độ phân giải Landscape** | **`1340 x 800` px** | **`2304 x 1440` px** (280 dpi) | `FullscreenLiveVideoView` dùng `BoxWithConstraints` giữ chuẩn tỷ lệ khung hình (Aspect-Ratio Fit), căn giữa trên nền đen, không kéo méo hình và 0% crop. |
| **Tần số quét màn hình** | `60 Hz` | `90 Hz` (hỗ trợ `90 / 60 / 30 Hz`) | Hoạt động mượt ở cả luồng `30 FPS` và `60 FPS`. |
| **Phiên bản Android** | Android 13 / 14 / 15+ | **Android 16 (API 36)** (đã xác minh thực tế) | `minSdk = 26`, bật `KEY_LOW_LATENCY = 1` trên API 30+, ẩn System Bars bằng `WindowInsetsControllerCompat`. |
| **Hardware H.264 Decoder** | `c2.mtk.avc.decoder` (MediaTek HW) | **`c2.exynos.h264.decoder`** (ĐÃ GIẢI MÃ LIVE STREAM 60 FPS PASS) | Tách riêng `SPS -> csd-0` và `PPS -> csd-1`, xuất thẳng từ `MediaCodec` ra `SurfaceView` không qua `Bitmap`. |
| **Chuẩn USB** | **USB 2.0** (Type-C) | USB 2.0 (Type-C) | Bitrate mặc định `15 Mbps` (chọn được `5..30 Mbps`) nằm gọn an toàn trong băng thông ~130–150 Mbps của cổng USB 2.0. |

---

## 3. Tương thích Màn hình Mở rộng Thứ Ba — Level 5 (Extend Display)

- **Phiên bản Driver đã khóa**: `VirtualDrivers/Virtual-Display-Driver` tag **`26.12.3`** (commit `baae153a41ab5f2fae47a29268456116ecc12599`, gói `VirtualDisplayDriver-x64.Driver.Only.zip`, ký bởi `SignPath Foundation`, không cần tắt Secure Boot).
- **Trên máy công ty (Office — 2 màn hình vật lý)**: Phán quyết bảo mật **`REJECTED`** cho việc cài đặt `MttVDD` `26.12.3`. Đã nghiệm thu hoàn chỉnh Level 1, 2, 3 (Mirror màn chính) và Level 4 (Mirror màn phụ vật lý).
- **Trên PC cá nhân ở nhà (Home RTX 4060 — 2 màn hình vật lý + Galaxy Tab A9)**:
  - **Phương án 1 (`APPROVE WITH CONDITIONS`)**: Cài thủ công gói offline `Driver.Only` `26.12.3` sau khi xác minh qua `verify-vdd-package.ps1` và chụp snapshot 2 màn hình vật lý qua `recover-display.ps1 -SaveSnapshot`, dùng `vdd_settings.xml` tối giản 4 mode SDR @ `60 Hz` (`1340x800`, `1280x800`, `1280x720`, `1920x1080`, tắt Named Pipe log & tắt D3D12SwapChain).
  - **Phương án 2 (Phần cứng — Không cần driver bên thứ ba)**: Cắm **HDMI / DisplayPort Dummy Plug** vào cổng trống thứ 3 trên card RTX 4060 để tận dụng trực tiếp driver NVIDIA WHQL chính hãng và `ExistingDisplayProvider` (Level 4).
