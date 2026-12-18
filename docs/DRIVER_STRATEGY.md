# Chiến lược Virtual Display Driver (DRIVER_STRATEGY)

> **Trạng thái Task 01:** Chỉ nghiên cứu và chốt phương án kiến trúc. **Chưa cài đặt bất kỳ driver nào** lên máy tính công ty theo đúng quy tắc an toàn hệ thống.

---

## 1. Yêu cầu Kỹ thuật đối với Màn hình Mở rộng Ảo

Để Windows cho phép chế độ **Extend Display** (kéo cửa sổ độc lập sang màn hình thứ hai khi PC chỉ cắm 1 màn hình vật lý), Windows Display Driver Model (WDDM) cần nhận diện một đầu ra hiển thị ở trạng thái *Connected*. Giải pháp phải đáp ứng các điều kiện:

1. **Đã được ký số hợp lệ bởi Microsoft (WHQL / Attestation Signed)** cho Windows 10 và Windows 11 x64 — tuyệt đối **không** yêu cầu bật `Test Signing Mode` và **không** tắt `Secure Boot`.
2. Hoạt động ở tầng **User-Mode Driver Framework 2 (UMDF 2 — Indirect Display Driver / IDD)** để một lỗi ở driver không bao giờ gây màn hình xanh (BSOD) cho nhân hệ điều hành.
3. Hỗ trợ khai báo độ phân giải tùy chỉnh chính xác **`1340 x 800 @ 60 Hz`** (cho Samsung Galaxy Tab A9) cũng như các độ phân giải của Galaxy Tab S9 FE (`1920x1200`, `2304x1440`), và tương thích với **DXGI Desktop Duplication API**.
4. Có thể bật/tắt (plug/unplug màn hình ảo) động từ ứng dụng người dùng hoặc gỡ bỏ hoàn toàn không để lại rác hệ thống.

---

## 2. Đánh giá các Phương án Khả thi

| Phương án | Kiến trúc & Chữ ký số | Ưu điểm | Nhược điểm / Lưu ý | Đánh giá |
|---|---|---|---|---|
| **1. Virtual-Display-Driver (dựa trên Microsoft IddSampleDriver / Parsec-style IDD, MIT/MPL Open-Source đã ký số)** | UMDF 2 (`IddCx` 1.4+), có bản phát hành đã ký Microsoft Attestation hợp lệ cho Win 10/11 | Hỗ trợ độ phân giải tùy chỉnh qua cấu hình XML/Registry/Named Pipe, tương thích tốt DXGI Desktop Duplication, chạy ổn định trên cả NVIDIA RTX 4060 và AMD Radeon. | Yêu cầu quyền Administrator **một lần duy nhất** khi cài đặt driver trên máy cá nhân ở nhà. | **Phương án Chính (Khuyên dùng cho PC ở nhà ở Task 02)** |
| **2. Amyuni USB Mobile Monitor Virtual Display** | WDDM Signed Driver | Cài đặt nhanh qua `deviceinstaller64.exe`, điều khiển thêm/bớt màn hình qua lệnh. | Tùy biến độ phân giải lẻ `1340x800` hạn chế hơn so với bản mở dựa trên `IddCx` có cấu hình mode list tùy chỉnh; điều khoản phân phối thương mại chặt hơn (dù dùng cá nhân được). | Phương án Thay thế số 1 |
| **3. Tự biên dịch `IddSampleDriver` của Microsoft** | UMDF 2 C++ | Chủ động 100% mã nguồn điều khiển IOCTL để cắm/rút màn hình ảo tức thì khi cắm cáp USB tablet. | Muốn chạy trên máy bật Secure Boot mà không bật Test Signing thì cần chứng thư EV Code Signing + nộp Microsoft Partner Center để lấy chữ ký Attestation (tốn chi phí). | Chỉ phù hợp nếu mua EV Cert về sau |
| **4. HDMI / DisplayPort Dummy Plug (Cục giả lập EDID phần cứng)** | Phần cứng vật lý (~50.000 – 100.000 VNĐ) cắm vào cổng HDMI/DP dư trên card RTX 4060 | **Không cần cài bất kỳ driver nào**, không cần quyền Admin, GPU RTX 4060 coi đây là màn hình vật lý 100%, DXGI Desktop Duplication hoạt động với hiệu năng phần cứng gốc tuyệt đối. | Cần mua một đầu cắm nhỏ; để có đúng `1340x800` cần nạp Custom Resolution trong NVIDIA Control Panel hoặc chọn `1280x800`. | **Phương án Dự phòng cực kỳ an toàn & thực dụng** |

---

## 3. Chiến lược Triển khai qua Hai Môi trường (Task 02)

Thiết kế interface `IDisplayProvider` sẽ hỗ trợ **2 chế độ hoạt động** để dự án không bao giờ bị chặn trên máy tính công ty:

1. **Chế độ `ExistingMonitorDisplayProvider` (Dùng khi phát triển/test trên máy Văn phòng — Không cần quyền Admin)**:
   - Máy văn phòng hiện đang có sẵn **2 màn hình vật lý** (`DISPLAY1: 1920x1200` và `DISPLAY2: 1920x1080`).
   - Khi chạy thử nghiệm pipeline Capture/Streaming tại văn phòng mà không muốn/không được phép cài driver hệ thống, ứng dụng cho phép chọn capture một màn hình phụ có sẵn hoặc vùng cửa sổ thử nghiệm.
2. **Chế độ `VirtualIddDisplayProvider` (Dùng chính thức trên PC ở nhà — Windows 11 + RTX 4060)**:
   - Cung cấp bộ script cài đặt và gỡ cài đặt tường minh (`pnputil /add-driver` + `devcon`/SetupAPI, chỉ chạy khi người dùng chủ động xác nhận UAC trên máy ở nhà).
   - Khai báo sẵn mode `1340 x 800 @ 60 Hz` và `1280 x 800 @ 60 Hz`.
   - Khi ứng dụng WiredScreen đóng hoặc rút cáp USB quá thời gian chờ, tự động chuyển trạng thái đầu nối ảo về *Disconnected* để Windows thu hồi toàn bộ cửa sổ đang nằm bên tablet về lại màn hình chính (tránh lỗi cửa sổ bị "mất tích" trên màn hình ảo không còn hiển thị).
