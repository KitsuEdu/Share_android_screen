# Tổng quan Dự án WiredScreen (PROJECT_OVERVIEW)

## 1. Bối cảnh và Bài toán

Trong quá trình làm việc đa nhiệm (thiết kế giao diện, lập trình, tra cứu tài liệu kỹ thuật, đọc thông số), người dùng thường cần một màn hình phụ bên cạnh màn hình chính. Máy tính bảng Android cá nhân (như **Samsung Galaxy Tab A9** hoặc **Samsung Galaxy Tab S9 FE**) có màn hình chất lượng tốt nhưng phần lớn các giải pháp mở rộng màn hình hiện có trên thị trường lại mắc một hoặc nhiều hạn chế:

- Phụ thuộc vào mạng Wi-Fi / LAN khiến độ trễ không ổn định, giật hình khi nhiễu sóng hoặc bị chặn trong môi trường mạng doanh nghiệp.
- Yêu cầu tài khoản đám mây, gói thuê bao trả phí định kỳ, quảng cáo hoặc thu thập dữ liệu sử dụng (telemetry).
- Sử dụng USB Tethering làm thay đổi bảng định tuyến mạng của Windows.
- Tiêu tốn quá nhiều tài nguyên CPU/RAM khi chạy liên tục nhiều giờ.

**WiredScreen** được xây dựng nhằm giải quyết triệt để bài toán trên bằng một ứng dụng cá nhân gọn nhẹ, truyền hình ảnh trực tiếp qua **cáp USB Type-C**, hoạt động **100% offline**, ưu tiên độ ổn định, bảo mật nội bộ và độ trễ thấp.

---

## 2. Mục tiêu Sản phẩm

- Biến máy tính bảng Android thành **màn hình mở rộng độc lập (Extend Display)** của Windows.
- Windows nhận diện màn hình thứ hai như một màn hình vật lý: kéo thả cửa sổ ứng dụng (Chrome, ChatGPT, tài liệu, IDE), di chuyển con trỏ chuột mượt mà giữa màn hình chính và máy tính bảng.
- Hoạt động bền bỉ liên tục trong ca làm việc dài (hướng tới 8 giờ liên tục) với mức tiêu thụ CPU, GPU và RAM tối thiểu.
- Hỗ trợ cảm ứng từ máy tính bảng điều khiển ngược về Windows ở các giai đoạn tiếp theo (Task 06).

---

## 3. Phạm vi và Ràng buộc Cốt lõi

### Trong phạm vi (In-Scope)
1. **WiredScreen Host (Windows)**: Quản lý kết nối USB/ADB, quản lý màn hình mở rộng ảo (Task 02), thu nhận khung hình (DXGI Desktop Duplication - Task 04), mã hóa H.264 bằng phần cứng, vận chuyển gói tin qua USB và nhận sự kiện cảm ứng (Task 06).
2. **WiredScreen Client (Android)**: Kết nối qua đường hầm USB cục bộ, giải mã H.264 phần cứng bằng `MediaCodec`, hiển thị trực tiếp lên `SurfaceView` độ trễ thấp và gửi sự kiện chạm ngược về PC.

### Ràng buộc bắt buộc (Hard Constraints)
- Hoạt động hoàn toàn **offline** khi sử dụng.
- Kết nối vật lý trực tiếp qua **cáp USB**.
- **Không** phụ thuộc Internet, Wi-Fi, mạng LAN hay USB Tethering.
- **Không** sử dụng cloud server, tài khoản đăng nhập, quảng cáo hay telemetry.
- **Không** yêu cầu root thiết bị Android.
- **Không** tự ý can thiệp chính sách bảo mật Windows, không tắt Firewall/Defender, không bật Test Signing Mode trên máy tính công ty.

---

## 4. Hai Môi trường Phát triển và Sử dụng

Kiến trúc của WiredScreen được thiết kế để chuyển đổi liền mạch giữa hai môi trường phần cứng khác biệt hoàn toàn về hãng CPU, GPU, thế hệ USB và độ phân giải màn hình:

| Thông số | Environment A — Phát triển / Văn phòng (Office) | Environment B — Mục tiêu chính thức / Ở nhà (Home) |
|---|---|---|
| **Vai trò** | Môi trường phát triển và kiểm thử tích hợp hiện tại | Môi trường vận hành sản phẩm chính thức lâu dài |
| **Hệ điều hành** | Windows 11 Pro 64-bit | Windows 11 64-bit |
| **CPU** | AMD Ryzen 7 5700G (8 nhân / 16 luồng) | Intel Core i5-12400F (6 nhân / 12 luồng) |
| **RAM** | 32 GB | 32 GB |
| **GPU** | AMD Radeon Graphics tích hợp (DirectX 12) | NVIDIA GeForce RTX 4060 — 8 GB VRAM (DirectX 12) |
| **Encoder ưu tiên** | AMD AMF / Media Foundation Hardware H.264 | NVIDIA NVENC / Media Foundation Hardware H.264 |
| **Máy tính bảng** | Samsung Galaxy Tab S9 FE (`SM-X510` — thiết bị thử nghiệm) | **Samsung Galaxy Tab A9 8.7 inch** (thiết bị mục tiêu chính) |
| **Độ phân giải & Tần số** | `2304 x 1440` @ 90 Hz / 60 Hz | **`1340 x 800` @ 60 Hz** |
| **Chuẩn giao tiếp USB** | USB Type-C | **USB 2.0** (giới hạn vật lý quyết định ngân sách bitrate 15–25 Mbps) |

---

## 5. Thiết bị Mục tiêu Chính thức

**Samsung Galaxy Tab A9 (8.7 inch, 1340 x 800, 60 Hz, chuẩn cổng USB 2.0)** kết hợp với **PC NVIDIA RTX 4060** là đích tối ưu hóa chính thức của toàn bộ dự án:

- Mọi quyết định về kích thước giao diện Android, tỷ lệ khung hình, căn chỉnh macroblock H.264 (`1340x800` / căn lề `1344x800` khi cần) và giới hạn băng thông USB đều lấy **Galaxy Tab A9 trên USB 2.0** làm chuẩn thiết kế.
- **Galaxy Tab S9 FE** đóng vai trò thiết bị kiểm chứng thực tế tại văn phòng ở hiện tại; tuyệt đối không khóa cứng độ phân giải cao hay tính năng riêng của S9 FE khiến ứng dụng giảm hiệu năng hoặc vỡ bố cục trên Tab A9.
