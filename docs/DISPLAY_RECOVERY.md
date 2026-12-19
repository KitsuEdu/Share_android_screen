# Sao lưu Snapshot & Khôi phục Màn hình (`DISPLAY_RECOVERY`)

Tài liệu này mô tả cơ chế bảo vệ topology màn hình, phát hiện thay đổi từ bên ngoài và khôi phục an toàn sau sự cố ở **Task 08 (`v0.8.0`)**.

---

## 1. Ba loại Snapshot được tách biệt rõ

1. **`PreSession`**: Chụp tự động ngay trước khi WiredScreen thực hiện thay đổi topology Dummy Plug.
2. **`PreferredWorkspace`**: Bố cục khi người dùng nhấn **Lưu cấu hình** (ví dụ đang dùng 3 màn hình).
3. **`NormalWorkspace`**: Bố cục làm việc chuẩn khi không sử dụng tablet.

Mọi tệp snapshot đều:
- Ghi **atomic** (`.tmp` -> `File.Move(overwrite: true)`).
- Có `schemaVersion = "2.0"` và gắn chặt `machineFingerprintSha256` (chặn dùng nhầm snapshot chéo máy).
- Có **mã băm SHA-256 (`payloadSha256`)** phát hiện tệp hỏng/sửa đổi.
- Không bao giờ ghi đè bản backup tốt bằng snapshot lỗi.

---

## 2. Quy trình khôi phục & Rollback tự động

- **Khi Apply thất bại hoặc xác minh sau Apply phát hiện sai lệch màn hình vật lý**: `SmartDisplayLifecycleManager` tự động gọi rollback về `PreSession` snapshot.
- **Khi khởi tạo streaming thất bại sau khi bật Dummy Plug**: Pipeline dừng, giải phóng tài nguyên DXGI/Encoder và tự động rollback về trạng thái trước phiên.
- **Khi mất kết nối USB**: Giữ Dummy Plug trong **15 giây** (Grace Period). Nếu reconnect kịp thời trong 15 giây, thao tác tắt bị hủy. (Android Home / Surface recreation không bị coi là rút cáp USB ngay lập tức).

---

## 3. Xử lý khi ứng dụng bị Crash

Trước khi thực hiện thay đổi màn hình, WiredScreen ghi `active-session.recovery-marker.json` kèm:
- `HostProcessId`
- `HostProcessStartTimeUtcTicks` (chống nhầm lẫn khi Windows tái sử dụng PID)
- `HostProcessName`
- Đường dẫn `SnapshotPath` và `BoundDisplayFingerprint`

Khi mở lại WiredScreen sau sự cố crash:
1. Ứng dụng phát hiện marker còn tồn tại từ tiến trình đã kết thúc bất thường và ghi cảnh báo trong nhật ký.
2. Ứng dụng **không** tự ý ghi đè topology mới nếu chưa có xác nhận.
3. Nhấn **Khôi phục màn hình** (`Recover Display`):
   - Chọn **No** để chỉ **Inspect / Dry Run**.
   - Chọn **Yes** để khôi phục **riêng Dummy Plug** về trạng thái trong snapshot (nếu màn hình vật lý không thay đổi từ bên ngoài).

> **Giới hạn trung thực**: Không cơ chế user-mode nào có thể đảm bảo khôi phục 100% trong tình huống mất điện đột ngột, GPU driver reset hoặc Windows BSOD. Mọi thay đổi của WiredScreen đều ưu tiên **tạm thời trong phiên** (không truyền cờ `SDC_SAVE_TO_DATABASE`).
