# Lộ trình Phát triển Chính thức (ROADMAP)

## Tổng quan Trạng thái Lộ trình

```mermaid
flowchart TD
    T1["TASK 01: Foundation, Hardware Inspection & USB PoC (HOÀN TẤT)"] --> T2["TASK 02: Display Management (HOÀN TẤT — Chốt DP/HDMI Dummy Plug)"]
    T2 --> T3["TASK 03: Production USB Streaming Transport (HOÀN TẤT)"]
    T3 --> T4A["TASK 04A: First Live Screen — HW Encode/Decode & SurfaceView (HOÀN TẤT)"]
    T4A --> T5["TASK 05–06: Independent Cursor 165Hz, Direct Touch & Trackpad (HOÀN TẤT)"]
    T5 --> T9["TASK 09–09J.2: UI/UX Redesign, Startup & Persistence (HOÀN TẤT)"]
    T9 --> T10["TASK 10–10.3: System Tray, Automation & One-Click Presentation (HOÀN TẤT)"]
    T10 --> T11["TASK 11–11.2: Performance Optimization & Stability (HOÀN TẤT v0.11.0)"]
    T11 --> T12["TASK 12: Product Finalization & Release Packaging (v1.0.0-rc1 — RELEASE CANDIDATE)"]
    T12 --> T17["TASK 17: Virtual Display Lifecycle & Emergency Recovery (P0 — CODE DONE / PENDING LIVE ACCEPTANCE)"]
    T17 --> T13["TASK 13: Multi-Hardware Acceptance & Long-Term Stability (v1.0.0)"]
```

---

## Chi tiết Tiến độ Từng Milestone

### TASK 01 — Foundation & USB Proof of Concept (**HOÀN TẤT**)
- Kiểm tra môi trường, smoke test encoder phần cứng, khởi tạo Git, xây dựng Windows Host v0.1 & Android Client v0.1, xác minh handshake HMAC + Ping + truyền nhị phân hai chiều `150.71 Mbps` trên Samsung Galaxy Tab S9 FE.

### TASK 02 — Display Management & Virtual Display (**HOÀN TẤT PHẦN MỀM — CHỜ CÀI DRIVER TRÊN PC NHÀ**)
- Đã hoàn thiện `WiredScreen.Display` (`ExistingDisplayProvider`, `VirtualDisplayProvider` tích hợp `MttVDD` IddCx UMDF2 qua XML + Named Pipe `MTTVirtualDisplayPipe`, `TestPatternProvider`, và tự động nhận biết cắm/rút màn hình).
- Phần cài đặt driver hệ thống `MttVDD` lên Windows 11 được giữ ở trạng thái `PENDING HOME TEST` để bảo toàn tuyệt đối chính sách máy tính công ty.

### TASK 03 — Production USB Transport (**HOÀN TẤT**)
- Đã nâng cấp `AdbReverseLoopbackTransport` với giao thức nhị phân mở rộng (`STREAM_CONFIG`, `STREAM_START`, `STREAM_STOP`, `VIDEO_CONFIG`, `VIDEO_FRAME`, `REQUEST_KEYFRAME`, `STREAM_STATS`, `STREAM_ERROR`), hàng đợi giới hạn 3 khung, cổng Backpressure trước khi encode, Heartbeat RTT tự động và phục hồi phiên không rò rỉ tài nguyên.

### TASK 04A — First Live Screen MVP (**HOÀN TẤT TRÊN THIẾT BỊ THẬT**)
- Đã đưa vào hoạt động thực tế toàn bộ đường ống `Windows Capture -> AMDh264Encoder (Hardware) -> USB Loopback -> Android c2.exynos.h264.decoder (Hardware) -> Fullscreen SurfaceView` trên **Samsung Galaxy Tab S9 FE** ở cả 30 FPS và 60 FPS (kiểm chứng trực tiếp với Test Pattern chuyển động và Cửa sổ WPF Windows thực tế, đồng thời hỗ trợ sẵn DXGI Desktop Duplication cho màn hình vật lý chính/phụ).

### TASK 09–09J.2 — UI/UX Redesign, Startup Performance & Input Persistence (**COMPLETED**)
- Hoàn thiện giao diện Fluent tối giản tiếng Việt, tối ưu khởi động UI-first (`~700–770 ms` first content rendered), `UserSettingsService` (`settings.json` atomic + backup `.bak` + autosave `350 ms`), tách `PreferredInputMode` vs `EffectiveInputMode` vs `IsInputAuthorized`, và kích hoạt cảm ứng thống nhất `ApplyPreferredInputModeAsync()`.

### TASK 10–10.3 — Smart Automation, System Tray & One-Click Presentation (**COMPLETED**, `v0.10.3`)
- System Tray High-DPI, Single Instance per-user, khởi động cùng Windows (`HKCU Run`), theo dõi USB qua `adb track-devices`, `AutoStartCoordinator`, command thống nhất `StartPresentationAsync(trigger)`, và sửa lỗi P0 một lần nhấn hoàn thành trình chiếu (`5/5` cold-launch UI Automation `PASS`).

### TASK 11–11.2 — Performance Optimization & Stability Verification (**COMPLETED**, `v0.11.0`)
- Tối ưu `BgraToNv12Converter.ConvertDirect1To1` (strip-partitioned tối đa 8 dải, bit-exact BT.709), tắt cập nhật chuỗi chẩn đoán khi ẩn xuống System Tray.
- Kiểm chứng A/B có kiểm soát (`CPU Avg -7.8%`, `Median -11.4%`, `P95 -7.5%`), leak test `100` chu kỳ full NVENC không `GC.Collect()` (zero leak), frame pacing `0` frame `>33.3 ms`.

### TASK 12 — Product Finalization, First-Run Experience & Release Packaging (**RELEASE CANDIDATE `v1.0.0-rc1` — IMPLEMENTED / PENDING VERIFICATION**)
- Đồng bộ version nguồn duy nhất (`VERSION.txt` = `1.0.0-rc1`, Windows `1.0.0-rc1`, Android `versionCode=12`, `versionName=1.0.0-rc1`).
- Tách bộ đếm chẩn đoán drop (`StaleRawOverwrites`, `TransportBackpressureDrops`, `EncoderDrops`).
- Xử lý **Windows Lock/Unlock & Sleep/Wake recovery** (`SystemEvents.SessionSwitch` / `PowerModeChanged`) và **First-Run Onboarding Wizard 7 bước** (`SchemaVersion = 4`).
- Script build/đóng gói self-contained `win-x64` (`scripts/build-release.ps1`), Portable ZIP (`ARTIFACT CREATED`), APK Release chưa ký (`ARTIFACT CREATED`), `THIRD-PARTY-NOTICES.txt`, `Huong-dan-su-dung.html`, script Inno Setup 6 (`packaging/windows/WiredScreen.iss` — **`BLOCKED`** do máy chưa cài `ISCC.exe`).

### TASK 13 — Multi-Hardware Acceptance & Long-Term Stability *(Chưa bắt đầu — mục tiêu `v1.0.0` chính thức)*
- Nghiệm thu đầy đủ trên máy sạch Windows mới, PC AMD Ryzen 7 5700G + Radeon Graphics, PC NVIDIA RTX 4060 + Samsung Galaxy Tab A9 (USB 2.0), `B06` full 30 phút không gián đoạn và benchmark game `G01–G06`.
- Ký số release keystore cho Android và Authenticode cho Windows khi sẵn sàng phát hành công khai.

### Hạng mục Sau `v1.0` *(DEFERRED / BACKLOG)*
- GPU-native optimization (`EnableExperimentalGpuZeroReadback = false`).
- Hybrid S Pen + Finger (`PT_PEN`).
- Control Deck (thanh phím tắt nhanh).
- AOAP (không cần bật USB Debugging).
- Multi-device support.

---

## Tính năng Thử nghiệm Đã Tạm dừng

### Independent Chrome Touch (Task 09A–09G.1) — **DEFERRED — Experimental feature archived**
- Đã dừng phát triển và khôi phục nhánh làm việc ổn định về **Task 09 (`715c6be`, `v0.9.0`)** sử dụng **Native Direct Touch** + **Trackpad** + **Independent Cursor Overlay (Task 05)**.
- Toàn bộ mã nguồn thử nghiệm (`browser-extension/`, `WiredScreen.NativeHost/`, `HybridInputRouter`, `MultiTouchGestureEngine` và lịch sử `09A–09G.1`) được bảo toàn nguyên vẹn tại nhánh Git cục bộ `archive/independent-chrome-touch` (`b3ae119`).
