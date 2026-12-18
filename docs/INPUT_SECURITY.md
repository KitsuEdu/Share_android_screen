# Chính sách Bảo mật Input & Chống Kẹt Thao tác (INPUT_SECURITY)

---

## 1. Mô hình Kiểm soát Quyền Điều khiển (Host-Authoritative Gate)

Windows Host là thành phần **duy nhất** nắm quyền cho phép hoặc từ chối thao tác điều khiển từ máy tính bảng:

1. **Mặc định An toàn Tuyệt đối (`View Only` + Khóa Quyền)**:
   - Mỗi khi mở `WiredScreen.App.exe` hoặc thiết lập phiên kết nối mới, cờ `IsHostInputAllowed` **luôn mặc định bằng `false`** và chế độ mặc định là **`Chỉ xem (View Only)`**.
   - Ứng dụng **không lưu ngầm quyền điều khiển vĩnh viễn** để tránh việc cắm nhầm thiết bị hoặc vô tình chạm màn hình làm tác động vào công việc trên PC.
   - Android Client **không thể tự mở khóa quyền điều khiển**: nếu người dùng chọn *Cảm ứng trực tiếp* hoặc *Bàn di chuột* trên tablet khi ô *"Cho phép điều khiển từ tablet"* trên Windows chưa được tích, Host lập tức từ chối gói input, tăng bộ đếm `DroppedOrRejectedEvents` và gửi gói `INPUT_DISABLE` nhắc mở quyền trên PC.
2. **4 Điều kiện Bắt buộc Trước Khi Tiêm Bất kỳ Sự kiện Nào (`InputSessionManager`)**:
   - Phiên TCP Loopback `127.0.0.1:38451` đã hoàn tất xác thực hai chiều `HMAC-SHA256` và khớp `SessionId` hiện hành.
   - Đường ống phát hình đang hoạt động (`IsStreaming == true`) và nguồn phát **không phải** `SyntheticTestPattern` (ngăn chạm mù vào desktop nền khi chỉ đang xem bảng màu thử nghiệm).
   - Ô **"Cho phép điều khiển từ tablet"** đang được người dùng chủ động bật trên Windows Host.
   - Trường `DisplayGeneration` (64-bit) trong từng gói nhị phân `TOUCH_FRAME` / `MOUSE_*` phải **khớp tuyệt đối** với thế hệ màn hình đang phát (mọi gói trễ trên đường truyền thuộc màn hình cũ bị loại bỏ ngay lập tức).
3. **Nút Khẩn cấp `"Ngắt điều khiển ngay"` (trên PC) & Chip Thoát Nhanh `"✕"` (trên Tablet)**:
   - Trên Windows Host: nhấn nút màu đỏ **"Ngắt điều khiển ngay"** sẽ thu hồi quyền điều khiển tức thì, hủy mọi touch contact, nhả mọi nút chuột ảo và thông báo khóa về Android.
   - Trên Android: góc trên phải cạnh nút `"≡"` hiển thị chip chế độ đang chạy kèm dấu **`✕`** để chạm 1 lần thoát ngay về *Chỉ xem*; khi bảng menu `"≡"` mở ra, lớp chắn trong suốt nuốt toàn bộ thao tác chạm để **không bao giờ xuyên qua xuống Windows**.

---

## 2. Cô lập Biên Màn hình & Giới hạn Hệ thống (Zero Arbitrary Execution / UIPI Compliance)

- **Không cho phép Client chọn màn hình đích**: Gói tin từ Android chỉ mang tọa độ chuẩn hóa `[0 .. 100,000]` và `DisplayGeneration`. Toàn bộ việc ánh xạ sang pixel màn hình thực tế do Windows Host tính toán và kẹp cứng vào hình chữ nhật `[VirtualDesktopLeft .. +SourceWidth - 1, VirtualDesktopTop .. +SourceHeight - 1]` của nguồn đang phát.
- **Không có lệnh hệ thống tùy ý**: Giao thức chỉ nhận đúng các cấu trúc nhị phân kích thước cố định (`TOUCH_FRAME`, `TOUCH_CANCEL_ALL`, `MOUSE_MOVE`, `MOUSE_BUTTON`, `MOUSE_SCROLL`) với kiểm tra chặt độ dài payload, số điểm chạm `1..10`, `pointerId < 256` và ngưỡng delta tối đa. Tuyệt đối **không** có bất kỳ message nào cho phép chạy shell, PowerShell, phím tắt hệ thống hay thực thi tệp.
- **Tuân thủ Windows UIPI (User Interface Privilege Isolation)**: `WiredScreen.App.exe` chạy ở quyền User chuẩn (không yêu cầu Administrator) nên hoàn toàn tuân thủ cơ chế bảo vệ của Windows — không can thiệp vào hộp thoại UAC, Secure Desktop, màn hình khóa hay cửa sổ chạy quyền Admin cao hơn.

---

## 3. Cơ chế Chống Kẹt Chuột & Chống Kẹt Điểm chạm (Anti-Stuck Lifecycle Guarantee)

`InputStateTracker` ghi nhớ riêng danh sách các `Win32PointerId (0..9)` đang active và mặt nạ các nút chuột (`HeldMouseButtonsMask`) **chỉ do WiredScreen nhấn xuống**. Hệ thống tự động gọi `ReleaseAllActiveInputsLocked` (bắn `POINTER_FLAG_UP | POINTER_FLAG_CANCELED` cho mọi contact và `MOUSEEVENTF_*UP` cho đúng các nút chuột đang giữ, **không đụng tới chuột/phím vật lý**) trong toàn bộ 12 tình huống sau:

1. Rút cáp USB đột ngột hoặc rớt socket TCP khi đang nhấn giữ / kéo cửa sổ.
2. Luồng USB bị treo im lặng quá `6 giây` (Watchdog kiểm tra mỗi `2 giây`, không làm đứt thao tác nhấn giữ hợp lệ vì Heartbeat chạy mỗi `2.5 giây`).
3. Ứng dụng Android chuyển sang Background (`onPause` / `onStop`) hoặc khóa màn hình tablet.
4. Android nhận `MotionEvent.ACTION_CANCEL` từ hệ điều hành.
5. Android xoay hướng màn hình / thay đổi cấu hình (`onConfigurationChanged`).
6. Người dùng mở bảng menu điều khiển nổi `"≡"` trên Android.
7. Người dùng chuyển đổi giữa `Direct Touch`, `Trackpad` và `View Only`.
8. Người dùng bỏ tích *"Cho phép điều khiển từ tablet"* hoặc bấm *"Ngắt điều khiển ngay"*.
9. Người dùng đổi nguồn màn hình đang phát trên Windows (tăng `DisplayGeneration`).
10. Windows phát sinh sự kiện `SystemEvents.DisplaySettingsChanged` (cắm/rút màn hình, đổi độ phân giải/DPI).
11. Nhấn *Stop Streaming* hoặc đóng ứng dụng `WiredScreen.App.exe`.
12. Khi kết nối lại USB (`Reconnect`): hàng đợi gửi trên Android được xóa sạch (`resetSessionSequence`), tuyệt đối **không tự phát lại** thao tác cũ.
