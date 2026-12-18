# AGENTS.md — Quy tắc phát triển & Kiến trúc dành cho AI Agent

Tài liệu này là hợp đồng kỹ thuật bắt buộc cho mọi AI Agent và lập trình viên tham gia phát triển dự án **WiredScreen** trên cả hai môi trường (Máy văn phòng & Máy mục tiêu ở nhà).

---

## 1. Trình tự bắt buộc trước khi bắt đầu bất kỳ Task nào

1. Đọc file `AGENTS.md` này.
2. Đọc `docs/PROGRESS.md` để nắm chính xác trạng thái hiện tại, các hạng mục đã xong, các blocker thực tế và commit gần nhất.
3. Đọc `docs/ROADMAP.md`, `docs/BACKLOG.md` và tài liệu chuyên đề liên quan đến task sắp làm (`docs/ARCHITECTURE.md`, `docs/USB_PROTOCOL.md`, `docs/VIDEO_PIPELINE.md`, `docs/DRIVER_STRATEGY.md`).
4. Chạy `git status` và kiểm tra các thay đổi chưa commit — **tuyệt đối không xóa hoặc ghi đè tùy tiện** công việc dở dang của người dùng.
5. Chạy `scripts\setup\check-environment.ps1` để xác nhận môi trường hiện tại là máy nào (AMD hay NVIDIA, có tablet nào đang cắm).

---

## 2. Nguyên tắc An toàn Hệ thống & Bảo vệ Dữ liệu

- **Không tự ý yêu cầu hoặc leo thang quyền Administrator**, không cài đặt driver hệ thống, không bật Windows Test Signing Mode, không tắt Secure Boot, không sửa chính sách bảo mật/Firewall/Defender hoặc cấu hình mạng khi chưa được người dùng cho phép rõ ràng.
- **Không bảo giờ chụp màn hình thực tế (desktop capture) trên máy tính công ty trong các bài test tự động** nếu chưa được người dùng yêu cầu; luôn dùng khung hình đồ họa tổng hợp (synthetic pattern) khi smoke test encoder.
- **Bảo vệ các thiết bị Android khác**:
  - Khi có nhiều thiết bị Android cùng kết nối, **không bao giờ tự động chọn thiết bị đầu tiên** nếu không khớp thiết bị mục tiêu.
  - Mọi lệnh `adb` thao tác trên thiết bị bắt buộc phải truyền `-s <serial>`.
  - **Không** chạy `adb kill-server` (tránh làm đứt kết nối dự án khác).
  - **Không** chạy `adb reverse --remove-all` (chỉ gỡ đúng cổng `tcp:38451` do WiredScreen tạo).
- **Bảo mật thông tin trong Git**:
  - Không ghi serial thiết bị đầy đủ, tên user Windows, đường dẫn thư mục cá nhân (`C:\Users\...`), IP nội bộ, keystore hoặc thông tin nhạy cảm vào code và tài liệu được commit vào Git.
  - Không bao giờ commit thư mục `.local/`, driver binary (`.dll`, `.sys`, `.cat`), tệp `.zip`, installer `.exe` của bên thứ ba, source snapshot của repository ngoài hoặc tệp `*.display-snapshot.json` cá nhân.

---

## 2B. Định hướng Màn hình Thứ Ba (DisplayPort Dummy Plug) & Chính sách Bảo mật Dependency

- **Phương án chính thức tạo màn hình thứ 3 độc lập**: Người dùng đã chốt sử dụng **DisplayPort / HDMI Dummy Plug** cắm trực tiếp vào GPU (Windows nhận diện như một màn hình vật lý chuẩn thông qua `ExistingDisplayProvider`, hoạt động hoàn toàn với cả Video Pipeline lẫn Touch Input mà **không cần cài đặt bất kỳ Virtual Display Driver bên thứ ba nào**).
- **Không tiếp tục phát triển, không tải thêm và không cài đặt `MttVDD` / Virtual Display Driver bên thứ ba**; giữ nguyên các quy tắc khóa phiên bản (`VERSION.lock.json`, `"installationApproved": false`) và không thay đổi cấu hình driver/bảo mật của Windows:

- **Không tự động cập nhật Virtual Display Driver**, không tự động lấy `latest release`, không tự động pull source upstream.
- **Không tự động thay đổi `third-party/virtual-display-driver/VERSION.lock.json`** và không tự động thay thế mã băm SHA-256 đã được khóa/phê duyệt.
- **Không tự động chạy installer bên thứ ba**, không tự động cài driver, không tự động tải driver khi ứng dụng khởi chạy và không tích hợp Auto Update.
- **Không thay đổi cơ chế bảo mật Windows** (Secure Boot, Test Signing, Defender, Firewall).
- **Luôn kiểm tra chữ ký số (Authenticode + Catalog membership) và checksum SHA-256** qua `scripts/diagnostics/verify-vdd-package.ps1` và `VddPackageVerifier` trước mọi bước chuẩn bị.
- **Phân biệt rạch ròi giữa Xác minh (`Verification`) và Phê duyệt (`Approval`)**: Gói khớp hash/chữ ký nhưng `"installationApproved": false` vẫn ở trạng thái `REVIEW_REQUIRED` và không được phép cài đặt.
- **Không sử dụng kênh Named Pipe chưa được phê duyệt an toàn** (như `\\.\pipe\MTTVirtualDisplayPipe` có SDDL `D:(A;;GA;;;WD)` mở quyền Everyone trong bản `26.12.3`).
- **Mọi phiên bản driver mới đều phải được đánh giá bảo mật lại từ đầu**; giữ nguyên phiên bản đã phê duyệt cho tới khi người dùng có quyết định thay đổi rõ ràng.

---

## 3. Nguyên tắc Tương thích Đa Môi trường (Zero Hardcoding)

Sản phẩm phải chạy tốt trên cả hai cấu hình:
- **Environment A (Dev/Office)**: AMD Ryzen 7 5700G + Radeon Graphics tích hợp + Samsung Galaxy Tab S9 FE.
- **Environment B (Primary Target/Home)**: Intel Core i5-12400F + NVIDIA RTX 4060 + Samsung Galaxy Tab A9 (`1340 x 800 @ 60Hz`, **USB 2.0**).

Quy tắc bắt buộc:
- **Không hardcode** tên GPU, hãng CPU, serial Android, độ phân giải màn hình, đường dẫn JDK/Android SDK/.NET.
- **Không nạp cứng DLL độc quyền hãng GPU**: Mọi lệnh kiểm tra `nvEncodeAPI64.dll` hoặc `amfrt64.dll` phải dùng `NativeLibrary.TryLoad` và có nhánh dự phòng qua Media Foundation Hardware/Software MFT.
- **Luôn tính tới giới hạn băng thông USB 2.0 (~280–320 Mbps thực tế, mục tiêu video 15–25 Mbps)** của Galaxy Tab A9: không thiết kế pipeline phụ thuộc USB 3.0 hoặc truyền raw/PNG/JPEG từng frame.

---

## 4. Kiến trúc & Coding Conventions

### 4.1. Windows (`windows/`)
- Ngôn ngữ & nền tảng: **C# 12 / .NET 8.0 LTS**, giao diện **WPF (MVVM)**.
- Mọi tác vụ I/O (ADB process, TCP socket, Media Foundation/DXGI probe) phải chạy bất đồng bộ ngoài UI thread.
- Phân tách rõ trách nhiệm:
  - `WiredScreen.Core`: Models, Protocol framing, CRC-32, Session HMAC, Interfaces (`IDeviceDiscovery`, `IVideoEncoderProbe`, `IVideoEncoder`, `ITransport`, `IPerformanceMonitor`).
  - `WiredScreen.Encoder`: Phát hiện DXGI GPU, runtime probe an toàn và bộ mã hóa H.264 (`CrashDiagnosticsService.EnableExperimentalGpuZeroReadback` giữ cứng bằng `false`).
  - `WiredScreen.Input`: Điều khiển cảm ứng đa điểm nguyên bản (`InitializeTouchInjection`/`InjectTouchInput`), bàn di chuột (`SendInput`), ánh xạ 3 không gian tọa độ (`CoordinateMapper`), kiểm soát quyền điều khiển từ Host và chống kẹt thao tác khi mất kết nối.
  - `WiredScreen.Transport`: Quản lý ADB (`AdbClient`) và vận chuyển TCP Loopback (`127.0.0.1` duy nhất, không bind `0.0.0.0`).
  - `WiredScreen.App`: Giao diện người dùng tiếng Việt tối giản, chuyên nghiệp, log giới hạn dung lượng (ring buffer).
  - `WiredScreen.Tests`: Kiểm thử tự động xUnit.

### 4.2. Android (`android/`)
- Ngôn ngữ & giao diện: **Kotlin**, **Jetpack Compose**, **Coroutines**, `SurfaceView` + `MediaCodec` cho giải mã phần cứng.
- Tuân thủ nghiêm vòng đời (`onStart` / `onStop`): dừng socket/coroutine khi ứng dụng thoát hoặc tắt màn hình ở giai đoạn chưa chạy foreground streaming, không để rò rỉ tài nguyên hoặc tốn pin ngầm.
- Giao diện tự thích ứng kích thước màn hình ở chế độ `sensorLandscape`, không khóa cứng kích thước của Tab S9 FE để tránh vỡ bố cục trên Tab A9 (`8.7 inch, 1340x800`).
- Chỉ kết nối socket về `127.0.0.1` (kèm `network_security_config.xml` chặn cleartext ra ngoài loopback).

---

## 5. Quy tắc Trung thực Kỹ thuật & Kiểm thử

- **Không giả lập trạng thái `Connected`**, không sinh số liệu FPS/latency giả.
- Phân biệt rạch ròi giữa:
  1. Phát hiện GPU.
  2. Liệt kê tên encoder.
  3. Khởi tạo được encoder.
  4. Mã hóa thành công frame thực tế.
  5. Streaming ổn định thời gian dài.
- Phân biệt rõ **USB Ping RTT** với **End-to-End Display Latency** (Capture + Encode + USB + Decode + Present).
- Mọi mục chưa thể kiểm chứng trên thiết bị vật lý phải được ghi rõ là `BLOCKED` hoặc `NOT TESTED` kèm nguyên nhân trung thực trong `docs/TEST_CASES.md` và `docs/PROGRESS.md`.

---

## 6. Quy trình kết thúc mỗi Task

1. Build sạch cả Windows (`0 Error`) và Android (`assembleDebug` thành công), chạy toàn bộ unit test.
2. Cập nhật `docs/PROGRESS.md`, `docs/TEST_CASES.md`, `docs/BUGS.md` (nếu có lỗi phát sinh), `docs/DECISIONS.md` và `CHANGELOG.md`.
3. Kiểm tra `git status` và `git diff` để chắc chắn không lọt file rác, binary lớn hoặc dữ liệu nhạy cảm.
4. Tạo commit Git cục bộ với thông điệp chuẩn Conventional Commits (`feat:`, `fix:`, `docs:`, `refactor:`, `test:`). **Không tự ý `git push`** lên remote khi chưa có yêu cầu trực tiếp của người dùng.
