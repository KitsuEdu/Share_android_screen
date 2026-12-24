# CHANGELOG — WiredScreen

## Task 17 — Virtual Display Lifecycle, Emergency Recovery & Product Stabilization (P0)

- Thêm persistent atomic session journal (`VirtualDisplaySessionJournal.cs`) với SHA-256, `HostPid` + `HostProcessStartUtcTicks` (chống PID reuse) và xử lý an toàn sau reboot/mất điện.
- Thêm watchdog nhẹ `--watch-virtual-session` (`VirtualDisplayRecoveryHelper.cs`) chỉ chạy trong phiên màn hình ảo, chờ theo OS process handle, không polling, không yêu cầu Admin.
- Thêm entry point độc lập `--recover-displays` và cửa sổ khôi phục khẩn cấp (`EmergencyRecoveryWindow`) kèm preview màn hình bị ảnh hưởng / được bảo vệ, cùng chế độ `--recover-only`.
- Bổ sung vào `Cài đặt > Màn hình > Màn hình ảo`: 9 trạng thái tiếng Việt, 5 nút quản lý CCD, 6 tùy chọn vòng đời tự động và 3 nút thao tác driver nâng cao có cảnh báo + xác nhận UAC (`MttVddAdminAction.cs`).
- Bổ sung menu System Tray cho màn hình ảo (`Bật màn hình ảo`, `Tắt màn hình ảo`, `Dọn màn hình tồn đọng`, `Khôi phục màn hình`, `Thoát và dọn dẹp`).
- Sửa lỗi gọi `Close()` đệ quy trong `MainWindow_OnClosing`.

## Task 14E.1 · 1.1.0-alpha.7

- Thêm giao dịch bổ sung độ phân giải MttVDD đã cài và xác minh output Windows. Hỗ trợ sao lưu, reload và khôi phục.

## 1.1.0-alpha.6

- Thêm chẩn đoán PnP/CCD của màn hình ảo, đề xuất cấu hình dựa trên bộ giải mã tablet và tùy chọn xem lại hoặc khôi phục đề xuất trong Hình ảnh.

## Task 14D.2 — 1.1.0-alpha.5

- Bản Alpha.5 xác minh bốn mode MttVDD mới sau reload có kiểm soát và chạy native 2304 × 1440 trên Galaxy Tab S9 FE. Pipeline streaming giữ nguyên. Xem [kết quả Task 14D.2](docs/VIRTUAL_DISPLAY_ALPHA5_TESTS.md).

## Task 14D.1 — 1.1.0-alpha.4

- Auto giữ độ chi tiết khi chọn mode tương thích. XML gốc được sao lưu; dự thảo chưa áp dụng vì thiếu đường reload và rollback đã phê duyệt. Xem [kết quả Task 14D.1](docs/VIRTUAL_DISPLAY_ALPHA4_TESTS.md).

## Task 14D — 1.1.0-alpha.3

- Alpha lấy kích thước nguồn DXGI cho thẻ chất lượng và xác minh mode màn hình ảo công bố bằng CCD. Live: Tab S9 FE nhận 1152×720 @ 60 Hz từ target ảo, dừng về inactive. Xem [kết quả và giới hạn](docs/VIRTUAL_DISPLAY_ALPHA3_TESTS.md).

## [1.1.0-alpha.2] — Task 14C.1

- Tự dò và chọn đúng màn hình ảo đã liên kết khi khởi động. Lưu chế độ tự quản lý, chính sách dừng và tần số ưu tiên.
- Tích hợp bật/tắt qua CCD trong luồng UI, gồm bắt đầu từ inactive và dừng ngay theo chính sách Tắt màn hình ảo. Gom các công cụ chẩn đoán vào Tùy chọn nâng cao.

## [1.1.0-alpha.1] — Task 14C

- Thử nghiệm quản lý một màn hình MttVDD đã có bằng Windows CCD, gồm liên kết, dry run strict, bật/tắt theo chính sách phiên và khôi phục có checksum. Bản thử nghiệm dùng thư mục cấu hình riêng.
- Hiển thị riêng bộ đếm ghi đè khung thô và nghẽn truyền. Sửa định dạng P95 trên giao diện chẩn đoán.

## [1.0.0-rc2] — Kiểm chứng Task 14B

- Xác minh RC2 phát hình qua USB trong 5 phút với MttVDD `25.7.23` sau khi TwinDesk và các helper đã thoát. Galaxy Tab S9 FE nhận hình, cảm ứng và con trỏ hoạt động.

## [1.0.0-rc2] — Xác minh build cục bộ ngày 2026-12-21

- Build lại Windows Release từ `723612c` và đối chiếu metadata EXE với commit nguồn. Windows đạt 129/129 kiểm thử. Android `assembleDebug` thành công và đạt 6/6 kiểm thử.

## [1.0.0-rc1] — 2026-12-20 (Task 12 & 12.1 — Release Packaging, ADB Onboarding & Signing Workflow)

### Task 12.1 — Đã bổ sung (Added / Changed)
- **ADB Setup trong Onboarding**: thêm `AdbPlatformToolsImporter` (kiểm tra path traversal, giới hạn dung lượng, kiểm tra `adb.exe` + DLL bắt buộc, giải nén an toàn vào `%LOCALAPPDATA%\WiredScreen\tools\platform-tools`, không sửa `PATH`) cùng hai nút `"Tải công cụ kết nối"` và `"Chọn tệp đã tải"` ở bước 2.
- **Android Release Signing workflow**: cấu hình `android/app/build.gradle.kts` đọc biến môi trường hoặc `%LOCALAPPDATA%\WiredScreen\signing\signing.properties` (ngoài repo); thêm `scripts/setup-android-signing.ps1` nhập mật khẩu che ký tự cục bộ.
- **Release Manifest & Hygiene**: `scripts/build-release.ps1` truyền `-p:SourceRevisionId=<HEAD>`, audit Portable ZIP, **loại bỏ unsigned APK khỏi thư mục phát hành cuối cùng**, và tạo `RELEASE-MANIFEST.json` kèm `SHA256SUMS.txt`.
- **Kiểm thử**: xUnit `Release` **`128/128 PASS` (`0 Failed, 0 Skipped, 25 s`)**.

### Task 12 — Đã thêm (Added)
- **Nguồn phiên bản duy nhất (`VERSION.txt`)**: đồng bộ `v1.0.0-rc1` cho Windows Host (`FileVersion=1.0.0.1`, `AssemblyVersion=1.0.0.0`, `AppVersionDisplay` đọc động `AssemblyInformationalVersionAttribute`) và Android Client (`versionCode=12`, `versionName=1.0.0-rc1`).
- **First-Run Onboarding Wizard (7 bước)**: `FirstRunOnboardingWindow` (Fluent UI) kèm nút mở lại tại `Settings > Giới thiệu`; nâng `UserSettingsService` lên `SchemaVersion = 4` (tự migrate người dùng cũ với `OnboardingCompleted = true` để không làm phiền).
- **Windows Lock/Unlock & Sleep/Wake recovery**: tự dừng capture/input an toàn khi khóa màn hình hoặc ngủ đông (`SessionSwitch` / `PowerModeChanged`), ghi nhớ phiên đang phát và tự khôi phục khi mở khóa nếu không bị Manual Stop.
- **Đóng gói phát hành**: `scripts/build-release.ps1` (self-contained `win-x64` Portable ZIP, Android `assembleRelease`, lọc PDB/secrets/settings, sinh `SHA256SUMS.txt`), `packaging/windows/WiredScreen.iss` (Inno Setup 6 per-user), `packaging/THIRD-PARTY-NOTICES.txt`, `packaging/Huong-dan-su-dung.html`.

### Đã cải thiện (Changed)
- **Tách riêng bộ đếm drop** trong `HostStreamStatistics` & báo cáo chẩn đoán ẩn danh: `StaleRawOverwrites`, `TransportBackpressureDrops`, `EncoderDrops` (giữ `DroppedPreEncodeFrames` để tương thích ngược, không thay đổi pipeline).

### Đã kiểm thử & Trạng thái phát hành (Tests & Packaging)
- xUnit `Release` (toàn bộ, không skip): **`125/125 PASS` (`0 Failed, 0 Skipped, 25 s`)**.
- Portable ZIP (`67.71 MB`): **`ARTIFACT CREATED`** (đã kiểm chứng giải nén vào đường dẫn tiếng Việt có khoảng trắng).
- Android Release APK (`6.67 MB`, `lintVitalRelease PASS`): **`ARTIFACT CREATED (unsigned — chưa có release keystore)`**.
- Windows Setup `.exe` (Inno Setup 6): **`BLOCKED`** (máy hiện tại chưa cài `ISCC.exe`; script `.iss` đã sẵn sàng).

## [0.11.0] — 2026-12-20 (Task 11 — Performance Optimization & Stability)

### Đã tối ưu (Performance)
- **`BgraToNv12Converter.ConvertDirect1To1`**: chia strip liên tục (tối đa 8 dải thay vì 600 slice/frame) kết hợp nạp pixel `uint` 32-bit, giữ bit-exact chuẩn BT.709 Studio Range.
- **Chạy nền System Tray**: thêm `SetUiWindowHidden(bool hidden)` bỏ qua cập nhật/format chuỗi chẩn đoán UI khi cửa sổ đang ẩn xuống khay hệ thống, đồng bộ lại tức thì khi mở cửa sổ.

### Đã thêm (Added)
- Script benchmark nội bộ `scripts/diagnostics/benchmark-performance.ps1` (CPU/RAM/GPU per-engine/Threads/Handles/ADB, xuất CSV/JSON).
- Báo cáo hiệu năng & quy trình benchmark game `G01–G06` tại `docs/PERFORMANCE.md`.
- Bộ test `Task11PerformanceTests` (bit-exact BT.709, throughput `1920×1200`, 20 chu kỳ khởi tạo/hủy).

### Đã kiểm thử (Tests)
- Windows `Debug` & `Release`: `0 Warning, 0 Error` (`v0.11.0`).
- xUnit `Release` (toàn bộ, không skip): **`125/125 PASS` (`0 Failed, 0 Skipped, 25 s`)**.
- Live `Release` (`PID=18816`): `SINGLE_CLICK_STREAMING=True`, `B02_IDLE` Private `105.6 MB` / GPU `0%`, `STREAMING` WS `273.7 MB` (`-6.3 MB` so với baseline `v0.10.3`).

## [0.10.3] — 2026-12-19 (Task 10.3 — P0 Fix: One-Click Presentation)

### Đã sửa (Fixed)
- **P0 — Một lần nhấn `"Bắt đầu trình chiếu"` không còn bị dừng ở `Đã kết nối qua USB`**:
  - Sửa lỗi `AdbReverseLoopbackTransport.StartSessionAsync()` gọi `DisconnectAsync("Restarting session")` phát ra `ConnectionState.Disconnected` làm `MainViewModel.ApplyTransportState` gọi `ClearAutoStartOnDisconnect()` xóa mất `Pending=True, OneClick=True` của Click #1 sau `9 ms`. Thêm cờ `_isStartingSession` trong `ConnectAsync()`.
  - Bảo vệ `HandleUsbTopologyEventAsync` không gọi `BeginNewSession()` khi đã có yêu cầu trình chiếu đang hoạt động và lưu `_lastSeenDeviceHash` trước `ConnectAsync()`.

### Đã thêm (Added)
- `PresentationFlowLogger` ghi `%LOCALAPPDATA%\WiredScreen\diagnostics\presentation-flow.log` (giới hạn `512 KB`, không ghi dữ liệu nhạy cảm hay log từng frame).

### Đã kiểm thử (Tests)
- Windows `Debug` & `Release`: `0 Warning, 0 Error` (`v0.10.3`).
- xUnit `Release` (toàn bộ, không skip): **`122/122 PASS` (`0 Failed, 0 Skipped, 21 s`)**.
- **UI Automation thật (5 chu kỳ cold-launch liên tiếp, `AutoPresentOnUsb=false`)**: **5/5 PASS** với `Clicks=1 Reqs=1 Starts=1 Stream=True Sent=True Dec=True Stage16=True Input=True` (`2946–6394 ms`).

## [0.10.2] — 2026-12-19 (Task 10.2 — Unified Connection & Streaming Experience)

### Đã thay đổi (Changed)
- **Unified Session Command (`StartPresentationAsync`)**: hợp nhất luồng kết nối + xác thực + chuẩn bị màn hình + phát hình + kích hoạt điều khiển vào một command duy nhất dùng chung cho Main Window, System Tray, cắm USB tự động, Startup và Reconnect.
- **Main Window nút chính**: bỏ bước `"Kết nối thiết bị"` độc lập; nút chính luôn là **`"Bắt đầu trình chiếu"`** (1 lần nhấn cho cả khi tự động TẮT), hiển thị **`"Chờ kết nối USB"`** (disabled) khi chưa có thiết bị, **`"Đang chuẩn bị…"`** + thanh tiến trình khi đang khởi tạo, **`"Dừng trình chiếu"`** khi đang phát.
- **Settings schema v3**: gộp 2 công tắc `AutoConnectUsb` + `AutoStartStreaming` thành **`Tự động trình chiếu khi cắm USB`** (`AutoPresentOnUsb`) với migration an toàn (chỉ bật nếu cả hai cờ cũ đều bật). Thêm hướng dẫn & nút ghi nhớ thiết bị ngay tại chỗ khi chưa có thiết bị tin cậy.
- **System Tray**: đồng bộ menu dùng chung `StartPresentationAsync(PresentationTrigger.SystemTray)` và công tắc `Tự động trình chiếu khi cắm USB`.

### Đã sửa (Fixed)
- Sửa lỗi `RefreshDevicesAsync()` chưa cập nhật `SetUiState(AppUiState.DeviceDetected / Disconnected)` và `RefreshCommandStates()` thiếu `PrimaryActionCommand?.RaiseCanExecuteChanged()` (phát hiện trực tiếp qua UI Automation trên bản chạy thật).

### Đã kiểm thử (Tests)
- Windows `Debug` & `Release`: `0 Warning, 0 Error` (`v0.10.2`).
- xUnit `Release` (toàn bộ, không skip): **`122/122 PASS` (`0 Failed, 0 Skipped, 22 s`)**.
- Live UI Automation (`PID=2932`): `FIRST_CONTENT_RENDERED = 732.6 ms`, Home **`[Enabled=True] 'Bắt đầu trình chiếu'`**, `Settings > Kết nối` chỉ còn 2 công tắc sạch, `v0.10.2`, `INSTANCE_COUNT = 1`.

## [0.10.1] — 2026-12-19 (Task 10.1 — Auto Streaming Fix & One-Click Connection)

### Đã sửa (Fixed)
- **Cross-thread `RefreshDevicesAsync()`**: sửa lỗi gọi `RefreshDevicesAsync()` từ background thread trong `InitializeAsync` và `HandleUsbTopologyEventAsync` gây `TaskScheduler.UnobservedTaskException` (`InvalidOperationException`) và làm `DEVICE_DISCOVERY_DONE` không bao giờ hoàn tất.
- **Race condition `AutoStartStreaming`**: thêm `AutoStartCoordinator` (state machine thuần, thread-safe, event-driven) giữ yêu cầu chờ qua các race `IsBusy` / `_automationGate` / `DisplayDiscovery` / `Handshake`, bảo đảm chỉ gọi `StartStreamingAsync` tối đa 1 lần mỗi phiên, có timeout một lần `20s` và thông báo lỗi rõ ràng.
- Sửa `CopySanitizedReportAsync` đọc `AppVersionDisplay` thay vì `v0.9.0` cứng.

### Đã thêm (Added)
- **One-Click Connection**: khi bật `AutoStartStreaming`, nút chính hiển thị **`"Kết nối và phát hình"`** và chạy thống nhất luồng kết nối → xác thực → chuẩn bị màn hình → phát hình → áp dụng `PreferredInputMode`. Khi tắt vẫn giữ nguyên quy trình 2 bước thủ công.
- 14 unit test mới trong `Task10_1AutoStartCoordinatorTests` bao phủ toàn bộ kịch bản T01–T18 của state machine (`121/121 PASS`, `0 Skipped`).

### Đã kiểm thử (Tests)
- Windows `Debug` & `Release`: `0 Warning, 0 Error` (`v0.10.1`).
- xUnit `Release` (toàn bộ, không loại trừ): **`121/121 PASS` (`0 Failed, 0 Skipped, 21 s`)**.
- Live `Release` (`PID=4008`): `DEVICE_DISCOVERY_DONE | 857ms` hoàn tất sạch, `0` `UnobservedTaskException`, `INSTANCE_COUNT=1`.

## [0.10.0] — 2026-12-19 (Task 10 — Smart Automation & System Tray)

### Đã thêm (Added)
- **System Tray (`SystemTrayService`)**: biểu tượng vector sắc nét High-DPI, menu ngữ cảnh động theo trạng thái thực tế, tự khôi phục sau Explorer restart (`TaskbarCreated`), thông báo giới hạn tần suất và tùy chọn `Tiếp tục chạy nền khi đóng cửa sổ`.
- **Single Instance (`SingleInstanceManager`)**: khóa Mutex theo user + Named Pipe ACL nội bộ (không mở port mạng), tự kích hoạt cửa sổ cũ và thoát ngay instance phụ (`Environment.Exit(0)`).
- **Khởi động cùng Windows (`WindowsStartupService`)**: đăng ký per-user `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\WiredScreen` hỗ trợ `--startup --minimized` (mặc định **TẮT**, không cần quyền Admin, không sửa HKLM).
- **Theo dõi USB theo sự kiện (`UsbDeviceMonitorService`)**: dùng `adb track-devices` với debounce `250 ms` và backoff `2–30 s` (không polling liên tục, không `adb kill-server`).
- **Smart Automation (`MainViewModel.Automation.cs`)**: `AutoConnectUsb`, `AutoLaunchAndroidClient` (một lần mỗi phiên cắm qua `WakeClientForAutoConnectAsync`), `AutoStartStreaming`, `ReconnectGracePeriodSeconds` (`5/10/15/30/60 s`), danh sách **Thiết bị đã tin cậy** lưu hash `SHA-256` (không lưu serial thô), tôn trọng thao tác `Dừng phát hình` / `Ngắt kết nối` thủ công. Mọi tùy chọn tự động đều mặc định **TẮT**.
- Nâng `UserSettingsService` lên schema v2 (giữ tương thích ngược với cấu hình v1 hiện có).

### Đã sửa (Fixed)
- Sửa race condition trong `AdbReverseLoopbackTransport.HandleClientSessionAsync` (đặt `IsClientAuthenticated = false` và `FailAllPendingRequests` trước khi await background loops với timeout `2 s`), giúp test 20 chu kỳ Android Resume ổn định 100% (`107/107 PASS`, `0 Skipped`).
- Cập nhật `MainViewModel.cs` đồng bộ menu khay hệ thống khi trạng thái kết nối, streaming, thiết bị hoặc profile thay đổi và dùng `ReconnectGracePeriodSeconds` thay vì cứng `15 s`.

### Đã kiểm thử (Tests)
- Windows `Debug` & `Release`: `0 Warning, 0 Error` (`v0.10.0`).
- xUnit `Release` (toàn bộ, không loại trừ): **`107/107 PASS` (`0 Failed, 0 Skipped, 22 s`)**.
- Live `Release` binary: `FIRST_CONTENT_RENDERED = 767.8 ms`, `IDLE_CPU_PCT = 0.00%`, `WS = 146–149 MB`, Single Instance xác nhận `INSTANCE_COUNT = 1`.

## [Unreleased] — Task 09J

- Thêm `UserSettingsService` (`%LOCALAPPDATA%\WiredScreen\settings.json`, schema v1, ghi atomic + backup `.bak`, debounced autosave `350 ms`, flush khi đóng app, migration an toàn từ `.local/ui-settings.json`).
- Thêm `MainViewModel.Persistence.cs` khôi phục toàn bộ cài đặt App / PC / Per-Tablet, mặc định `PreferredInputMode = DirectTouch`, triển khai preset chất lượng thực tế (`Tiết kiệm` / `Cân bằng` / `Sắc nét` / `Tùy chỉnh`) và lọc dropdown màn hình sạch (`UserDisplaySources`).
- Thêm Fluent `ComboBox` (`MinHeight="36"`, popup giới hạn theo chiều rộng control) và `FluentToggleSwitchStyle` trong `Controls.xaml` (sửa `SurfaceSelectedBrush`/`CardBackgroundBrush` về đúng brush của Light/Dark theme).
- Gỡ bỏ nhãn enum thô khỏi `StreamProfile.DisplayName` (`AUTO_NATIVE`, `TAB_S9_FE_RECOMMENDED`, `TAB_A9_TARGET`) và đổi `EXACT MATCH` → `Đã nhận diện`.
- Kiểm thử: Release build `0 Warning, 0 Error`, xUnit Release `107/107 PASS`, kiểm chứng chạy thật từ `$env:TEMP` (`OPEN_MS=779 ms`, `settings.json` ghi thành công).

## [Unreleased] — Task 09I

- Bổ sung `StartupPerformanceLogger` và `EncoderProbeCache` (cache capability H.264 24h, không benchmark lại mỗi lần mở app).
- Chuyển `InitializeAsync` sang UI-first không khóa `IsBusy`, chạy song song display discovery, ADB/device discovery và encoder probe với `CancellationTokenSource`.
- Thêm `UiPresentationMapper` và tinh gọn ngôn ngữ tiếng Việt tự nhiên cho toàn bộ dropdown/trạng thái trong Settings.
- Tổ chức lại `Settings > Hình ảnh` (supporting text rõ ràng, `MinHeight="34"`, nhóm **Thiết lập nâng cao** mặc định thu gọn).
- Xác nhận Release build `0 Warning, 0 Error`, xUnit Release `105/105 PASS`, warm startup `FIRST_CONTENT_RENDERED = 700.7 ms`, tổng init nền `948.6 ms` (PID `21388`).

Mọi thay đổi đáng chú ý của dự án **WiredScreen** được ghi nhận tại tài liệu này theo chuẩn [Keep a Changelog](https://keepachangelog.com/vi/1.0.0/).

---

## [0.9.0] — 2026-12-19 (Task 09 — UI/UX Redesign & Streaming State Management)

### Đã sửa (Fixed)
- **P0 — Stale Streaming State sau khi rút cáp USB và hết 15 giây reconnect**:
  - `SmartDisplayLifecycleManager` bổ sung `_graceGeneration`, `PeriodicTimer(1s)`, `GraceCountdownUpdated`, `GracePeriodExpired`, `CancelGracePeriod()`, chống tạo trùng grace timer và lọc sự kiện từ timer cũ.
  - `MainViewModel.UiState.cs` bổ sung `CancelGracePeriodAndEndSessionAsync(reason)`: dừng input & release toàn bộ contact, stop & await capture/encoder/cursor workers, xóa video queue, thực thi chính sách màn hình (`DisableDummyPlug` / `RestorePreSession`), lưu thống kê `"Phiên gần nhất"`, reset toàn bộ live metrics về `"--"`, và chuyển trạng thái UI dứt khoát về `Disconnected` / `Ready` / `RecoveryRequired`.
  - Bỏ qua các callback `StatisticsUpdated` và `ClientStatsReceived` đến muộn khi `!_streamingCoordinator.IsStreaming`.

### Đã thay đổi (Changed)
- **Thiết kế lại hoàn toàn giao diện Windows Host (`MainWindow.xaml`)** theo phong cách **Minimal Native Windows 11 Fluent-inspired** (`520 x 640 DIP`, resizable, tiếng Việt có dấu):
  - Bộ `ResourceDictionary` dùng chung (`LightTheme.xaml`, `DarkTheme.xaml`, `Controls.xaml`) + `ThemeManager` (`System` / `Light` / `Dark`).
  - Trang chủ tối giản với minh họa vector PC ↔ USB ↔ Tablet theo trạng thái thực tế, **1 nút hành động chính duy nhất (`46 DIP`)** đổi theo `AppUiState` (12 trạng thái), 3 hàng Quick Settings (`Màn hình`, `Chất lượng hình ảnh`, `Điều khiển`) và Footer (`USB`, `Chẩn đoán`, `v0.9.0`).
  - Tách riêng trang **Cài đặt** (7 mục: `Chung`, `Màn hình`, `Hình ảnh`, `Điều khiển`, `Kết nối`, `Nâng cao`, `Giới thiệu`) và trang **Chẩn đoán kỹ thuật** (hiển thị `"--"` khi không phát, `Sao chép báo cáo`, `Mở thư mục log`, `Kiểm tra độ nét`) — giữ nguyên 100% tính năng Task 01–08B.
- Đồng bộ phiên bản Windows Host & Android Client lên `v0.9.0` (`versionCode = 11`).

### Đã kiểm thử (Tests)
- Bổ sung `Task09StateManagementTests` (6 kịch bản vòng đời grace period, reconnect, cancel idempotent, duplicate disconnect, app exit during grace period, auto-manage off).
- Tổng kết quả: **`105/105` xUnit PASS trong `8.62s`** (`--blame-hang-timeout 15s`), Windows Debug & Release **`0 Warning, 0 Error`**.

---

## [0.8.0] — 2026-12-19 (Task 08 — Smart Display & Dummy Plug Management)

### Đã thêm (Added)
- **Hệ thống Quản lý Màn hình Thông minh (`WiredScreen.Display.Smart`)**:
  - `IDisplayConfigurationBackend` + `WindowsDisplayConfigurationBackend`: Sử dụng API chính thức Windows CCD (`QueryDisplayConfig(QDC_ALL_PATHS)`, `DisplayConfigGetDeviceInfo`, `EnumDisplaySettingsEx`, `GetDpiForMonitor`) đọc cả màn hình `Active` lẫn `Inactive Connected` (kèm EDID, connector, vị trí âm, DPI, danh sách modes).
  - `DisplayIdentityService` + hộp thoại `SmartDisplayBindingWindow`: Cho phép người dùng liên kết đúng DisplayPort/HDMI Dummy Plug (chặn liên kết Primary Monitor), phân loại đa mức tin cậy (`ExactMatch / HighConfidence / Ambiguous / NotFound`), chống chọn bừa khi trùng EDID/path và hỗ trợ đổi cổng GPU.
  - `DeviceProfileStore`: Ghi nhớ cấu hình riêng từng tablet theo `Model + SHA-256 serial hash` (mẫu mặc định riêng cho Galaxy Tab S9 FE & Galaxy Tab A9, không ghi đè tùy chỉnh người dùng, hỗ trợ chọn mode gần nhất khi Dummy Plug không hỗ trợ).
  - `SmartSnapshotAndRecoveryService`: Lưu atomic 3 slot snapshot (`PreSession`, `PreferredWorkspace`, `NormalWorkspace`) kèm mã băm SHA-256, `MachineFingerprint` và `CrashRecoveryMarker` xác minh `PID + StartTimeUtcTicks`.
  - `SmartDisplayLifecycleManager`: State machine an toàn hỗ trợ `Dry Run (SDC_VALIDATE)`, Diff Preview, `SDC_APPLY` tạm thời trong phiên (không `SDC_SAVE_TO_DATABASE`), xác minh hậu kích hoạt + tự động rollback, chính sách dừng (`RestorePreSession` / `DisableDummyPlug` / `KeepAlwaysActive`) và Grace Period `15s` khi mất kết nối USB.
- **Tài liệu mới**: `docs/DISPLAY_MANAGEMENT.md`, `docs/DISPLAY_RECOVERY.md`, `docs/DEVICE_PROFILES.md`.
- **Kiểm thử tự động**: Thêm `Task08SmartDisplayTests` bao phủ toàn bộ 30 kịch bản (`91/91` xUnit PASS).

### Đã thay đổi (Changed)
- **Dọn gọn UI (Phase 09)**: Ẩn hoàn toàn khu vực kiểm tra legacy Virtual Display Driver `26.12.3` khỏi giao diện chính và ngừng chạy xác minh driver khi khởi động; thay bằng bảng **QUẢN LÝ MÀN HÌNH** (mặc định **Quản lý tự động = OFF**).

---

## [0.7.0] — 2026-12-19 (Task 07 — Image Quality & Text Clarity Optimization: Native Tablet 1:1, Clamped Bicubic, H.264 High Profile BT.709 & Resolution Diagnostics)

### Đã thêm (Added)
- **4 Chế độ Độ phân giải Minh bạch (`StreamResolutionPlanner`)**:
  - **`Native Tablet (Khớp màn Tablet — Khuyên dùng)`** (mặc định): Đọc động độ phân giải vật lý từ Android (`2304x1440` trên Galaxy Tab S9 FE, `1340x800` trên Galaxy Tab A9); downscale đúng 1 lần khi nguồn lớn hơn tablet, bypass 1:1 (`0` resize) khi nguồn bằng tablet, và **không upscale vô ích trước encoder** khi nguồn nhỏ hơn tablet.
  - **`Original Source (Giữ nguyên 1:1 nguồn Windows)`**: Truyền nguyên bản độ phân giải màn hình nguồn khi phần cứng hỗ trợ.
  - **`Auto Fit` mới**: Gỡ bỏ hoàn toàn giới hạn ngầm `1920x1200` trước đây từng gây co giãn kép (`2560x1600 -> 1920x1200 -> 2304x1440`).
  - **`Custom Resolution` mở rộng**: `2560x1600`, `2304x1440`, `1920x1200`, `1920x1080`, `1680x1050`, `1600x900`, `1340x800`, `1280x800`, `1280x720` kèm kiểm tra trần Encoder/Decoder và thông báo lý do fallback cụ thể.
- **Chẩn đoán Chuỗi Độ phân giải & Độ nét Trực tiếp (`Phase 02`)**: Hiển thị đầy đủ `SOURCE -> CAPTURE -> ENCODE [High@Lx.x] -> DECODE -> DISPLAY`, số lần resize (`0 / 1 / 2`), phân loại (`Native 1:1 / Downscaled / Upscaled / Letterboxed / Multiple Scaling`), pixel mapping và bitrate hiệu dụng ngay trên Windows Host (không đặt overlay mặc định trên tablet).
- **Tùy chọn Bộ lọc Thu phóng & Làm nét Chữ Luma (`Phase 04 & Phase 07`)**: Cho phép chọn trực tiếp `AutoAdaptive (Bicubic/Area)`, `BicubicCatmullRom`, `AreaBox`, `Lanczos2`, `BilinearFast` và `Luma Sharpening (Off / Low / Medium / High)` (mặc định `Off`, áp dụng tức thì khi đang phát).
- **Bảng Kiểm thử Độ nét Hình ảnh Chủ động (`ImageQualityTestWindow` — `Phase 08`)**: Cửa sổ kiểm thử chuyên biệt (chỉ mở khi người dùng nhấn *"Bảng Test Độ Nét"*) gồm font Segoe UI tiếng Việt có dấu `8..20px`, nền sáng/tối, chữ màu RGB, đường kẻ `1px` ngang/dọc và bàn cờ `1x1` / `2x2` pixel nguyên bản (`WriteableBitmap`), UI mô phỏng Figma, văn bản cuộn và nút đưa nhanh sang Dummy Plug (`0` ghi đĩa).

### Đã tối ưu (Changed)
- **Chất lượng Scaling & Chuẩn Màu BT.709 Studio Range (`BgraToNv12Converter` & `H264SurfaceDecoder`)**:
  - Bypass 100% spatial resize khi `src == dst` (`1:1`).
  - Thay bộ lọc Bilinear lệch góc trên-trái cũ bằng **2-Pass Separable 1-Byte Luma Clamped Catmull-Rom Bicubic** (căn tâm điểm ảnh chuẩn, kẹp biên lân cận triệt tiêu 100% quầng trắng halo quanh chữ đen) và **Exact Subpixel Area Resampling** khi thu nhỏ sâu `<= 0.52x`.
  - Chuẩn hóa ma trận màu **BT.709 Limited Range (`16..235`)** cân bằng trắng tuyệt đối (`Cb=128, Cr=128` trên nền trắng/đen) và gắn metadata `MF_MT_YUV_MATRIX` / `MF_MT_VIDEO_NOMINAL_RANGE` đồng bộ với `KEY_COLOR_STANDARD = BT709` / `KEY_COLOR_RANGE = LIMITED` trên Android.
- **H.264 High Profile (`100`), Mở rộng Bitrate `5..50 Mbps` & Làm nét Hậu Chuyển động (`Post-Motion Quality Settling`)**:
  - Bật `eAVEncH264VProfile_High (100)` trên `MediaFoundationH264VideoEncoder` (tự động đọc `High@L4.0..L5.1` từ SPS thực tế), mở rộng lựa chọn Bitrate lên `5, 10, 15, 20, 25, 30, 35, 40, 50 Mbps` (tự đề xuất `25 Mbps` cho Galaxy Tab S9 FE, giữ `15 Mbps` cho Galaxy Tab A9).
  - Phát bổ sung **2 khung P-frame làm nét hậu chuyển động (`+36 ms`)** trong chế độ `Adaptive FPS` ngay sau khi người dùng dừng cuộn trang nhanh để xóa sạch khối mờ lượng tử hóa mà không spam IDR keyframe.
- **Căn chỉnh `SurfaceView` Số nguyên Pixel Vật lý (`ExactPixelAspectFrameLayout`)**: Loại bỏ sai số làm tròn `1 px` của toán học `Dp` số thực trên Android, đảm bảo luồng `2304x1440` trên màn `2304x1440` khớp tuyệt đối `2304x1440` pixel vật lý (`0` SurfaceFlinger bilinear blur).

---

## [0.6.3] — 2026-12-19 (Task 06C — Critical Regression Investigation: Binary Audit, DXGI Pointer-Only Black Frame Fix & Zero-Touch USB Auto-Connect)

### Đã điều tra & Khắc phục Triệt để (Fixed)
- **Kiểm toán Binary & Chống Xung đột Tiến trình (`Binary Mismatch & Port Conflict`)**:
  - Phát hiện tại thời điểm người dùng kiểm thử sau Task 06B, tiến trình Windows Host đang giữ cổng `127.0.0.1:38451` là bản binary cũ `v0.6.1` (`Modified: 2026-12-18 21:53:01`, `FileVersion=1.0.0.0`) chạy từ một thư mục bản sao khác trên ổ đĩa, chưa chứa bản sửa Task 06B.
  - Gắn tường minh `<Version>0.6.3</Version>`, `<AssemblyVersion>0.6.3.0</AssemblyVersion>`, `<FileVersion>0.6.3.0</FileVersion>` vào `WiredScreen.App.csproj`, tự động in đường dẫn `.exe`, thời gian build và PID ngay khi khởi động, cảnh báo tiến trình trùng và báo lỗi tiếng Việt rõ ràng nếu cổng `127.0.0.1:38451` bị tiến trình cũ chiếm giữ.
- **`BUG-01` (`BUG-022`, Phase A/B/D) — Xác minh Native Touch C++/C# Byte-for-Byte & Chuẩn hóa Chẩn đoán / Cảnh báo UI**:
  - Kiểm toán trình biên dịch C++ native x64 (`<windows.h>`) đối chiếu trực tiếp với C# `Marshal`: khớp tuyệt đối từng byte trên cả 23 trường (`sizeof(POINTER_INFO) = 96`, `sizeof(POINTER_TOUCH_INFO) = 144`).
  - Vượt qua **100% 4 bài Phase A Isolated Touch Diagnostic** (`TEST A1` Primary Tap, `TEST A2` Primary Swipe, `TEST A3` Dummy Plug Tap & Swipe, `TEST A4` `TouchInjectionService`) và **bài E2E thực tế Android -> USB -> Windows `SafeWindow` trên Dummy Plug `DISPLAY2`**: **`Received = 44, Injected = 44, FailedNative = 0, LastWin32Err = 0`** (`WM_POINTERDOWN / UPDATE / UP` đúng tâm `(952, 1480)`).
  - Phân biệt `ERROR_NOT_READY (21)` (tái khởi tạo 1 lần) với `ERROR_INVALID_PARAMETER (87)` (không retry), tách bạch bộ đếm chẩn đoán không cộng trùng (`LỗiNative` vs `TừChối`), hiển thị `LastWin32Err` và hiển thị cảnh báo đỏ trung thực trên UI nếu tiêm native thất bại liên tiếp thay vì báo *"Đang điều khiển"*.
- **`BUG-02` (`BUG-023`, P0) — Chặn Khung Đen Pointer-Only (`LastPresentTime == 0`) Khi Rê Chuột Bấm Start & Xác nhận Khung Đầu Tức thì**:
  - Phát hiện nguyên nhân sâu hơn trong `DxgiDesktopDuplicationCapture.cs`: khi người dùng rê chuột trên màn hình chính để nhấn *"Bắt đầu phát hình"*, DXGI bắn liên tiếp >2 gói cập nhật chuột thuần túy (`frameInfo.LastPresentTime == 0, LastMouseUpdateTime != 0`) trong vài ms; điều kiện cũ làm cạn bộ đếm thử lại và chấp nhận `ppDesktopResource` rỗng (toàn pixel đen) làm Frame #1.
  - Sửa nghiêm ngặt theo chuẩn DXGI: `bool desktopChanged = frameInfo.LastPresentTime != 0;` (tuyệt đối không bao giờ coi `LastPresentTime == 0` là hình ảnh desktop!), kết hợp đồng hồ thời gian thực `_duplicationInitStopwatch >= 180 ms` kích hoạt fallback GDI một lần duy nhất cho đúng màn hình nguồn và bổ sung phản hồi `STREAM_STATS` tức thì ngay khi Android giải mã khung đầu tiên (`onFirstFrameRendered`) -> **12/12 chu kỳ Start/Stop desktop tĩnh PASS** (`Adaptive Avg = 544.3 ms`, chu kỳ 2–10 đạt **`389.4 – 468.8 ms`**, **`Drop = 0`**).
- **`BUG-03` (`BUG-024`) — Tự động Kết nối USB Hoàn toàn Chỉ Bằng Nút Windows (Không Cần Bấm Nút Trên Android)**:
  - Xác định nguyên nhân: `UsbLoopbackClient.kt` trước đây dừng hẳn vòng lặp tự dò sau 20 lần thử (`maxReconnectAttempts = 20`) và `AdbReverseLoopbackTransport` chưa đánh thức client khi mở tunnel.
  - Hoàn thiện Connection State Machine (`PreparingTunnel -> WaitingForClient -> Authenticating -> Connected`), mở `AcceptClientsLoopAsync` trước `adb reverse`, xác minh `adb -s <serial> reverse --list`, gửi tín hiệu nhẹ `--activity-single-top` đánh thức `MainActivity.onNewIntent`, duy trì vòng lặp chờ backoff nhẹ ở foreground trên Android (tự dừng ở `onStop`), tự khôi phục `adb reverse` khi rút/cắm lại cáp USB và giới hạn timeout an toàn cho `DisconnectAsync` / `RunAdbAsync` -> kiểm chứng thực tế kết nối tự động hoàn tất trong **`264 – 767 ms`** cho cả 3 kịch bản (Android mở trước, Windows mở trước, Disconnect/Reconnect) mà không chạm bất kỳ nút nào trên Android!

---

## [0.6.2] — 2026-12-18 (Task 06B — Critical Bugfix: NVIDIA RTX 4060 + Dummy Plug + Triple Monitor)

### Đã sửa lỗi Nghiêm trọng (Fixed)
- **`BUG-01` (`BUG-018`, P0 Regression) — Direct Touch lỗi `Win32=87 (ERROR_INVALID_PARAMETER)` trên mọi thao tác chạm**:
  - **Root cause #1 (Regression trực tiếp từ Task 06A `v0.6.1`, commit `0c9a7cb`)**: Task 06A đã thêm cờ hệ thống `POINTER_FLAG_CONFIDENCE` (`0x00004000`) vào `TouchInjectionService.BuildPointerFlags()` cho các pha `Down`, `UpdateInContact`, `Up`. Theo đặc tả Win32 `InjectTouchInput`, cờ này là output-only do kernel sinh ra — truyền vào `InjectTouchInput` khiến Windows 11 trả về lỗi `87` trên mọi lần gọi. Đã loại bỏ `POINTER_FLAG_CONFIDENCE`.
  - **Root cause #2 (Tiềm ẩn tại khung `UP`)**: `InputStateTracker` trước đây ghi đè `DesktopX/DesktopY` bằng tọa độ mới ở pha `Up/Cancel`, vi phạm ràng buộc Win32 yêu cầu `POINTER_FLAG_UP` phải giữ nguyên tọa độ khung `DOWN/UPDATE` hợp lệ liền trước (trả về `Win32=87` khi nhấc ngón lúc đang di chuyển). Đã khóa tọa độ `UP/CANCEL` về tọa độ hợp lệ liền trước.
  - **Root cause #3 (Hoàn tác trạng thái khi tiêm thất bại)**: Chuyển sang cơ chế giao dịch `PrepareTouchInjectionBatch` + `CommitTouchInjectionResult` trong `InputStateTracker` và `InputController` — khi `InjectTouchInput` thất bại, không lưu contact mới, không tăng `ActiveContactCount` và không gửi `UPDATE/UP` cho contact có `DOWN` thất bại.
  - **Đa màn hình & `WM_DISPLAYCHANGE`**: Khi cấu hình màn hình Windows thay đổi trong lúc đang phát, `MainViewModel` và `InputController.NotifyDisplayGeometryChangedAsync` làm mới biên vật lý của đúng màn hình theo `DeviceName`, hủy contact cũ, tái khởi tạo `TouchInjectionService` và đồng bộ lại tọa độ thay vì ngắt vĩnh viễn input.
- **`BUG-02` (`BUG-019`, P0) — Màn hình đen sau Start Streaming cho tới khi di chuyển chuột & click vào Dummy Plug**:
  - **Root cause (3 nguyên nhân cộng hưởng đã chứng minh thực nghiệm trên RTX 4060 + Dummy Plug)**:
    1. `DxgiDesktopDuplicationCapture` chấp nhận khung `LastPresentTime == 0` đầu tiên toàn màu đen (`NonZeroPixels = 0/10000`) làm Frame #1 do điều kiện `|| !_hasCapturedAtLeastOneFrame`.
    2. Host gửi Frame #1 (IDR duy nhất) ở `t ~ 30 ms` trước khi `SurfaceView` trên Android kịp tạo `Surface`, dẫn tới `H264SurfaceDecoder.enqueueVideoFrame` vứt bỏ luôn IDR khởi động khi `!workerRunning`.
    3. Khi Android khởi tạo xong `MediaCodec` (`awaitingKeyframe = true`) và gửi `KEYFRAME_REQUEST`, **`NVIDIA H.264 Encoder MFT`** trả về `E_NOTIMPL (0x80004001)` cho `IsSupported(CODECAPI_AVEncVideoForceKeyFrame)` và `E_INVALIDARG (0x80070057)` cho `SetValue(...)` nên tiếp tục xuất P-frame (`~45 bytes`) thay vì IDR — khiến màn hình đen kéo dài ở chế độ Adaptive FPS cho tới khi thao tác chuột tạo 60 FPS chạm ngưỡng GOP tự nhiên.
  - **Giải pháp**: (1) Bỏ qua khung đen `LastPresentTime == 0` khởi tạo + fallback GDI một lần duy nhất (`TryCaptureOneShotGdiFallback`) nếu DXGI timeout trên màn hình hoàn toàn tĩnh; (2) Tự động tái kích hoạt phiên MFT tại chỗ (`TryFlushAndRestartMftForGuaranteedIdr`) khi `forceKeyframe=true` nhưng driver phần cứng không sinh IDR; (3) Đánh thức tức thì luồng Encode khi nhận `KEYFRAME_REQUEST` và duy trì cửa sổ giao khung đầu tiên hữu hạn trước khi vào Adaptive Idle; (4) Bộ đệm `pendingInitialKeyframe` trên Android `H264SurfaceDecoder` không bao giờ đánh rơi IDR đến trước khi `Surface` sẵn sàng.
- **`BUG-03` (`BUG-020`) — Sai lệch hiển thị Device Profile cho Samsung Galaxy Tab S9 FE (`SM-X510`)**:
  - Bổ sung `StreamProfile.TabS9FeRecommended` (`1920x1200 @ 60Hz, 15 Mbps`) và `StreamProfile.RecommendForDevice(...)`, tự động đề xuất đúng profile cho `SM-X510` (Tab S9 FE) và `SM-X110/SM-X115` (Tab A9) mà không ghi đè lựa chọn thủ công của người dùng và không thay đổi độ phân giải Windows.
- **Bộ đếm `Android Drop` (`BUG-021`)**:
  - Xác định `Android Drop 433` là bộ đếm tích lũy không reset giữa các phiên và tăng vọt khi Android bị kẹt ở `awaitingKeyframe = true` do NVIDIA MFT không phát IDR theo `KEYFRAME_REQUEST`. Đã reset `droppedFrameCounter` theo từng phiên/stream generation và nâng dung lượng `packetQueue` từ 3 lên 4 -> đo thực tế **`Android Drop = 0`** qua 10/10 chu kỳ Start/Stop và Home -> Resume.

---

## [0.6.1] — 2026-12-18 (Task 06A — Touch Input Stability & Clean Fullscreen Experience)

### Đã sửa lỗi (Fixed)
- **`BUG-03` (`BUG-017`, P0 Critical) — Mất điều khiển cảm ứng sau khi chuyển ứng dụng / nhấn Home trên Android rồi quay lại**:
  - Tách rạch ròi trạng thái phát hình của Windows Host (`IsHostStreamingActive`) khỏi trạng thái ngắt socket TCP tạm thời (`ConnectionState.Reconnecting`) trong `InputSessionManager` và `InputController`.
  - Khi Android chuyển sang background (`onPause` / `onStop`), cả hai đầu lập tức giải phóng 100% điểm chạm đang giữ và các nút chuột kéo thả, đồng thời xóa `ActiveSessionId` cũ để không nhận gói tồn đọng; ngay khi Android quay lại foreground, hoàn tất xác thực HMAC phiên mới và gửi `INPUT_CAPABILITIES`, Windows Host tự động đồng bộ lại `DISPLAY_GEOMETRY` + quyền điều khiển hiện hành (`INPUT_ENABLE` / `INPUT_DISABLE` + `INPUT_MODE_CHANGED`), khôi phục cảm ứng tức thì mà không cần người dùng bật/tắt lại (đã kiểm chứng **`20/20` chu kỳ Home -> Resume** và **`20/20` chu kỳ Recent Apps -> Resume** trên tablet thật `SM-X510`).
  - Khóa tuần tự vòng đời `startAutoConnect` / `stopSession` / `ensureConnectedAndResyncOnResume` bằng `Mutex` trong `UsbLoopbackClient.kt` để triệt tiêu race condition khi chuyển ứng dụng nhanh.
- **`BUG-02` (`BUG-016`) — Cuộn trang cảm ứng không liên tục trên TikTok Web / trình duyệt**:
  - Thay thế cơ chế ghi đè 1 biến `MOVE` đơn lẻ trong `TouchInputSender.kt` bằng hàng đợi tuần tự giới hạn bảo toàn quỹ đạo (`orderedQueue`, `MAX_PENDING_TOUCH_MOVES = 16`), đảm bảo thứ tự nghiêm ngặt `DOWN -> MOVE[1..k] -> UP`, không bao giờ mất `DOWN/UP/CANCEL` và giữ trọn vận tốc vuốt (fling velocity).
  - Khai thác mẫu lịch sử `MotionEvent.historySize` trong `GestureProcessor.kt` cho các cú vuốt nhanh trên màn hình tần số quét cao và bổ sung cờ `POINTER_FLAG_CONFIDENCE` trong `TouchInjectionService.cs` trên Windows mà vẫn bảo toàn Native Touch Injection (không ép sang `MouseWheel`).
- **`BUG-01` (`BUG-015`) — Trải nghiệm Toàn màn hình Sạch 100% & Menu Điều khiển Ẩn 3 Ngón trên Android**:
  - Ẩn mặc định 100% mọi thành phần nổi khi đang phát hình (loại bỏ hoàn toàn nút `"≡"`, badge `"Cảm ứng trực tiếp ✕"`, badge quyền, FPS/debug overlay và mọi vùng overlay trong suốt có thể chặn cảm ứng), đồng thời kích hoạt Immersive Fullscreen tràn viền tự khôi phục trong `onResume()` và `onWindowFocusChanged(true)`.
  - Bổ sung bộ nhận diện **chạm đồng thời 3 ngón tay** (`SimultaneousThreeFingerDetector`) để mở Menu điều khiển ẩn (không gây trễ thao tác 1 ngón, không ảnh hưởng pinch-zoom 2 ngón, tự hủy các điểm chạm đã gửi bằng `TOUCH_CANCEL_ALL` để không gây click nhầm trên Windows, tự động ẩn sau **5 giây** không tương tác, chạm ra ngoài để đóng) và thêm hướng dẫn mở menu tại màn hình chờ.

### Cải tiến Giao diện & Chẩn đoán (Changed & Added)
- **`UX-01` — Đơn giản hóa Điều khiển Input trên Windows Host**: Thay thế tổ hợp Checkbox + Dropdown cũ bằng một **Segmented Control** tiếng Việt duy nhất `CHẾ ĐỘ ĐIỀU KHIỂN: [ Chỉ xem ] [ Cảm ứng trực tiếp ] [ Bàn di chuột ]` (mặc định *Chỉ xem*; chọn *Cảm ứng trực tiếp* hoặc *Bàn di chuột* là hành động cấp quyền trực tiếp từ người dùng trên PC; Android tuyệt đối không thể tự nâng quyền khi PC đang chọn *Chỉ xem*).
- **Chế độ Chẩn đoán Cảm ứng Cục bộ Tùy chọn (`Diagnostics`)**: Mặc định tắt hoàn toàn (`OFF`), có thể bật/tắt khi cần kiểm tra kỹ thuật để theo dõi số sự kiện nhận/gửi/tiêm, lỗi tiêm, sự kiện quan trọng bị rơi, độ sâu hàng đợi, số điểm chạm active, số lần phục hồi Resume và thời gian xử lý trung bình (`µs`) mà không lưu nội dung màn hình hay lịch sử tọa độ cá nhân.

---

## [0.6.0] — 2026-12-18 (Task 06 — Touch Input & Gesture Control)

### Đã thêm (Added)
- **Hệ thống Điều khiển Cảm ứng Đa điểm, Bút S Pen & Bàn di Chuột Thời gian Thực qua Cáp USB (`WiredScreen.Input` & `com.wiredscreen.client.input`)**:
  - **Direct Touch Mode**: Tiêm sự kiện cảm ứng đa điểm nguyên bản trên Windows 10/11 (tối đa **10 ngón đồng thời**: chạm chọn, chạm đúp, nhấn giữ mở context menu, kéo cửa sổ, vuốt cuộn quán tính, chụm/mở 2 ngón pinch-to-zoom) qua `InitializeTouchInjection` + `InjectTouchInput` (`PT_TOUCH`) mà không cần quyền Administrator và không gọi `SetCursorPos`.
  - **Hỗ trợ S Pen Cơ bản**: Nhận diện `TOOL_TYPE_STYLUS` / `TOOL_TYPE_ERASER`, lực nhấn thực `pressure (32..1024)` và trạng thái lơ lửng `Hover` trên Galaxy Tab S9 FE mà không ảnh hưởng tới Galaxy Tab A9.
  - **Trackpad Mode**: Điều khiển con trỏ tương đối giống touchpad laptop qua Win32 `SendInput` (di chuyển 1 ngón sub-pixel `1/256` có gia tốc theo mật độ `dp`, chạm 1 ngón click trái, chạm đúp double-click, chạm đúp & giữ để kéo thả, chạm 2 ngón click phải, vuốt 2 ngón cuộn dọc/ngang; tùy chỉnh độ nhạy chuột, độ nhạy cuộn và đảo chiều cuộn ngay trong menu nổi `"≡"`), luôn kẹp chặt con trỏ trong biên màn hình đang phát.
  - **View Only Mode & Cổng Quyền Điều khiển Do Windows Host Quyết định**: Mặc định mọi phiên mới đều khóa quyền điều khiển (*Chỉ xem*); bổ sung bảng *"Điều khiển từ tablet"* trên Windows Host (ô *"Cho phép điều khiển từ tablet"*, chọn chế độ, nút đỏ *"Ngắt điều khiển ngay"*) và mục chọn chế độ + chip thoát nhanh `"✕"` + lớp chắn chống chạm xuyên menu `"≡"` trên Android.
  - **Ánh xạ Tọa độ 3 Không gian (`CoordinateMapper ≤ 1 px`) & Chống Kẹt Thao tác**: Tính ngược chính xác Fit-Center / Letterbox / Pillarbox / Padding macroblock / tọa độ màn hình âm / DPI 100%–150%, từ chối thao tác bắt đầu trên viền đen và tự động giải phóng 100% touch contact / nút chuột ảo khi rút cáp USB, đổi màn hình, pause app hoặc tắt quyền.
- **Giao thức Nhị phân USB Input (`WireMessageType` `21..32`) & Kiểm thử Tự động**:
  - Mở rộng giao thức loopback `127.0.0.1:38451` với các khung nhị phân thuần không dùng JSON cho sự kiện tần suất cao (`TOUCH_FRAME`, `TOUCH_CANCEL_ALL`, `MOUSE_MOVE`, `MOUSE_BUTTON`, `MOUSE_SCROLL`) có gộp `MOVE` (`Coalescing`) không ảnh hưởng luồng video `60.1 FPS`.
  - Bổ sung 9 bài kiểm thử xUnit mới (nâng tổng số lên **`32/32` xUnit tests PASS**) + JUnit test trên Android cùng 3 tài liệu chuyên đề mới (`docs/TOUCH_INPUT.md`, `docs/GESTURE_MAPPING.md`, `docs/INPUT_SECURITY.md`).

### Thay đổi Định hướng Sản phẩm (Changed)
- Chốt phương án sử dụng **DisplayPort Dummy Plug** trên GPU làm giải pháp chính thức để tạo màn hình mở rộng thứ 3 độc lập tại nhà (ngừng phát triển và không cài đặt Virtual Display Driver bên thứ ba; giữ nguyên `EnableExperimentalGpuZeroReadback = false`).

---

## [0.5.1] — 2026-12-18 (Task 05A.1 & Checkpoint `v0.5.1-stable-baseline` — Critical Regression Fix & User-Verified Stable Baseline)

### Điểm mốc Nghiệm thu Ổn định (`v0.5.1-stable-baseline`)
- **Annotated Git Tag**: `v0.5.1-stable-baseline` tại commit nguồn `ff143fa8a403f960cc7d3b88e58651bbc7df389e` (`ff143fa`), giữ nguyên `CrashDiagnosticsService.EnableExperimentalGpuZeroReadback = false` và không thay đổi bất kỳ logic streaming nào sau khi người dùng nghiệm thu.
- **Trạng thái Nghiệm thu theo Phần cứng**:
  - **Đã nghiệm thu trực tiếp (`USER VERIFIED`)**: **AMD Ryzen 7 5700G + AMD Radeon Graphics + Samsung Galaxy Tab S9 FE** (độ mượt thực tế đạt **~99% so với màn hình vật lý**).
  - **Chưa nghiệm thu (`NOT YET VERIFIED / PENDING HOME TEST`)**: **Intel Core i5-12400F + NVIDIA GeForce RTX 4060 + Samsung Galaxy Tab A9 (`1340 x 800 @ 60 Hz`, USB 2.0)**.
- **Lưu trữ Artifact Cục bộ (`releases/v0.5.1-stable-baseline/`)**:
  - Windows Host `v0.5.1` (`windows-host/WiredScreen.App.exe`: SHA-256 `5e88db323448daa744557afec043f119efc6a0a2800d2c74f258e2821675fb9e`; gói nén `WiredScreen-WindowsHost-v0.5.1-Release-win-x64.zip`: SHA-256 `05b44b61468420c37351431dc1586c64cfe7914208a1104a3d3e5f036f520419`).
  - Android Client `v0.5.0` (`WiredScreen-AndroidClient-v0.5.0-release-unsigned.apk`: SHA-256 `7a14d27d4768ae1f7d6c3ab08800d88b5c43cc39cbd552417863a7376aa5d0a7`; bản cài trực tiếp đã ký debug khớp thiết bị `WiredScreen-AndroidClient-v0.5.0-installable-debug.apk`: SHA-256 `bb386944589c3b7d76479811749f69e03c783d33c4e65b9408fa082970e18c9f`).

### Đã sửa lỗi Nghiêm trọng & Gia cố Độ ổn định (Fixed & Hardened)
- **Khắc phục triệt để lỗi P0 Native Crash (`0xC0000005` / `0xC0000374`) khi nhấn Bắt đầu phát hình Desktop (`BUG-012`)**:
  - Xác định từ Windows Event Viewer (`Event 1026` & `Event 1000`) và bài tái hiện đa luồng rằng việc chia sẻ trực tiếp cùng một `ID3D11Device` / `ImmediateContext` giữa luồng Capture (`CopyResource`), luồng Encode (`VideoProcessorBlt`) và các luồng C++ nội bộ của Async Hardware MFT (`AMDh264Encoder`) gây lỗi `AccessViolationException` trong `IMFTransform::ProcessInput` và `STATUS_HEAP_CORRUPTION` (`0xC0000374`).
  - Tạm vô hiệu hóa nhánh chia sẻ GPU trực tiếp (`CrashDiagnosticsService.EnableExperimentalGpuZeroReadback = false`, ghi nhận **`PENDING FIX`**) và khôi phục đường ống **`CPU Staging Readback + Bilinear BT.709 -> Hardware H.264 Encoder (AMDh264Encoder)`** — vẫn đạt trọn vẹn **`~60.1 – 61.1 FPS`** thực tế trên Samsung Galaxy Tab S9 FE nhờ giữ nguyên toàn bộ bộ điều nhịp `60 FPS` High-Res Waitable Timer, tắt `IgnoreTimerResolution`, `Dedicated MTA + MMCSS`, kênh **Independent Cursor `165 Hz`** và **Adaptive FPS**.
  - Nâng cấp bộ đệm mẫu đầu vào CPU cho Async MFT từ 1 mẫu đơn lên **vòng 4 slot `(IMFMediaBuffer, IMFSample)`** để triệt tiêu nguy cơ ghi đè bộ nhớ khi encoder xử lý bất đồng bộ, đồng thời bổ sung kiểm tra biên dung lượng mảng chặt chẽ trước khối `unsafe` trong `BgraToNv12Converter.cs`.
- **Chẩn đoán Crash 16 Giai đoạn & Chốt Khôi phục Tự động (`CrashDiagnosticsService`)**:
  - Ghi nhật ký cục bộ xoay vòng giới hạn `256 KB` (`%LOCALAPPDATA%\WiredScreen\diagnostics\host-streaming-stages.log`, không chứa dữ liệu pixel hay thông tin nhạy cảm) xuyên suốt `STAGE-01` (`StartStreamingRequested`) đến `STAGE-16` (`AndroidFirstFrameAcknowledged`), kết hợp tệp cờ hiệu `stream-init.sentinel` tự phát hiện crash native phiên trước và ép về cấu hình an toàn ở lần mở tiếp theo.
  - Bổ sung 3 bài kiểm thử xUnit mới (nâng tổng số lên **`23/23` xUnit tests PASS**).

---

## [0.5.0] — 2026-12-18 (Task 05A — Low Latency & Frame Pacing Optimization)

### Đã thêm & Tối ưu Hiệu năng (Added & Performance)
- **Đường ống GPU-Resident Zero-Readback (`DxgiDesktopDuplicationCapture` & `MediaFoundationH264VideoEncoder`)**:
  - Giữ toàn bộ khung hình desktop trong VRAM qua vòng 4 bề mặt `D3D11_USAGE_DEFAULT` (`Capture = 0.08 ms`, giảm `97.4%` so với `3.12 ms` CPU Staging Readback).
  - Tích hợp phần cứng **`ID3D11VideoProcessor`** co giãn giữ nguyên tỷ lệ (Fit-Center / Letterbox) + chuyển không gian màu `BGRA -> NV12` trong **`0.12 – 0.15 ms`** vào vòng 3 bề mặt `NV12` căn lề macroblock 16, truyền thẳng vào Hardware H.264 MFT qua `IMFDXGIDeviceManager` + `MFCreateDXGISurfaceBuffer` và giao thức sự kiện `IMFMediaEventGenerator`.
  - Sắp xếp chọn đúng Hardware MFT gắn trực tiếp PCIe (`MFT_GFX_DRIVER_VERSION_ID_Attribute`), kiểm toán thực tế các thuộc tính `ICodecAPI` (`Applied` / `Unsupported`) và tái sử dụng bộ đệm gói H.264 bằng `ArrayPool<byte>.Shared` (giảm cấp phát bộ nhớ động từ `68.9 KB/frame` xuống **`8.5 KB/frame`**, giảm CPU Windows Host xuống **`0.7% – 0.9%`** và RAM xuống **`80 – 86 MB`**).
  - Bảo toàn trọn vẹn nhánh dự phòng `CPU Fallback` (`BgraToNv12Converter` Bilinear 2x2) cho Window Capture, Test Pattern và Software Encoder (cũng đạt `60.5 FPS`).
- **Điều nhịp Đơn điệu 60 FPS Chuẩn xác & Chống Windows 11 Background Timer Throttling (`VideoStreamingCoordinator`)**:
  - Tách rời 3 luồng độc lập (`Cursor Worker 165 Hz`, `Capture Worker -> 1-Slot Atomic Latest-Frame-Wins`, `Dedicated MTA + MMCSS Encode Worker`).
  - Loại bỏ `Thread.Sleep(1)` (ngủ lố `15.24 ms`), chuyển sang `CreateWaitableTimerExW(CREATE_WAITABLE_TIMER_HIGH_RESOLUTION)` theo deadline đơn điệu và tắt `PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION` qua `SetProcessInformation`, nâng FPS thực tế khi kéo cửa sổ từ **`31.1 FPS` lên `60.5 FPS` ổn định (`P50 = 16.64 ms`, `P95 = 18.72 ms`, `Encode = 6.99 ms`)**.
  - Bổ sung chế độ **`Adaptive FPS`** (hạ video về `0–2 FPS` / `0.0–0.4% CPU` khi màn hình tĩnh, thức dậy `< 0.1 ms` lên `60 FPS` ngay khi có chuyển động) kèm tùy chọn **`Fixed FPS`** trên giao diện.
- **Kênh Con trỏ Chuột Độc lập `166 Hz` (`Independent Cursor Channel` & Android `CursorOverlayView`)**:
  - Bổ sung gói nhị phân `CURSOR_STATE (19)` (`49 bytes`, gộp tọa độ mới nhất vượt trước hàng đợi video) và `CURSOR_SHAPE (20)` (khôi phục chuẩn Alpha + Monochrome XOR I-beam, tự ẩn khi chuột sang màn hình khác hoặc khi có software cursor, không bao giờ xuất hiện 2 con trỏ).
  - Xây dựng `CursorOverlayView` trên Android vẽ trực tiếp bằng Hardware Canvas qua `postInvalidateOnAnimation()` (`0` Jetpack Compose recomposition), khớp chính xác tọa độ bên trong khung Letterbox và hỗ trợ 3 chế độ `Auto` (mặc định), `Independent`, `Embedded`.
- **Giải mã Hiển thị Tức thì & Khớp Nhịp 60 Hz trên Android (`H264SurfaceDecoder` & `MainActivity`)**:
  - Giảm hàng đợi gói từ `6` xuống `3`, cắt lề `crop-right/crop-bottom` chuẩn xác, trình chiếu ngay ở VSync kế tiếp bằng `releaseOutputBuffer(outIndex, 0L)` không giữ playback buffer, gọi `Surface.setFrameRate(60f)` kèm nút khóa cửa sổ `60 Hz` tùy chọn trên màn hình `90 Hz`, và đo tách biệt `Presented/Rendered FPS` + `Interval P95` thực tế qua `MediaCodec.OnFrameRenderedListener`.

---

## [0.4.0] — 2026-12-18 (Task 04D.1 — Secure Driver Integration, Version Pinning & Virtual Display Preparation)

### Đã thêm & Cải tiến Bảo mật (Added & Security)
- **Version Pinning & Kiểm toán Bảo mật Độc lập (`third-party/virtual-display-driver/`)**:
  - Khóa cứng phiên bản `VirtualDrivers/Virtual-Display-Driver` tại tag **`26.12.3`** (full commit SHA `baae153a41ab5f2fae47a29268456116ecc12599`, gói `VirtualDisplayDriver-x64.Driver.Only.zip`, SHA-256 `9238068c6288e05445381e7bfb111d71e1a554d44f5f9293d5156d181c83c066`) trong `VERSION.lock.json` và `SHA256SUMS.txt` với `"installationApproved": false`, `"automaticUpdate": false`, `"automaticDownload": false`.
  - Cô lập hoàn toàn tệp nhị phân `.zip`/`.dll`/`.cat` và source snapshot bên thứ ba vào `.local/vendor/` (loại trừ khỏi Git qua `.gitignore`).
  - Đối chiếu trực tiếp `MttVDD/Driver.cpp` tại commit `baae153`: phát hiện Named Pipe `\\.\pipe\MTTVirtualDisplayPipe` dùng SDDL `D:(A;;GA;;;WD)` mở quyền Everyone không kiểm tra Admin trên hầu hết lệnh -> **đã gỡ bỏ hoàn toàn mã kết nối Named Pipe khỏi `VirtualDisplayProvider.cs`** và đặt `"namedPipeControlApproved": false`.
  - Xác nhận hai bản vá upstream `e0fc5ef` (watchdog Issue `#531`) và `99ff2c3` (giới hạn mode IddCx) nằm sau tag `26.12.3`; ban hành cấu hình `vdd_settings.xml` tối giản (1 màn hình, 4 mode SDR @ `60 Hz`, tắt `D3D12SwapChain`, tắt `SendLogsThroughPipe`) và cấm chế độ chỉ hiển thị màn hình ảo.
- **Xác minh Gói Driver Offline (`scripts/diagnostics/verify-vdd-package.ps1` & `VddPackageVerifier.cs`)**:
  - Kiểm tra chỉ đọc 100% offline: tồn tại tệp, tên gói, SHA-256, `DriverVer` trong `MttVDD.inf`, chữ ký Authenticode + `X509Chain` + Thumbprint (`SignPath Foundation`) và băm thành viên mật mã của `MttVDD.dll` + `MttVDD.inf` bên trong `MttVDD.cat` qua WinTrust `CryptCAT*`.
  - Phân loại đầy đủ 8 trạng thái chuẩn (`VERIFIED`, `HASH_MISMATCH`, `SIGNATURE_INVALID`, `SIGNATURE_UNKNOWN`, `CATALOG_NOT_VERIFIED`, `VERSION_MISMATCH`, `PACKAGE_MISSING`, `REVIEW_REQUIRED`).
- **Sao lưu & Khôi phục Cấu hình Màn hình (`DisplayTopologySnapshotService.cs` & `scripts/recovery/recover-display.ps1`)**:
  - Chụp snapshot topology màn hình qua Windows CCD (`QueryDisplayConfig`) kèm khóa `machineFingerprintSha256` chống áp nhầm snapshot máy công ty lên máy ở nhà.
  - Script `recover-display.ps1` mặc định chạy ở chế độ **Dry Run**, khóa cứng bảo vệ GPU vật lý (`PCI\` / AMD / NVIDIA / Intel) và toàn bộ màn hình vật lý.
- **Chuẩn bị Level 5 trên Giao diện (`WiredScreen.App` v0.4) & Tài liệu Chuyên sâu**:
  - Bổ sung khu vực **"Mở rộng màn hình — Extend Display (Level 5)"** hỗ trợ đủ 10 trạng thái sẵn sàng thực tế, nút xác minh gói 26.12.3, lưu snapshot 2 màn hình vật lý, chạy khôi phục Dry Run và mở tài liệu hướng dẫn mà không ảnh hưởng tới Level 1–4.
  - Bổ sung 7 bài kiểm thử xUnit mới (tổng cộng **`18/18` xUnit tests PASS**) cùng 5 tài liệu mới (`DEPENDENCY_SECURITY.md`, `DRIVER_VERSION_PINNING.md`, `VIRTUAL_DISPLAY_SETUP.md`, `DISPLAY_RECOVERY.md`, `HOME_PC_SETUP.md`).

---

## [0.3.0] — 2026-12-18 (Task 04B — Level 3: Real Windows Desktop Streaming)

### Đã thêm & Cải tiến (Added & Changed)
- **Hoàn thiện DXGI Desktop Capture & Con trỏ chuột (`DxgiDesktopDuplicationCapture`)**:
  - Tích hợp ghép con trỏ chuột phần cứng (Hardware Cursor Compositing) trực tiếp từ `IDXGIOutputDuplication::GetFramePointerShape` cho cả 3 định dạng chuẩn của Windows: `32-bit Color Alpha`, `1-bit Monochrome AND/XOR` (con trỏ soạn thảo văn bản I-beam) và `32-bit Masked Color XOR`.
  - Chống hiện tượng hai con trỏ (double cursor): chỉ ghép con trỏ phần cứng khi `PointerPosition.Visible != 0` (tự động nhường khi hệ thống/ứng dụng đã vẽ software cursor vào frame), đồng thời đọc vị trí con trỏ ban đầu qua Win32 `GetCursorInfo` trước nhịp di chuyển đầu tiên.
  - Cập nhật vị trí con trỏ chuột mượt ở 60 FPS ngay cả khi toàn bộ màn hình desktop đứng yên (`LastPresentTime == 0 && LastMouseUpdateTime != 0`) mà không cần copy lại texture từ GPU.
  - Bổ sung `app.manifest` khai báo `PerMonitorV2` DPI Awareness và hỗ trợ xoay hướng màn hình (`DXGI_MODE_ROTATION` `0°/90°/180°/270°`).
- **Tối ưu Tỷ lệ Khung hình & Độ nét Chữ nhỏ (`BgraToNv12Converter` & `MainViewModel`)**:
  - Nâng cấp bộ thu phóng tỷ lệ lên **2x2 Fixed-Point Bilinear Filtering** giữ nguyên độ nét chữ nhỏ trên Chrome/Figma/Taskbar khi phát màn hình `1920x1080` sang các cấu hình nhỏ hơn như `1340x800` hay `1600x900` (Fit Center / Letterbox, 0% kéo méo, 0% mất Taskbar).
  - Hỗ trợ đầy đủ các tùy chọn độ phân giải: `Tự động khớp tỷ lệ (Auto Fit)`, `1920 x 1080`, `1600 x 900`, `1340 x 800`, `1280 x 800`, `1280 x 720` (đã kiểm chứng bằng unit test tự động với nguồn tổng hợp 1080p).
- **Cập nhật Giao diện Mặc định cho Level 3**:
  - Phân biệt rõ 5 cấp độ nguồn hiển thị và đặt **`Màn hình chính Windows (Level 3)`** (xác định động qua hệ thống `IsPrimary`) làm nguồn chọn mặc định với thông số `Auto Fit`, `60 FPS`, `15 Mbps`, `Auto Hardware Encoder`.
  - Đảm bảo không tự mở cửa sổ thử nghiệm Level 2 khi chọn Level 3, không tự động capture khi mở ứng dụng (chờ thao tác nhấn *Start Streaming* của người dùng) và báo lỗi thực tế rõ ràng không tự chuyển ngầm về Test Pattern khi có sự cố.

---

## [0.2.0] — 2026-12-18 (Task 02 + Task 03 + Task 04A: Display Management, Streaming Transport & First Live Screen)

### Đã thêm (Added)
- Xây dựng `WiredScreen.Display`, `WiredScreen.Capture`, nâng cấp kênh truyền video nhị phân USB (`BoundedChannel(3)` + Pre-Encode Backpressure), bộ mã hóa phần cứng `MediaFoundationH264VideoEncoder` và bộ giải mã phần cứng Android `H264SurfaceDecoder` (`30.1 FPS` & `59.4 FPS` trên Samsung Galaxy Tab S9 FE).

---

## [0.1.0] — 2026-12-18 (Task 01: Foundation, Hardware Inspection & USB PoC)

### Đã thêm (Added)
- Khởi tạo kiến trúc dự án, Git repository, Windows Host v0.1, Android Client v0.1, dò GPU/Encoder thực tế và kiểm chứng giao tiếp USB hai chiều (`150.71 Mbps`, `0` lỗi CRC-32).

## Kiểm tra khởi chạy sau c0ec727

Đã kiểm tra khởi chạy Windows Debug alpha.5 và bản Android có sẵn trên Tab S9 FE.
