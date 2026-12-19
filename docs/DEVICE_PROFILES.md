# Quản lý Hồ sơ Thiết bị Android (`DEVICE_PROFILES`)

Tài liệu này mô tả hệ thống lưu trữ cấu hình riêng biệt cho từng máy tính bảng ở **Task 08 (`v0.8.0`)**.

---

## 1. Cấu trúc dữ liệu

Mỗi thiết bị Android được lưu bằng một `TabletProfile` riêng gồm:
- `DeviceProfileId`: Ghép từ `Model` + **8 ký tự đầu SHA-256 của serial** (phân biệt chính xác 2 tablet cùng model mà không lưu serial thô trong tệp cấu hình).
- `DisplayProfile`: Độ phân giải Windows ưu tiên, tần số quét ưu tiên, vị trí Dummy Plug ưu tiên (`RememberCurrent`, `Left`, `Right`, `Above`, `Below`, `CenteredBelow`, `CenteredAbove`).
- `StreamingProfile`: Độ phân giải stream, FPS, Bitrate, Adaptive FPS, Cursor Mode, Image Quality Mode, Sharpness.
- `InputProfile`: Chế độ điều khiển yêu thích gần nhất (**chỉ mang tính ghi nhớ — Windows Host vẫn là nơi duy nhất cấp quyền `IsHostInputAllowed`**).
- `DisplayLifecyclePolicy`: `AutoManageDisplay` (mặc định `false`), `StopPolicy` (mặc định `RestorePreSession`), `DisconnectGracePeriodSeconds` (mặc định `15s`).

---

## 2. Giá trị mặc định đề xuất cho profile mới

| Thông số | Galaxy Tab S9 FE (`SM-X510` / `SM-X516`) | Galaxy Tab A9 (`SM-X110` / `SM-X115`) |
|---|---|---|
| Độ phân giải gốc Tablet | `2304 x 1440 @ 90Hz` | `1340 x 800 @ 60Hz` |
| Windows Resolution đề xuất | `1920 x 1200 @ 60Hz` | `1340 x 800 @ 60Hz` (hoặc fallback gần nhất) |
| Streaming Resolution đề xuất | `1920 x 1200` (tùy chọn `2304 x 1440` qua Task 07) | `1340 x 800` |
| Bitrate đề xuất | `20 Mbps` | `15 Mbps` (an toàn USB 2.0) |
| Adaptive FPS / Cursor | `Enabled` / `Auto Independent` | `Enabled` / `Auto Independent` |
| Quản lý màn hình tự động | `OFF` (người dùng chủ động bật) | `OFF` (người dùng chủ động bật) |

> Các giá trị này chỉ áp dụng khi thiết bị kết nối **lần đầu**. Hồ sơ đã được người dùng tùy chỉnh (`IsUserCustomized = true`) **không bao giờ** bị ghi đè.

---

## 3. Đổi giữa nhiều Tablet

Khi rút tablet này và cắm tablet khác:
1. WiredScreen đọc thông tin Android thực tế qua kênh USB đã xác thực HMAC.
2. Tự động nạp đúng hồ sơ `TabletProfile` tương ứng với `Model + Serial Hash`.
3. Nếu Dummy Plug không hỗ trợ chính xác độ phân giải/tần số quét trong hồ sơ mới, `DeviceProfileStore.SelectBestSupportedMode` đề xuất mode hợp lệ có **tỷ lệ khung hình gần nhất** (không tự bịa custom resolution).
