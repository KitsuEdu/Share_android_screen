# Kiến trúc Cảm ứng Thời gian Thực & Điều khiển Đa điểm (TOUCH_INPUT)

Tài liệu này mô tả chi tiết kiến trúc hệ thống truyền và tiêm thao tác cảm ứng / chuột độ trễ thấp từ máy tính bảng Android về máy tính Windows qua cáp USB trong phiên bản **WiredScreen `v0.6.1` (Task 06 & Task 06A)**.

---

## 1. Sơ đồ Luồng Điều khiển Tách biệt Video

```mermaid
flowchart LR
    subgraph AndroidTab["Android Client (v0.6.0)"]
        View["Fullscreen FrameLayout (SurfaceView + CursorOverlayView)"]
        Ctrl["TouchInputController (3-Finger Menu Detector + VIEW_ONLY / DIRECT_TOUCH / TRACKPAD)"]
        GP["GestureProcessor (Multi-Touch 10 Points + Historical Trajectory + S Pen)"]
        TP["TrackpadController (Relative Move + 2-Finger Tap/Scroll + Drag)"]
        Norm["CoordinateMapper (Inverse Fit-Center / Letterbox -> 0..100,000)"]
        Send["TouchInputSender (Bounded Trajectory Queue + Never-Drop Lifecycle)"]
        View --> Ctrl
        Ctrl --> GP
        Ctrl --> TP
        GP --> Norm --> Send
        TP --> Send
    end

    subgraph UsbLoop["Kênh USB 127.0.0.1:38451"]
        Bin["Binary Frames (TOUCH_FRAME=25, MOUSE_MOVE=27..29)"]
    end

    subgraph WinHost["Windows Host (WiredScreen.Input v0.6.0)"]
        IC["InputController & InputSessionManager (Permission + Gen Gate)"]
        Map["CoordinateMapper (0..100,000 -> Per-Monitor Virtual Desktop px)"]
        Track["InputStateTracker (Active Multi-Touch Batch + Held Buttons)"]
        WinTouch["TouchInjectionService (InitializeTouchInjection / InjectTouchInput)"]
        WinMouse["MouseInjectionService (Win32 SendInput Clamped to Target Monitor)"]
        IC --> Map --> Track
        Track --> WinTouch
        IC --> WinMouse
    end

    Send -->|"TCP_NODELAY Binary"| Bin --> IC
```

Toàn bộ luồng Input đi trực tiếp từ sự kiện `MotionEvent` của Android qua luồng gửi nhị phân riêng (`TouchInputSender`), hoàn toàn **không chờ bộ mã hóa/giải mã video H.264 hay nhịp VSync mới của màn hình**.

---

## 2. Ba Chế độ Điều khiển (`RemoteInputMode` / `InputMode`)

1. **`VIEW_ONLY` (Chỉ xem — Mặc định an toàn cho mọi phiên mới)**:
   - Không gửi bất kỳ gói cảm ứng hay chuột nào về Windows.
   - Chạm tay trên màn hình tablet không ảnh hưởng tới con trỏ chuột hay focus cửa sổ trên PC.
2. **`DIRECT_TOUCH` (Cảm ứng trực tiếp đa điểm — Chế độ chính)**:
   - Sử dụng API cảm ứng nguyên bản của Windows 10/11: **`InitializeTouchInjection(10, TOUCH_FEEDBACK_INDIRECT)`** và **`InjectTouchInput` (`POINTER_TOUCH_INFO` / `PT_TOUCH`)**.
   - Tạo sự kiện `WM_POINTERDOWN`, `WM_POINTERUPDATE`, `WM_POINTERUP` thực thụ (tối đa **10 điểm chạm đồng thời**), kèm vùng tiếp xúc `rcContact` và lực nhấn chuẩn hóa `pressure (1..1024)`.
   - **Không gọi `SetCursorPos`** và không tự bắn thêm sự kiện chuột giả lập (tránh hiện tượng double-click).
3. **`TRACKPAD` (Bàn di chuột tương đối giống laptop)**:
   - Sử dụng Win32 **`SendInput`** (`INPUT_MOUSE`, cấu trúc union 64-bit 40-byte chuẩn xác) cho các ứng dụng desktop cũ không tối ưu cho giao diện chạm trực tiếp.
   - Tọa độ con trỏ được tính tương đối với độ mịn sub-pixel `1/256` nhân theo tỷ lệ DPI màn hình đích, đồng thời **luôn kẹp chặt trong biên hình chữ nhật của đúng màn hình đang được phát** (`CoordinateMapper.ClampToDisplayBounds`).

---

## 3. Tương tác Đồng thời giữa Chuột Vật lý PC và Cảm ứng Tablet

- **Ưu điểm của Native Touch Injection**: Vì chế độ `Direct Touch` tiêm trực tiếp `PT_TOUCH` mà không gọi `SetCursorPos`, con trỏ chuột vật lý trên màn hình chính không bị giật hay cưỡng bức dịch chuyển liên tục theo tay vuốt trên tablet.
- **Giới hạn tự nhiên của hệ điều hành Windows (ghi nhận trung thực)**:
  - Windows chỉ duy trì **một cửa sổ Foreground (`Active Window` / Keyboard Focus)** cho toàn bộ phiên đăng nhập người dùng tại một thời điểm. Khi người dùng chạm vào một cửa sổ trên màn hình phụ/màn hình Dummy Plug (ví dụ Chrome/ChatGPT trên tablet), Windows sẽ chuyển keyboard focus sang cửa sổ đó theo hành vi chuẩn của màn hình cảm ứng gắn ngoài.
  - Một số ứng dụng Win32 cổ điển không xử lý `WM_POINTER*` sẽ tự nhận thông điệp tương thích chuột của Windows tại điểm chạm; với các phần mềm chuyên biệt không thân thiện cảm ứng trực tiếp, người dùng có thể chuyển tức thì sang chế độ **Bàn di chuột** ngay trên Segmented Control của Windows hoặc trong Menu ẩn (chạm đồng thời 3 ngón tay trên tablet) mà không cần dừng video.

---

## 4. Hỗ trợ Bút S Pen Cơ bản (Samsung Galaxy Tab S9 FE)

- `GestureProcessor` nhận diện `MotionEvent.TOOL_TYPE_STYLUS` và `MotionEvent.TOOL_TYPE_ERASER`, đọc giá trị lực nhấn thực `event.getPressure()` (`32..1024`), trạng thái nút thân bút (`BUTTON_STYLUS_PRIMARY`) và sự kiện lơ lửng (`ACTION_HOVER_ENTER` / `ACTION_HOVER_MOVE` / `ACTION_HOVER_EXIT` qua `setOnHoverListener`).
- Hoạt động hoàn toàn tự động khi thiết bị có bút (như Tab S9 FE) và hoàn toàn trong suốt, không gây bất kỳ phụ thuộc nào trên thiết bị không có S Pen (như **Samsung Galaxy Tab A9** ở nhà).
