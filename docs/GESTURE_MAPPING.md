# Ánh xạ Tọa độ 3 Không gian & Quy tắc Cử chỉ (GESTURE_MAPPING)

---

## 1. Toán học Ánh xạ Ngược 3 Không gian Tọa độ (`CoordinateMapper`)

WiredScreen thực hiện biến đổi hai chiều chính xác giữa 3 hệ quy chiếu độc lập:

1. **Không gian 1 — Android Viewport / `SurfaceView` (`vw x vh`)**:
   - Khung hiển thị trên tablet đã được căn giữa theo tỷ lệ `StreamWidth : StreamHeight`.
2. **Không gian 2 — Khung hình Video H.264 (`StreamWidth x StreamHeight` bên trong `CodedWidth x CodedHeight`)**:
   - Phần bù macroblock 16 (`CodedWidth - StreamWidth`, `CodedHeight - StreamHeight`, ví dụ `1344x800` cho `1340x800`) đã được `MediaCodec` cắt sạch qua `crop-right` / `crop-bottom`.
   - Khi tỷ lệ màn hình nguồn Windows (`SourceWidth : SourceHeight`, ví dụ `1920x1080` `16:9` hoặc `1920x1200` `16:10`) khác với tỷ lệ luồng phát (`1340x800` hoặc `1280x720`), `BgraToNv12Converter` đặt hình ảnh nguồn vào khung con chẵn pixel:
     - `scale = min(StreamWidth / SourceWidth, StreamHeight / SourceHeight)`
     - `activeW = round(SourceWidth * scale) & ~1`, `activeH = round(SourceHeight * scale) & ~1`
     - `offsetX = ((StreamWidth - activeW) / 2) & ~1`, `offsetY = ((StreamHeight - activeH) / 2) & ~1`
   - `CoordinateMapper` ở cả Android và Windows tính ngược **khớp từng bit** với công thức trên sang thang nguyên chuẩn hóa **`[0 .. 100,000]`** (`0.001%` chiều rộng/chiều cao vùng desktop thực):
     - Mọi thao tác `ACTION_DOWN` / `ACTION_POINTER_DOWN` rơi vào vùng viền đen (`Letterbox` trên/dưới hoặc `Pillarbox` trái/phải) bị **từ chối ngay tại biên** (`return null` / `false`), không gửi về Windows.
     - Mọi điểm chạm đã bắt đầu hợp lệ bên trong vùng nội dung khi kéo ra sát hoặc vượt mép hiển thị sẽ được kẹp mượt về `[0 .. 100,000]` để kéo cửa sổ tới sát rìa màn hình và nhận đủ `Touch Up`.
3. **Không gian 3 — Windows Per-Monitor Physical Virtual Desktop (`VirtualDesktopLeft`, `VirtualDesktopTop`, `SourceWidth`, `SourceHeight`)**:
   - Do tiến trình `WiredScreen.App.exe` khai báo `PerMonitorV2` DPI Awareness trong `app.manifest`, cả `DXGI_OUTPUT_DESC.DesktopCoordinates` lẫn `POINTER_TOUCH_INFO.ptPixelLocation` và `SendInput(MOUSEEVENTF_VIRTUALDESK)` đều làm việc trực tiếp trên pixel vật lý thực của từng màn hình (kể cả khi màn hình chính 125%/150% DPI và màn hình phụ/Dummy Plug 100% DPI, hoặc màn hình nằm bên trái/phía trên có **tọa độ âm** như `(-1920, -1200)`):
     - `localX = clamp(round((normX / 100000.0) * (SourceWidth - 1)), 0, SourceWidth - 1)`
     - `localY = clamp(round((normY / 100000.0) * (SourceHeight - 1)), 0, SourceHeight - 1)`
     - `desktopX = VirtualDesktopLeft + localX`, `desktopY = VirtualDesktopTop + localY`
   - Kiểm thử tự động xUnit trên toàn bộ tổ hợp (`1920x1080`, `1920x1200`, `1340x800`, `1280x800`, `1280x720`, tọa độ âm, DPI 100%/125%/150%) xác nhận **sai số tối đa ≤ 1 pixel nguồn** và **0% khả năng trỏ nhầm sang màn hình khác**.

---

## 2. Bảng Quy đổi Cử chỉ theo Chế độ

### 2.1. Chế độ Cảm ứng Trực tiếp (`DIRECT_TOUCH`)

| Thao tác trên Tablet | Sự kiện Windows Tiêm vào Màn hình Đích | Hành vi Ứng dụng Đích |
|---|---|---|
| Chạm 1 ngón nhanh | `PT_TOUCH`: `DOWN` -> `UP` | Chọn / Click nút / Đặt con trỏ văn bản |
| Chạm 2 lần liên tiếp | 2 chu kỳ `PT_TOUCH`: `DOWN` -> `UP` | Mở thư mục / Chọn từ / Double-tap |
| Nhấn giữ 1 ngón | `PT_TOUCH`: `DOWN` + giữ tại chỗ | Windows hiện vòng giữ & mở Context Menu (chuột phải) |
| Chạm thanh tiêu đề & kéo | `PT_TOUCH`: `DOWN` -> chuỗi `UPDATE` -> `UP` | Di chuyển cửa sổ mượt theo ngón tay |
| Vuốt 1 ngón trên trang web/tài liệu | `PT_TOUCH`: `DOWN` -> `UPDATE` -> `UP` | Cuộn quán tính tự nhiên (kinetic touch pan) |
| Chụm / Mở 2 ngón (`Pinch / Spread`) | 2 contact `PT_TOUCH` đồng thời (`id=0`, `id=1`) | Phóng to / Thu nhỏ trang web, ảnh, bản vẽ hỗ trợ cảm ứng |
| Bút S Pen chạm / kéo / lơ lửng | `PT_TOUCH` kèm `pressure (32..1024)` hoặc `INRANGE` hover | Chạm chính xác điểm nhỏ, kéo thanh trượt, hover |

### 2.2. Chế độ Bàn di Chuột (`TRACKPAD`)

*(Sử dụng `ViewConfiguration.scaledTouchSlop` & mật độ `dp` của từng tablet, không hardcode pixel vật lý)*

| Cử chỉ trên Tablet | Sự kiện Windows `SendInput` | Tùy chỉnh hỗ trợ trong Menu `"≡"` |
|---|---|---|
| Trượt 1 ngón | Di chuyển chuột tương đối sub-pixel `1/256` (kẹp trong màn hình đang phát) | Thanh trượt **Độ nhạy chuột (`0.5x .. 2.5x`)** + Gia tốc tự nhiên |
| Chạm nhẹ 1 ngón (`1-Finger Tap`) | Click chuột trái (`LEFTDOWN` + `LEFTUP`) | Có thể phân biệt chính xác với thao tác rê chuột qua `touchSlop` |
| Chạm đúp 1 ngón (`Double-Tap`) | Double Click chuột trái | Cửa sổ nhận diện `260 ms` |
| Chạm đúp rồi giữ & kéo (`Double-Tap & Drag`) | Giữ `LEFTDOWN` -> di chuyển kéo thả -> tự nhả `LEFTUP` khi nhấc tay | Kéo cửa sổ, bôi đen văn bản, kéo thả tệp |
| Chạm nhẹ 2 ngón (`2-Finger Tap`) | Click chuột phải (`RIGHTDOWN` + `RIGHTUP`) | Mở menu ngữ cảnh tại vị trí con trỏ |
| Vuốt 2 ngón dọc / ngang | `MOUSEEVENTF_WHEEL` / `MOUSEEVENTF_HWHEEL` mượt | Thanh trượt **Độ nhạy cuộn (`0.5x .. 2.5x`)** + nút **Đảo chiều cuộn** |
