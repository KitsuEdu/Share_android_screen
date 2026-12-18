# Kế hoạch Kỹ thuật (TECHNICAL_PLAN)

## 1. Lựa chọn Ngăn xếp Công nghệ (Technology Stack)

| Thành phần | Công nghệ lựa chọn | Lý do kỹ thuật |
|---|---|---|
| **Windows Host Runtime** | **.NET 8.0 LTS (C# 12)** | Phiên bản hỗ trợ dài hạn (LTS), hiệu năng cao với `Span<T>`, `Memory<T>`, `BinaryPrimitives`, hỗ trợ P/Invoke/COM Interop trực tiếp tới DXGI & Media Foundation mà không cần cài thêm thư viện ngoài nặng nề. |
| **Windows UI** | **WPF (MVVM)** | Có sẵn trong `Microsoft.WindowsDesktop.App`, khởi động nhanh, tiêu tốn ít RAM (~17–45 MB ở chế độ điều khiển), phù hợp công cụ hệ thống Windows 10/11. |
| **Hardware Video Probe & Encoding** | **DXGI 1.1 + Windows Media Foundation MFT + Dynamic Native Probe (`amfrt64` / `nvEncodeAPI64`)** | Thống nhất giao diện lập trình trên cả AMD Radeon (Office) và NVIDIA RTX 4060 (Home), đồng thời cho phép mở rộng module C++ native chuyên biệt cho NVENC/AMF ở Task 04–05 nếu cần tối ưu zero-copy D3D11 texture. |
| **Android Client** | **Kotlin 2.0 + Android SDK 34 (minSdk 26)** | Tương thích từ Android 8.0 tới Android 16 (API 36 trên Tab S9 FE) và Android 13/14 trên Galaxy Tab A9. |
| **Android UI & Video Surface** | **Jetpack Compose + `SurfaceView` + `MediaCodec`** | Compose giúp xây dựng giao diện điều khiển/chẩn đoán gọn sạch, tự co giãn theo mọi kích thước màn hình; `SurfaceView` cho phép Hardware Composer của Android xuất hình trực tiếp từ `MediaCodec` không qua bộ đệm UI phụ. |
| **USB Transport (Giai đoạn 1–6)** | **ADB Reverse TCP Loopback (`127.0.0.1:38451`)** | Không phụ thuộc mạng LAN/Wi-Fi, không cần cài thêm USB filter driver lên máy công ty, tận dụng daemon ADB ổn định với tốc độ đo thực tế đạt trên 200 Mbps (vượt xa yêu cầu 15–25 Mbps của H.264). |

---

## 2. Quản lý Phụ thuộc (Dependency Policy)

- **Phía Windows**: Ưu tiên tuyệt đối thư viện chuẩn của `.NET 8` (`System.Net.Sockets`, `System.Text.Json`, `System.Security.Cryptography`, `System.Buffers.Binary`) và API gốc của Windows (`dxgi.dll`, `mfplat.dll`, `kernel32.dll`). Không kéo hàng chục gói NuGet bên thứ ba gây phình kích thước và rủi ro xung đột native DLL. Test sử dụng `xUnit` tiêu chuẩn.
- **Phía Android**: Chỉ sử dụng các thư viện chính thức của Google/JetBrains (`androidx.core`, `androidx.lifecycle`, `androidx.activity:activity-compose`, `androidx.compose.material3`, `kotlinx-coroutines-android`). Không nhúng Google Play Services, Firebase, Crashlytics hay bất kỳ SDK theo dõi nào.

---

## 3. Phương án Triển khai theo Cấp độ Trừu tượng

Các giao diện cốt lõi trong `WiredScreen.Core.Abstractions`:

1. `IDeviceDiscovery` -> Hiện thực bởi `AdbClient` (lọc thiết bị USB vật lý, làm giàu thông số qua `getprop`/`wm`).
2. `IVideoEncoderProbe` & `IVideoEncoder` -> Hiện thực bởi `WindowsHardwareEncoderProbe` (kiểm chứng 5 cấp độ từ phát hiện GPU tới mã hóa frame NV12 thực tế) và sẽ mở rộng thành bộ mã hóa D3D11 thực thụ ở Task 04.
3. `ITransport` -> Hiện thực bởi `AdbReverseLoopbackTransport` (có thể hoán đổi sang `AoapUsbTransport` ở Task 07 mà không ảnh hưởng tầng Capture/Encoder).
4. `IPerformanceMonitor` -> Theo dõi Working Set RAM, Ping RTT và kết quả đo throughput/CRC-32.
5. `IDisplayProvider`, `IScreenCapture`, `IInputController` -> Sẽ được thêm đúng thời điểm ở Task 02, Task 04 và Task 06 để giữ codebase tinh gọn, tránh tạo interface rỗng vô nghĩa ở Task 01.

---

## 4. Rủi ro Kỹ thuật và Phương án Giảm thiểu

| Rủi ro | Mức độ | Nguyên nhân | Phương án giảm thiểu |
|---|---|---|---|
| **Rủi ro 01: Giới hạn băng thông USB 2.0 trên Galaxy Tab A9** | Cao | Cổng USB 2.0 của Tab A9 có thông lượng thực tế thấp hơn nhiều so với USB 3.x; nếu gửi frame không nén hoặc MJPEG sẽ gây nghẽn và trễ tích lũy. | Sử dụng H.264 phần cứng với bitrate mục tiêu `15 Mbps` (trần `25 Mbps`), hàng đợi khung hình giới hạn (bounded queue 1–2 frames) và cơ chế giảm FPS khi màn hình tĩnh (Adaptive FPS). |
| **Rủi ro 02: Khác biệt căn chỉnh độ phân giải `1340 x 800`** | Trung bình | Chiều rộng `1340` không chia hết cho `16` (`1340 = 16 * 83 + 12`); một số H.264 hardware encoder/decoder yêu cầu bội số của 16. | Luôn kiểm thử trực tiếp `1340x800` khi khởi tạo; nếu phần cứng từ chối, tự động căn lề lên `1344x800` kèm thông số crop SPS hoặc chuyển về `1280x800` an toàn. |
| **Rủi ro 03: Quyền cài đặt Virtual Display Driver (Task 02)** | Cao | Cài đặt UMDF Indirect Display Driver trên Windows yêu cầu quyền Administrator (chỉ cài trên PC cá nhân ở nhà, không tự cài trên máy công ty). | Tách `IDisplayProvider` cho phép chế độ fallback capture màn hình phụ có sẵn trên máy công ty để test pipeline ở văn phòng, và chỉ cài driver đã ký WHQL/Attestation hợp lệ trên PC ở nhà (kèm phương án dự phòng HDMI Dummy Plug). |
| **Rủi ro 04: Encoder MFT báo có mặt nhưng không khởi chạy được** | Trung bình | Ví dụ thực tế trên máy văn phòng: `Microsoft AVC DX12 Encoder` được liệt kê nhưng trả lỗi `0x80041000` nếu không truyền D3D12 Device Manager. | Luôn chạy smoke test mã hóa mẫu khi dò phần cứng để chỉ chọn encoder đã vượt qua bước xuất gói H.264 thực tế (`AMDh264Encoder` hoặc NVENC). |
