# Hướng dẫn Khôi phục Màn hình & Gỡ bỏ Virtual Display Driver (`RECOVERY`)

Tài liệu này hướng dẫn cách xử lý an toàn nếu màn hình ảo `MttVDD` gặp sự cố (ví dụ: màn hình ảo vẫn còn tồn tại sau khi rút tablet làm mất cửa sổ ứng dụng, hoặc lỗi `WUDFVerifierFailure` / Issue `#531`).

---

## 1. Khôi phục Nhanh Bằng Phím tắt Windows (Tức thì, Không cần Admin)

- Nếu một cửa sổ bị kẹt trên màn hình ảo thứ 3 hoặc bố cục hiển thị bị lệch:
  1. Nhấn **`Win + P`** -> chọn **`PC screen only`** hoặc **`Extend`** phù hợp với màn hình vật lý, hoặc:
  2. Chọn biểu tượng ứng dụng dưới Taskbar rồi nhấn **`Win + Shift + Mũi tên Trái/Phải`** để đưa cửa sổ ngay lập tức về màn hình vật lý chính.

---

## 2. Kiểm tra & Khôi phục Bằng Script An toàn của WiredScreen

WiredScreen cung cấp công cụ `scripts/recovery/recover-display.ps1` hoạt động ở **chế độ Xem trước (`Dry Run`) mặc định** và có khóa bảo vệ phần cứng:
- Chỉ cho phép tác động lên thiết bị có Hardware ID khớp chính xác `Root\MttVDD` hoặc `MttVDD`.
- **Từ chối tuyệt đối** mọi thao tác disable lên GPU vật lý (`AMD`, `NVIDIA`, `Intel`) hoặc màn hình vật lý.
- **Từ chối áp dụng** snapshot màn hình được chụp từ máy tính khác (ví dụ không bao giờ lấy snapshot máy công ty áp lên máy ở nhà).

### Bước 1: Chạy kiểm tra Dry Run (Mặc định, Không thay đổi hệ thống)
```powershell
powershell -ExecutionPolicy Bypass -File "scripts\recovery\recover-display.ps1"
```
Script sẽ hiển thị:
- Danh sách màn hình vật lý và màn hình ảo hiện tại.
- Đối chiếu với bản Snapshot gần nhất của chính máy tính này.
- Các node `Root\MttVDD` mồ côi (orphan virtual display) nếu có và lệnh dự kiến thực hiện.

### Bước 2: Vô hiệu hóa Màn hình ảo để Trả Windows về 2 Màn hình Vật lý (Trên PC ở nhà)
Khi muốn tắt màn hình ảo thật sự (yêu cầu PowerShell quyền Admin trên máy ở nhà):
```powershell
powershell -ExecutionPolicy Bypass -File "scripts\recovery\recover-display.ps1" -DisableVirtualDisplay -Apply
```

---

## 3. Gỡ Cài đặt Hoàn toàn `MttVDD` Khỏi Hệ thống (Trên PC ở nhà)

1. Liệt kê đúng tên gói `oemXX.inf` của `MttVDD.inf` trong Driver Store:
   ```powershell
   pnputil /enum-drivers | Select-String -Context 2,5 "MttVDD"
   ```
2. Vô hiệu hóa và xóa node thiết bị `Root\MttVDD` trong **Device Manager** (`Display adapters -> Virtual Display Driver -> Uninstall device` và tích chọn *Attempt to remove the driver for this device*), hoặc chạy với đúng `oemXX.inf` đã xác nhận:
   ```powershell
   pnputil /delete-driver oemXX.inf /uninstall
   ```
3. Xóa thư mục cấu hình `C:\VirtualDisplayDriver` nếu không còn nhu cầu sử dụng.
