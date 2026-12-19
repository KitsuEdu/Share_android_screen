# Quản lý Màn hình Thông minh & DisplayPort Dummy Plug (`DISPLAY_MANAGEMENT`)

Tài liệu này mô tả hệ thống quản lý màn hình thông minh được triển khai ở **Task 08 (`v0.8.0`)** thông qua API chính thức Windows CCD (`QueryDisplayConfig`, `GetDisplayConfigBufferSizes`, `DisplayConfigGetDeviceInfo`, `SetDisplayConfig`).

---

## 1. Liên kết Dummy Plug lần đầu

1. Mở **WiredScreen Host `v0.8.0`**.
2. Tại mục **QUẢN LÝ MÀN HÌNH**, nhấn nút **Liên kết màn hình**.
3. Hộp thoại liệt kê toàn bộ màn hình đang kết nối (cả `Active` lẫn `Inactive Connected`), gồm:
   - Tên thân thiện (EDID friendly name), GDI name (`DISPLAYx`), cổng kết nối (`HDMI`/`DisplayPort`/`DVI`), độ phân giải & tần số quét, vị trí tọa độ, mã EDID và trạng thái hoạt động.
4. Chọn đúng màn hình **DisplayPort / HDMI Dummy Plug** (hệ thống chặn tuyệt đối việc chọn màn hình chính **Primary Monitor**).
5. Nhấn **Xác nhận liên kết màn hình này** và đồng ý ở hộp thoại xác nhận.

> WiredScreen **không** tự động suy luận Dummy Plug chỉ từ tên `Generic PnP Monitor` hay độ phân giải, và **không** tự thay đổi cấu hình màn hình khi chưa có xác nhận.

---

## 2. Cơ chế định danh đa mức tin cậy

| Mức tin cậy | Ý nghĩa | Cho phép tự động quản lý? |
|---|---|---|
| `EXACT MATCH` | Khớp duy nhất mã SHA-256 fingerprint hoặc `MonitorDevicePath` | **Có** (trừ khi màn hình đã trở thành Primary) |
| `HIGH CONFIDENCE` | Khớp duy nhất qua EDID + Serial hoặc EDID duy nhất trên hệ thống (hỗ trợ trường hợp chuyển cổng GPU) | **Có** |
| `AMBIGUOUS` | Có nhiều hơn 1 màn hình trùng danh tính/EDID (thiếu serial phân biệt) hoặc màn hình khớp đang là Primary | **KHÔNG** — yêu cầu người dùng xác nhận lại |
| `NOT FOUND` | Không tìm thấy màn hình đã liên kết (có thể đã rút Dummy Plug) | **KHÔNG** |

---

## 3. Bật chế độ Quản lý tự động

1. Sau khi đã liên kết Dummy Plug, nhấn **Xem trước thay đổi** để chạy **Dry Run (`SDC_VALIDATE`)** và kiểm tra bảng so sánh:
   - Xác nhận các màn hình vật lý và `Primary monitor` đều ghi **Không thay đổi**.
2. Tích ô **Quản lý tự động** (mặc định **TẮT**).
   - Ứng dụng chỉ cho phép bật sau khi có liên kết hợp lệ, snapshot khôi phục hợp lệ và `SDC_VALIDATE` vượt qua.
3. Chọn chính sách **Khi dừng phát**:
   - **Khôi phục trước phiên (Mặc định)**: Trả đúng trạng thái Dummy Plug như trước khi bắt đầu phát hình.
   - **Tắt riêng Dummy Plug**: Ngắt riêng Dummy Plug khỏi desktop Windows sau khi dừng (cần người dùng xác nhận tường minh một lần).
   - **Giữ màn hình luôn hoạt động**: Không tắt Dummy Plug khi dừng.

---

## 4. Đổi cổng DisplayPort / Rút Dummy Plug / Hủy liên kết

- **Đổi cổng DisplayPort trên cùng GPU**: Hệ thống tự nhận diện lại qua `EDID + Serial` (hoặc EDID duy nhất) ở mức `HIGH CONFIDENCE`. Nếu hai Dummy Plug giống hệt nhau, ứng dụng sẽ khóa tự động (`AMBIGUOUS`) để tránh thao tác nhầm.
- **Không tìm thấy Dummy Plug (`NOT FOUND`)**: Kiểm tra cáp/đầu cắm Dummy Plug, nhấn **Làm mới màn hình** hoặc mở **Liên kết màn hình** để cập nhật.
- **Hủy liên kết an toàn**: Nhấn **Hủy liên kết** — ứng dụng xóa ràng buộc định danh và tự động tắt chế độ **Quản lý tự động**, không thay đổi bất kỳ màn hình nào của Windows.

---

## 5. Điều chỉnh Scale/DPI theo từng màn hình

Vì Windows không cung cấp API công khai ổn định để chỉnh DPI scale riêng lẻ theo màn hình mà không ảnh hưởng phiên người dùng, hãy nhấn nút **Mở Display Settings** để chỉnh Scale trực tiếp trong Windows Settings.
