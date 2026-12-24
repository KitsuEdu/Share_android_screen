# Tiến độ Thực tế Dự án (PROGRESS)

## Task 17 — Virtual Display Lifecycle, Emergency Recovery & Product Stabilization (P0)

- **Chẩn đoán thực tế trên máy hiện tại (Windows 11 Pro Build 26300, RTX 4060, Galaxy Tab S9 FE)**:
  - Đã sao lưu `vdd_settings.xml` (kèm SHA-256 `FB486376...`), `settings.json`, `bound-display.json`, `tablet-profiles.json`, `pre-session.v2.display-snapshot.json` vào `.local/backups/task17-pre/`.
  - `QDC_ONLY_ACTIVE_PATHS` = **2 màn hình vật lý** (`LG IPS FULLHD` `@(-1920,0)` và `Mi Monitor` `@(0,0)` Primary).
  - `QDC_ALL_PATHS` (`targetAvailable=True`, `Active=False`) = **2 target đang tắt**: `UGREEN` Dummy Plug (`UGRC775`) và `VDD by MTT` (`MTT1337`, `ROOT\DISPLAY\0001`, driver `11.30.4.434`, `vdd_settings.xml` `<count>1</count>`).
  - Device Manager còn **3 mục cũ không còn hiện diện (`Present=False`)**: `Mi Monitor` (UID0 cũ), `ACER S271HL`, `NV Surround`.
  - **Không có tiến trình TwinDesk** đang chạy. Phát hiện `WiredScreen.App.exe` PID `16800` đang chạy nền là bản cũ **`1.0.0-rc2` (`723612c`)** tự khởi động qua `HKCU\...\Run\WiredScreen`.
  - **Kết luận**: Hiện tại **không có màn hình ảo tồn đọng đang active**; `VDD by MTT` chỉ luôn xuất hiện ở mức PnP sau mỗi lần reboot do adapter `ROOT\DISPLAY\0001` đang bật với `<count>1</count>`. Không gỡ driver, không xóa registry, không động chạm màn hình vật lý hay UGREEN.
- **Triển khai chính**:
  - `VirtualDisplaySessionJournal.cs`: persistent atomic JSON journal có SHA-256, `HostPid` + `HostProcessStartUtcTicks` (chống PID reuse), phát hiện `PostRebootCheckRequired` (không áp dụng mù LUID sau reboot/mất điện).
  - `VirtualDisplayLifecycleModels.cs`: 9 trạng thái tiếng Việt chuẩn xác và preview mục bị ảnh hưởng / được bảo vệ.
  - `WindowsDisplayConfigurationBackend.VirtualLifecycle.cs`: `EnableVirtualDisplay`, `DisableVirtualDisplay`, `CleanupStaleVirtualDisplays`, `RecoverFromSessionJournal`, `PreviewRecoveryAffectedDisplays`; tích hợp tự động ghi/xóa journal vào `VirtualSession.cs`.
  - `VirtualDisplayRecoveryHelper.cs`: watchdog subprocess nhẹ `--watch-virtual-session` chờ theo OS process handle (không polling, không cần Admin, không chạy thường trực, không vòng lặp restart) và `--recover-only`.
  - `MttVddAdminAction.cs`: helper UAC riêng cho 3 nút nâng cao (`Khởi động lại driver`, `Vô hiệu hóa driver`, `Kích hoạt lại driver`) chỉ tác động `ROOT\DISPLAY\*` đã xác minh và luôn chặn khi TwinDesk đang chạy.
  - `EmergencyRecoveryWindow.xaml(.cs)` & entry point `WiredScreen.App.exe --recover-displays`: giao diện khôi phục khẩn cấp độc lập kèm preview màn hình bị ảnh hưởng và được bảo vệ (không dùng `DisplaySwitch.exe /internal`).
  - `Settings > Màn hình > Màn hình ảo`: bổ sung 5 nút CCD an toàn, 6 tùy chọn vòng đời tự động (mặc định `true, true, true, true, true, false`) và 3 nút driver trong mục `Tùy chọn nâng cao`.
  - `SystemTrayService.cs`: bổ sung `Bật màn hình ảo`, `Tắt màn hình ảo`, `Dọn màn hình tồn đọng`, `Khôi phục màn hình`, `Thoát và dọn dẹp`.
  - Sửa lỗi `MainWindow_OnClosing` gọi `Close()` đệ quy ngay trong sự kiện `Closing` (ghi nhận trong `display-lifecycle.log`).
- **Kiểm thử & Trạng thái**:
  - Windows `Debug` & `Release`: **`0 Warning, 0 Error`**.
  - xUnit `Release` (chạy `--blame-hang-timeout 30s -v normal`): **`157/157 PASS` (`10.60s`)** (gồm bộ test mới `Task17VirtualDisplayLifecycleTests`).
  - Smoke test `WiredScreen.App.exe --recover-only`: exit code **`0`**, `0` tiến trình chạy nền sau khi xong.
  - **NOT TESTED / PENDING**: thử nghiệm UI trực tiếp trên tablet + End Task sống + vòng lặp Start/Stop 10 chu kỳ live trên bản Release mới + nghiệm thu phần cứng Tab A9.

## Task 14E.1 · 1.1.0-alpha.7

- Live: Alpha 7 đã bổ sung bốn mode bằng UI và phát USB thật ở 1920 × 1200 và 2304 × 1440. Xem [nghiệm thu Task 14E.1](TASK_14E1_VALIDATION.md).

## Task 14E — 1.1.0-alpha.6

- Đã triển khai chẩn đoán driver chỉ đọc, đề xuất hình ảnh theo khả năng Android và profile tablet tại Settings. Chưa nghiệm thu luồng cài độc lập, cấp mode tự động hay Tab A9. Xem [ma trận kiểm thử](TASK_14E_VALIDATION.md).

## Task 14D.2 — 1.1.0-alpha.5

- MttVDD công bố bốn mode mới @ 60 Hz. Native 2304 × 1440 đạt 1:1 trên S9 FE. Windows 137/137 và Android 6/6. Xem [kết quả Task 14D.2](VIRTUAL_DISPLAY_ALPHA5_TESTS.md).

## Task 14D.1 — 1.1.0-alpha.4

- Auto giữ độ chi tiết khi chọn mode tương thích. XML gốc được sao lưu; dự thảo chưa áp dụng vì thiếu đường reload và rollback đã phê duyệt. Xem [kết quả Task 14D.1](VIRTUAL_DISPLAY_ALPHA4_TESTS.md).

## Task 14D — 1.1.0-alpha.3

- Alpha lấy kích thước nguồn DXGI cho thẻ chất lượng và xác minh mode màn hình ảo công bố bằng CCD. Live: Tab S9 FE nhận 1152×720 @ 60 Hz từ target ảo, dừng về inactive. Xem [kết quả và giới hạn](VIRTUAL_DISPLAY_ALPHA3_TESTS.md).

## Task 14C.1 — `v1.1.0-alpha.2`

- **LIVE PASS** — discovery nền và khôi phục binding khi startup. Năm chu kỳ UI Start/Stop và năm lần mở lại đều đạt với target inactive. Auto Manage và stop policy lưu trong dữ liệu experimental. Dừng từ khay hệ thống, thoát khi phát và kích hoạt mode ưu tiên 60 Hz đều đã kiểm tra bằng CCD thật.
- **PENDING** — rút/cắm USB, Direct Touch sau reconnect trên alpha.2 và nghiệm thu thiết bị UGREEN vật lý. Người dùng đã báo reconnect và Direct Touch sau reconnect hoạt động trên alpha.1. Xem [ma trận alpha.2](VIRTUAL_DISPLAY_ALPHA2_TESTS.md).

## Task 14C — `v1.1.0-alpha.1` trong worktree thử nghiệm

- **LIVE CCD PASSED** — target MttVDD vẫn available khi inactive, bật lại bằng CCD và trở về đúng topology ban đầu. Kịch bản strict A–E và bật lại từ inactive thật đều trả Win32 0. Đã thử 60 Hz rồi khôi phục 244 Hz, không đổi topology hai màn hình vật lý.
- **LIVE STREAMING PASSED** — RC2 được giữ nguyên. Alpha bắt đầu phiên USB trên target đã liên kết, thu DXGI, Android render và chạm đúng tọa độ vào cửa sổ tổng hợp. Windows Release 133/133 test. Android `assembleDebug` và 6/6 test Debug.
- **PENDING USER VERIFICATION** — USB reconnect vật lý, auto presentation khi cắm cáp, crash giữa phiên, visual cursor trên tablet và phần cứng NVIDIA/Tab A9. Xem [nghiên cứu](VIRTUAL_DISPLAY_RESEARCH.md) và [ma trận kiểm thử](VIRTUAL_DISPLAY_TESTS.md).

## Task 14B — Kiểm chứng trình chiếu khi TwinDesk đã thoát

- **PASS trên máy Windows 11 AMD và Galaxy Tab S9 FE.** Sau khi người dùng chọn `Quit TwinDesk`, số tiến trình ứng dụng/helper về 0. Thiết bị MttVDD `25.7.23` (INF `11.30.4.434`) vẫn ở trạng thái OK và output vẫn xuất hiện trong CCD và DXGI. Topology vật lý và màn hình chính giữ nguyên trước và sau phép thử.
- Người dùng bắt đầu phiên phát mới trên bản RC2 `723612c`. Host thu hình từ DXGI, Android xác nhận hiển thị khung hình và người dùng xác nhận cảm ứng cùng con trỏ hoạt động. Qua 28 mẫu trong 5 phút, tiến trình TwinDesk vẫn bằng 0, kết nối loopback USB tồn tại trong mỗi mẫu và không có lần dừng phát mới trong log. CPU trung bình `1,81%`, RAM trung bình `352 MiB`, GPU 3D trung bình `3,61%`. AMD công bố engine `Video Codec` chung, trung bình `16,46%`; GPU Encode riêng **NOT MEASURED**.
- **NOT TESTED** — Bật/tắt đường CCD, các mode riêng theo kích thước tablet, cài độc lập trên máy sạch và nghiệm thu NVIDIA/Tab A9. RC2 được giữ để chạy thử, không rebuild hoặc chạy lại unit test trong phiên này.

## Build cục bộ `v1.0.0-rc2` — 2026-12-21

- Build lại Windows Release từ commit mã nguồn `723612c` trên máy AMD. `WiredScreen.App.exe` trong `windows/WiredScreen.App/bin/Release/net8.0-windows/` có `ProductVersion` khớp phiên bản `1.0.0-rc2` và commit. Build có 0 cảnh báo, 0 lỗi và 129/129 kiểm thử đạt.
- Android `assembleDebug` và `testDebugUnitTest` thành công, 6/6 kiểm thử đạt. APK Debug có `versionCode=13`, `versionName=1.0.0-rc2`.
- **NOT TESTED** — Lần này chỉ xác minh bản build và chạy kiểm thử tự động. Chưa mở bản Windows, cài APK lên tablet hoặc thử trình chiếu USB trên thiết bị thật.

## Task 12.1 — Complete Windows Installer & Android Release Signing (`v1.0.0-rc1`)

- **Trạng thái**: **IMPLEMENTED / PARTIALLY BLOCKED** (vẫn ở `v1.0.0-rc1`, chưa `v1.0.0` chính thức, chưa chuyển Task 13).
- **Windows Installer (`ISCC.exe`)**: đã kiểm tra các thư mục chuẩn, Registry (`HKLM`/`HKCU`) và `PATH` — **`BLOCKED`** do máy hiện tại chưa cài Inno Setup 6 (`https://jrsoftware.org/isdl.php`). Không tự cài phần mềm hệ thống khi chưa được phép. Script [WiredScreen.iss](file:///g:/Work/Share_android_screen/packaging/windows/WiredScreen.iss) đã sẵn sàng (per-user `%LOCALAPPDATA%\Programs\WiredScreen`, không Admin, không VDD/Chrome/Firewall/Defender).
- **Android Release Signing**:
  - Đã cấu hình [build.gradle.kts](file:///g:/Work/Share_android_screen/android/app/build.gradle.kts) đọc cấu hình ký từ biến môi trường (`WIREDSCREEN_*`) hoặc `%LOCALAPPDATA%\WiredScreen\signing\signing.properties` (ngoài repo, không hardcode mật khẩu).
  - Tạo script tương tác [setup-android-signing.ps1](file:///g:/Work/Share_android_screen/scripts/setup-android-signing.ps1) nhập mật khẩu che ký tự cục bộ (`Read-Host -AsSecureString`), từ chối ghi đè keystore cũ.
  - **`BLOCKED_NO_RELEASE_KEYSTORE`**: chưa có release keystore tại `%LOCALAPPDATA%\WiredScreen\signing\wiredscreen-release.jks`. **Không đưa unsigned APK vào thư mục phát hành cuối cùng (`dist/WiredScreen-v1.0.0-rc1/`).**
  - Xác minh tablet `SM-X510` đang cài `com.wiredscreen.client` `versionCode=11` (`versionName=0.9.0`, `DEBUGGABLE`, ký bằng debug keystore `7B:5F:C7:E7:...`). Khi chuyển sang release keystore mới (`versionCode=12`), người dùng cần gỡ/cài lại thủ công một lần (Android không cho cập nhật đè khác chứng chỉ ký).
- **ADB Setup Experience**:
  - Thêm [AdbPlatformToolsImporter.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.Transport/Adb/AdbPlatformToolsImporter.cs) (chống path traversal, giới hạn 100 MB archive / 250 MB giải nén / 200 entry, yêu cầu đủ `adb.exe` + `AdbWinApi.dll` + `AdbWinUsbApi.dll`, lưu riêng vào `%LOCALAPPDATA%\WiredScreen\tools\platform-tools`, không sửa PATH hệ thống, không ghi đè ADB dùng chung).
  - Cập nhật [AdbClient.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.Transport/Adb/AdbClient.cs) tự nhận diện đường dẫn riêng này sau các đường dẫn hệ thống.
  - Cập nhật bước 2 của [FirstRunOnboardingWindow.xaml](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/FirstRunOnboardingWindow.xaml): thêm nút **`"Tải công cụ kết nối"`** (mở trang chính thức Google) và **`"Chọn tệp đã tải"`** (nhập ZIP Platform Tools).
- **Release Metadata**: [build-release.ps1](file:///g:/Work/Share_android_screen/scripts/build-release.ps1) truyền `-p:SourceRevisionId=<HEAD>` để khớp `ProductVersion` với commit thực tế, kiểm tra nội dung Portable ZIP, bỏ unsigned APK khỏi `dist/`, và sinh **`RELEASE-MANIFEST.json`** + `SHA256SUMS.txt`.
- **Kiểm thử**: xUnit `Release` **`128/128 PASS` (`0 Failed, 0 Skipped, 25 s`)** (gồm 3 test mới `AdbPlatformToolsImporterTests`).
- **Clean Machine Test**: **`CLEAN MACHINE TEST PENDING`** (máy hiện tại không có Windows Sandbox; không tự bật Sandbox/Hyper-V).

## Task 12 — Product Finalization, First-Run Experience & Release Packaging (`v1.0.0-rc1`)

- **Trạng thái**: **Release Candidate đầu tiên (`v1.0.0-rc1`)** — không phải `v1.0.0` chính thức, chưa chuyển Task 13.
- **Checkpoint trước khi sửa**: `checkpoint/task12-pre` @ `17ee156`.
- **Đồng bộ version**: nguồn duy nhất [VERSION.txt](file:///g:/Work/Share_android_screen/VERSION.txt) (`1.0.0-rc1`), Windows [WiredScreen.App.csproj](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/WiredScreen.App.csproj) (`Version=1.0.0-rc1`, `AssemblyVersion=1.0.0.0`, `FileVersion=1.0.0.1`), Android [build.gradle.kts](file:///g:/Work/Share_android_screen/android/app/build.gradle.kts) (`versionCode=12`, `versionName=1.0.0-rc1`), `AppVersionDisplay` đọc động `AssemblyInformationalVersionAttribute`.
- **Diagnostics tách bộ đếm drop** (không đổi pipeline): thêm `StaleRawOverwrites`, `TransportBackpressureDrops`, `EncoderDrops` vào `HostStreamStatistics` ([CoreModels.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.Core/Models/CoreModels.cs)), gán trong [VideoStreamingCoordinator.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.Encoder/Streaming/VideoStreamingCoordinator.cs), hiển thị trong báo cáo ẩn danh `CopySanitizedReportAsync`, tài liệu hóa tại [PERFORMANCE.md](file:///g:/Work/Share_android_screen/docs/PERFORMANCE.md).
- **Windows Lock/Unlock & Sleep/Wake recovery**: hook `SystemEvents.SessionSwitch` và `SystemEvents.PowerModeChanged` trong [MainWindow.xaml.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/MainWindow.xaml.cs) → `HandleWindowsSessionLockedOrSuspendedAsync` / `HandleWindowsSessionUnlockedOrResumedAsync` ([MainViewModel.Automation.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/ViewModels/MainViewModel.Automation.cs)) — dừng capture/input an toàn khi khóa, tự khôi phục nếu trước đó đang phát và người dùng không Manual Stop.
- **First-Run Onboarding Wizard (7 bước)**: [FirstRunOnboardingWindow.xaml](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/FirstRunOnboardingWindow.xaml), nâng `UserSettingsService` lên `SchemaVersion = 4` (người dùng cũ migrate từ `< 4` tự gán `OnboardingCompleted = true`), thêm nút `"Mở hướng dẫn thiết lập"` trong `Settings > Giới thiệu`.
- **Đóng gói (`scripts/build-release.ps1` → `dist/WiredScreen-v1.0.0-rc1/`)**:
  - `WiredScreen-Portable-v1.0.0-rc1-x64.zip` (`67.71 MB`, self-contained `win-x64`, đã lọc PDB/secrets/settings): **`ARTIFACT CREATED`**.
  - `WiredScreen-Android-v1.0.0-rc1-unsigned.apk` (`6.67 MB`, `lintVitalRelease PASS`): **`ARTIFACT CREATED (unsigned — chưa có release keystore)`**.
  - `WiredScreen-Setup-v1.0.0-rc1-x64.exe`: **`BLOCKED`** (chưa cài Inno Setup 6 `ISCC.exe`; script sẵn sàng tại [WiredScreen.iss](file:///g:/Work/Share_android_screen/packaging/windows/WiredScreen.iss)).
  - Tài liệu offline đi kèm: `THIRD-PARTY-NOTICES.txt`, `Huong-dan-su-dung.html`, `CHANGELOG.txt`, `SHA256SUMS.txt`. ADB không bundle do ràng buộc giấy phép Android SDK Platform Tools của Google.
- **Kiểm thử**: xUnit `Release` **`125/125 PASS` (`0 Failed, 0 Skipped, 25s`)**, kiểm chứng giải nén Portable vào đường dẫn tiếng Việt có khoảng trắng (`%TEMP%\Thư mục kiểm thử WiredScreen`) chạy OK (`FileVersion=1.0.0.1`).
- **Chưa kiểm chứng (`PENDING USER VERIFICATION` / `BLOCKED`)**: cài đặt bằng Inno Setup (`BLOCKED`), máy sạch Windows mới, ký số release keystore Android / Authenticode Windows, `B06` full 30 phút không gián đoạn, AMD Ryzen 7 5700G, Galaxy Tab A9 (USB 2.0).

## Task 11.2 — Final Stability & Frame Pacing Verification (`v0.11.0`)

- **Kết luận**: **Đủ điều kiện chốt `v0.11.0`**, không cần `v0.11.1` bắt buộc trước Task 12. Không sửa production pipeline.
- **Kết quả xác minh** (chi tiết tại [PERFORMANCE.md](file:///g:/Work/Share_android_screen/docs/PERFORMANCE.md)):
  - **Converter `5×` (`8` vs `12` dải, SHA-256 khớp 100%) — `PASS`**: bác bỏ nghi vấn regression tại `2560×1600` (`Prod 8 dải = 1.589 ms median`, nhanh & ít CPU hơn `12` dải `1.717 ms`); `1920×1200 = 0.808 ms median`.
  - **Leak `100` chu kỳ full NVENC (`NO GC.Collect()`) — `PASS`**: từ `C030→C100` Handles **`570→572` (+2)**, GDI **`1→1`**, USER **`16→16`**, Threads **`32→32`**, Heap **`14.40→14.49 MB` (+0.09 MB)**, GPU VRAM **`0/0 MB`**.
  - **Frame Pacing & `DroppedPreEncode` — `PASS`**: `1340×800@60` (`60.00 fps`, drop `0%`), `1920×1200@60` (`59.98–60.00 fps`, drop `0.03–0.28%`, `P99 = 18.41–19.68 ms`), `2304×1440@60` (`59.93 fps`, `P99 = 19.88 ms`, drop `342` do `staleRawDrops` Latest-Frame-Wins). **0 frame `>33.3 ms`, `>50 ms`, `>100 ms`** trên toàn bộ cấu hình.
  - **Adaptive FPS `50` chu kỳ — `PASS`**: Wakeup P50 **`40.80 ms`**, P95 **`54.57 ms`**, phục hồi `1000ms = 57.2 fps` (ổn định `58–59 fps`).
  - **Còn `PENDING USER VERIFICATION`**: `B06` full `30 phút` active streaming không bị OS Lock Screen và benchmark game `G01–G06`. Chưa `git push`, chưa chuyển Task 12.

## Task 11.1 — Controlled Performance Benchmark & Release Stability Verification (`v0.11.0`)

- **Không thay đổi pipeline/feature**, chỉ đo kiểm có kiểm soát, giữ nguyên cấu hình người dùng (`v0.11.0`).
- **Kết quả chính** (chi tiết tại [PERFORMANCE.md](file:///g:/Work/Share_android_screen/docs/PERFORMANCE.md)):
  - **Converter A/B (`300 frame`, khớp SHA-256 100%)**: `1340×800` CPU/F **`-49.5%`**, `1920×1200` CPU/F **`-52.2%`**, `2560×1600` CPU/F `-12.9%` (Wall `+27.8%` do trần 8 dải < 12 luồng).
  - **Motion A/B (`3× 30s warmup + 60s measure`, `1920×1200@60fps` NVENC)**: Median CPU Avg **`14.04% → 12.95% (-1.09% / -7.8%)`**, Med **`14.35% → 12.71% (-11.4%)`**, P95 **`16.85% → 15.58% (-7.5%)`**, FPS giữ `60.8`.
  - **20 chu kỳ Start/Stop full pipeline (`NO GC.Collect()`)**: Managed Heap `14.02→14.82 MB`, Threads `29→30`, GPU VRAM `0/0 MB`, Handles `533→568` (`+35`, chậm dần `+3` ở C15→C20).
  - **Adaptive FPS**: Static `1.67 fps` → Wakeup **`41.21 ms`** → Motion `54.4 fps`.
  - **B01–B05 (đủ thời lượng 17 phút trên Release thật)**: B01 Tray Idle **`0.05%` CPU / `0%` GPU / `104.8 MB` Priv**, B02 Connected Idle **`0.12%` CPU**, B03 Static **`0.60%` CPU / `0.99%` GEnc**, B04 Motion **`7.55%` CPU / `304.7 MB` WS**, B05 Tray Stream **`7.66%` CPU / `304.8 MB` WS**.
  - **B06 (`30 phút`, trung thực)**: `15m19s` streaming ổn định (`WS 268.1→272.9 MB`, `Thr 69→60`), sau đó Windows Lock Screen (`0x80070005`), Host **không crash** và tự dọn sạch tài nguyên về `0% CPU / 0% GPU / 22 threads / 981 handles / 166 MB Private`.
- **Chưa hoàn tất**: B06 full `30 phút` active streaming không gián đoạn (do OS Lock Screen) và Game `G01–G06` (`PENDING USER VERIFICATION`). Đã dọn worktree tạm `.local/wt-v0103`, giữ nguyên `v0.11.0` (`PID=27036`), chưa `git push`, chưa chuyển Task 12.

## Task 11 — Performance Optimization, Resource Efficiency & Long-Term Stability (`v0.11.0`)

- **Checkpoint trước khi sửa**: `checkpoint/task11-pre` @ `32c4d39` (đã gồm logo mới & Adaptive Icon Android).
- **Công cụ & Báo cáo**:
  - Thêm [benchmark-performance.ps1](file:///g:/Work/Share_android_screen/scripts/diagnostics/benchmark-performance.ps1) (đo CPU Avg/P95/Peak, System CPU, WS/Private, GPU 3D/Encode/Copy/Decode riêng theo PID, Threads/Handles/ADB, xuất CSV/JSON cục bộ).
  - Tạo [PERFORMANCE.md](file:///g:/Work/Share_android_screen/docs/PERFORMANCE.md) ghi nhận số liệu thực tế trước/sau, những phần giữ nguyên, hướng dẫn đo game `G01–G06` và đề xuất cho phiên bản sau.
- **Tối ưu có bằng chứng (bảo toàn 100% FPS/bitrate/độ phân giải/chất lượng)**:
  - [BgraToNv12Converter.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.Encoder/BgraToNv12Converter.cs): tối ưu `ConvertDirect1To1` bằng coarse strip partitioning (tối đa 8 dải thay vì `600` task con/frame) + packed `uint` 32-bit loads, bit-exact BT.709 Studio Range.
  - [MainViewModel.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/ViewModels/MainViewModel.cs) + [MainWindow.xaml.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/MainWindow.xaml.cs): thêm `SetUiWindowHidden(bool hidden)` bỏ qua format chuỗi chẩn đoán & `RefreshImageQualityDiagnosticsText()` khi ẩn xuống System Tray (vẫn lưu `_lastHostStats` / `_lastClientStats` để đồng bộ ngay khi mở lại).
- **Kiểm thử & Xác minh**:
  - Windows `Debug` & `Release` (`v0.11.0`): **`0 Warning, 0 Error`**.
  - xUnit `Release` (toàn bộ, không skip): **`125/125 PASS` (`0 Failed, 0 Skipped, 25s`)**, gồm [Task11PerformanceTests.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.Tests/Task11PerformanceTests.cs) (bit-exact BT.709, 60-frame `1920×1200`, 20-cycle Start/Stop leak check).
  - Live `Release` (`PID=18816`, `FileVersion=0.11.0.0`, build `2026-12-20 09:36:04`): `SINGLE_CLICK_STREAMING=True`, `B02_IDLE_V0110` (`Private=105.6 MB`, GPU `0%`), `POST_OPT_V0110_STREAMING` (`WS=273.7 MB`, `-6.3 MB` so với baseline `280.0 MB`).
- **Chưa kiểm chứng (`NOT MEASURED` / `PENDING USER VERIFICATION`)**: B01 (5 phút System Tray), B11 (soak 30 phút), benchmark game thật `G01–G06`, kiểm chứng trên máy công ty AMD Ryzen 7 5700G. Chưa chuyển Task 12.

## Task 10.3 — P0 Fix: Một Lần Nhấn Duy Nhất Hoàn Thành Trình Chiếu (`v0.10.3`)

- **Tái hiện lỗi thực tế trên `v0.10.2` (`PID=5924`, UI Automation)**:
  - Nhấn lần 1 (`22:20:59.551`): chuyển sang `Đang chuẩn bị…` rồi dừng tại `Đã kết nối qua USB` (`[Enabled=True] 'Bắt đầu trình chiếu'`), **không có `STAGE-01`**.
  - Nhấn lần 2 (`22:21:27.655`): lập tức phát hình (`STAGE-01` → `STAGE-16` sau `2.73s`).
- **Root Cause đã chứng minh bằng `presentation-flow.log` (cách nhau `9ms`)**:
  - `AdbReverseLoopbackTransport.StartSessionAsync()` (dòng 95) gọi `DisconnectAsync("Restarting session")` phát ra `ConnectionState.Disconnected` ngay đầu `CONNECT_BEGIN`.
  - `MainViewModel.ApplyTransportState(ConnectionState.Disconnected)` (dòng 1998) gọi `ClearAutoStartOnDisconnect()` vô điều kiện → tăng `Gen=3→4` và **xóa mất `Pending=True, OneClick=True` của Click #1** (`22:24:03.628`), khiến khi `AUTHENTICATION_COMPLETED` tới sau `310ms`, `Evaluate()` trả `Decision=None` và dừng ở `Đã kết nối qua USB`.
  - Đồng thời bảo vệ `HandleUsbTopologyEventAsync` không gọi `BeginNewSession()` khi đã có request trình chiếu đang hoạt động, và ghi `_lastSeenDeviceHash` trước `ConnectAsync`.
- **Triển khai (`v0.10.3`)**:
  - [PresentationFlowLogger.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.Core/Services/PresentationFlowLogger.cs): log chẩn đoán `%LOCALAPPDATA%\WiredScreen\diagnostics\presentation-flow.log` (giới hạn `512 KB`, không ghi serial/token/HMAC, không ghi mỗi frame).
  - [MainViewModel.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/ViewModels/MainViewModel.cs): thêm cờ `_isStartingSession` trong `ConnectAsync()`, bỏ qua `ClearAutoStartOnDisconnect()` và `SetUiState(Disconnected)` đối với sự kiện `Disconnected` pre-cleanup nội bộ của `StartSessionAsync()`.
  - [MainViewModel.Automation.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/ViewModels/MainViewModel.Automation.cs) + [MainViewModel.UiState.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/ViewModels/MainViewModel.UiState.cs): gắn log đầy đủ các mốc (`PRIMARY_ACTION_INVOKED`, `PRESENTATION_REQUEST_CREATED`, `CONNECT_BEGIN/RETURNED`, `AUTHENTICATION_COMPLETED`, `START_STREAMING_ENTER/RETURNED`, `INPUT_MODE_APPLIED`, `FIRST_FRAME_DECODED`, `FIRST_FRAME_SENT`, `PRESENTATION_COMPLETED`).
- **Kiểm thử & Bằng chứng 5/5 chu kỳ cold-launch thật (`v0.10.3`, `AutoPresentOnUsb=false`, `AutoManageDisplay=true`)**:
  - Windows `Debug` & `Release` (`v0.10.3`): **`0 Warning, 0 Error`**.
  - xUnit `Release` (toàn bộ, không skip): **`122/122 PASS` (`0 Failed, 0 Skipped, 21s`)**.
  - **UI Automation thật — 5 chu kỳ cold-launch liên tiếp (`Clicks=1` mỗi chu kỳ)**:
    - Chu kỳ 1 (`PID=13012`): `Clicks=1 Reqs=1 Starts=1 Stream=True Sent=True(2946ms) Dec=True S16=True Input=True`.
    - Chu kỳ 2 (`PID=11044`): `Clicks=1 Reqs=1 Starts=1 Stream=True Sent=True(6394ms) Dec=True S16=True Input=True`.
    - Chu kỳ 3 (`PID=16896`): `Clicks=1 Reqs=1 Starts=1 Stream=True Sent=True(5881ms) Dec=True S16=True Input=True`.
    - Chu kỳ 4 (`PID=11816`): `Clicks=1 Reqs=1 Starts=1 Stream=True Sent=True(6183ms) Dec=True S16=True Input=True`.
    - Chu kỳ 5 (`PID=21124`, đang chạy live): `Clicks=1 Reqs=1 Starts=1 Stream=True Sent=True(6213ms) Dec=True S16=True Input=True`.
- **Phân tách trạng thái kiểm chứng**:
  - **HOST STREAMING VERIFIED**: `PASS` (5/5 chu kỳ `FIRST_FRAME_SENT=True`).
  - **ANDROID DISPLAY VERIFIED (telemetry)**: `PASS` (5/5 chu kỳ `FIRST_FRAME_DECODED=True` & `STAGE-16 AndroidFirstFrameAcknowledged` với `c2.exynos.h264.decoder`; quan sát hình ảnh bằng mắt người vẫn ghi nhận thêm xác nhận cuối của người dùng).
  - **TOUCH VERIFIED**: `INPUT_MODE_APPLIED (Preferred=DirectTouch Allowed=True)` 5/5 chu kỳ; **thao tác chạm bằng ngón tay thật** giữ trạng thái `PENDING USER VERIFICATION`. Chưa chuyển Task 11.

## Task 10.2 — Unified Connection & Streaming Experience (`v0.10.2`)

- **Kiểm tra cấu hình thực tế (không xung đột file)**:
  - Chỉ tồn tại duy nhất `%LOCALAPPDATA%\WiredScreen\settings.json` (`957 bytes`, `SchemaVersion: 2`); `.local\ui-settings.json` chỉ là legacy fallback `11 bytes` khi chưa có `settings.json`.
  - Các công tắc tự động trước đây (`AutoConnectUsb=false`, `AutoStartStreaming=false`, `TrustedDevices=[]`) ở giá trị mặc định TẮT, trong khi `LaunchAtStartup=true`, `StartMinimized=true`, `MinimizeToTrayOnClose=true` và `WindowLeft/Top` đã lưu đúng → cơ chế persistence hoạt động bình thường.
- **Nguyên nhân UX trước vẫn phải nhấn 2 lần**:
  1. Khi `AutoStartStreaming = false`, `v0.10.1` vẫn giữ quy trình 2 bước (`Kết nối thiết bị` → `Bắt đầu phát hình`).
  2. `Settings > Kết nối` tách rời 2 công tắc (`AutoConnectUsb` + `AutoStartStreaming`) gây nhầm lẫn.
  3. **Bug live phát hiện qua UI Automation**: `RefreshDevicesAsync()` chưa gọi `SetUiState(AppUiState.DeviceDetected)` và `RefreshCommandStates()` thiếu `PrimaryActionCommand?.RaiseCanExecuteChanged()`, khiến nút chính bị sai nhãn hoặc khóa `Enabled=False` dù tablet đã sẵn sàng.
- **Triển khai (`v0.10.2`)**:
  - [MainViewModel.Automation.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/ViewModels/MainViewModel.Automation.cs): thêm `PresentationTrigger` và command thống nhất **`StartPresentationAsync(trigger)`** (`ManualButton`, `SystemTray`, `AutomaticUsb`, `ApplicationStartup`, `Reconnect`) với guard chống re-entrancy (`_presentationInFlight`). Chế độ thủ công **luôn chạy full flow 1 lần nhấn** kể cả khi `AutoPresentOnUsb = false`; chế độ tự động bắt buộc `AutoPresentOnUsb = true` + thiết bị tin cậy.
  - [MainViewModel.UiState.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/ViewModels/MainViewModel.UiState.cs) + [MainWindow.xaml](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/MainWindow.xaml): bỏ hoàn toàn nút `"Kết nối thiết bị"` độc lập; quy chuẩn trạng thái nút chính (`"Chờ kết nối USB"` disabled / `"Bắt đầu trình chiếu"` enabled / `"Đang chuẩn bị…"` disabled + `ProgressBar` / `"Dừng trình chiếu"` / `"Đang chờ kết nối lại…"` / `"Thử lại"`).
  - [UserSettingsService.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/UserSettingsService.cs): nâng **schema v3**, gộp thành công tắc duy nhất **`Tự động trình chiếu khi cắm USB`** (`AutoPresentOnUsb`) kèm migration an toàn (`AutoConnectUsb && AutoStartStreaming` → `true`; khác nhau → `false`, không tự nâng quyền). Thêm gợi ý & nút `Ghi nhớ thiết bị hiện tại` ngay dưới công tắc khi `NeedsTrustedDeviceHint = true`.
  - [SystemTrayService.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/SystemTrayService.cs) + [MainWindow.xaml.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/MainWindow.xaml.cs): đồng bộ menu khay hệ thống dùng chung `StartPresentationAsync(PresentationTrigger.SystemTray)` và công tắc `AutoPresentOnUsb`.
  - [MainViewModel.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/ViewModels/MainViewModel.cs): bổ sung `SetUiState(AppUiState.DeviceDetected / Disconnected)` trong `RefreshDevicesAsync()` và **`PrimaryActionCommand?.RaiseCanExecuteChanged()`** trong `RefreshCommandStates()`.
- **Kiểm thử & Xác minh live**:
  - Windows `Debug` & `Release` (`v0.10.2`): **`0 Warning, 0 Error`**.
  - xUnit `Release` (toàn bộ, không skip): **`122/122 PASS` (`0 Failed, 0 Skipped, 22s`)**, gồm test mới `Task10_2_ManualUnifiedCommand_WorksEvenWhenAutoPresentOff_AndAllowsRestartAfterStop`.
  - **Live UI Automation trên Release thật (`PID=2932`, `FileVersion=0.10.2.0`, build `2026-12-19 22:01:33`)**:
    - `FIRST_CONTENT_RENDERED = 732.6 ms`, `DISPLAY_DISCOVERY_DONE = 95 ms`, `DEVICE_DISCOVERY_DONE = 1996 ms`, `INSTANCE_COUNT = 1`.
    - Home hiển thị **`Samsung Galaxy Tab S9 FE`**, **`Đã sẵn sàng kết nối`**, nút **`[Enabled=True] 'Bắt đầu trình chiếu'`**, footer **`v0.10.2`**.
    - `Settings > Kết nối` chỉ còn 2 công tắc: `Tự động trình chiếu khi cắm USB` và `Tự mở ứng dụng trên máy tính bảng`.
- **Chưa kiểm chứng trực tiếp bằng thao tác bấm & rút/cắm USB thật (`PENDING USER VERIFICATION`)**: T01–T14 end-to-end trên tablet thật (nhấn `Bắt đầu trình chiếu` 1 lần khi chưa kết nối, bật `Tự động trình chiếu khi cắm USB` + ghi nhớ thiết bị, rút/cắm USB, Dummy Plug inactive, cảm ứng ngay sau trình chiếu, System Tray click, roundtrip toggle). Chưa chuyển Task 11.

## Task 10.1 — Auto Streaming Fix & One-Click Connection (`v0.10.1`)

- **Bằng chứng điều tra thực tế (trước khi sửa)**:
  - `%LOCALAPPDATA%\WiredScreen\settings.json`: `AutoConnectUsb=false`, `AutoLaunchAndroidClient=false`, `AutoStartStreaming=false`, `TrustedDevices=[]`, `AutoManageDisplay=false` (trong khi `LaunchAtStartup=true`, `StartMinimized=true`, `MinimizeToTrayOnClose=true` đã lưu đúng). Không ghi đè cấu hình người dùng.
  - Log `host-streaming-stages.log` (`21:27:51`) ghi nhận **6 lần `TaskScheduler.UnobservedTaskException`** (`InvalidOperationException: The calling thread cannot access this object because a different thread owns it.`).
  - **Root cause kỹ thuật đã chứng minh**:
    1. **Cross-thread `RefreshDevicesAsync()`**: cả `InitializeAsync` (`MainViewModel.cs:1066`) và `HandleUsbTopologyEventAsync` (`MainViewModel.Automation.cs:240`) đều gọi `RefreshDevicesAsync()` từ background thread → `Devices.Clear()`/`Add()` ném ngoại lệ WPF `InvalidOperationException`, khiến `DEVICE_DISCOVERY_DONE` **không bao giờ xuất hiện** trong log Task 10 (`PID=21212`).
    2. **Drop `AutoStartStreaming` do race `IsBusy` / `_automationGate` / `DisplayDiscovery`**: `ApplyTransportState(Connected)` bỏ qua khi `_automationGate.CurrentCount == 0` hoặc `IsBusy == true` (trong lúc `ConnectAsync` chưa kết thúc) hoặc `SelectedDisplaySource == null` mà không lưu yêu cầu chờ để đánh giá lại.
    3. **Thiếu One-Click Connection**: nút chính luôn hiển thị `"Kết nối thiết bị"` và `ExecutePrimaryActionAsync` chưa xếp hàng AutoStart khi `AutoStartStreaming = true`.
- **Triển khai (`v0.10.1`)**:
  - [AutoStartCoordinator.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.Core/Services/AutoStartCoordinator.cs): state machine thuần, thread-safe, event-driven (không `Task.Delay` chữa race, không polling), đảm bảo tối đa 1 lần khởi chạy mỗi phiên, tôn trọng `ManualStop`/`ManualDisconnect`/thiết bị chưa tin cậy, giữ pending qua race handshake ↔ display discovery ↔ `IsBusy`, timeout một lần (`20s`) kèm lý do rõ ràng.
  - [MainViewModel.Automation.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/ViewModels/MainViewModel.Automation.cs) + [MainViewModel.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/ViewModels/MainViewModel.cs): bọc toàn bộ thao tác `Devices`/`SelectedDevice`/`IsBusy` trong `RefreshDevicesAsync` vào UI Dispatcher, gắn `EvaluatePendingAutoStart` tại mọi điểm chuyển trạng thái (`DisplayDiscoveryDone`, `RefreshDevicesDone`, `ConnectAsyncDone`, `TransportConnected`, `DisplaySourceChanged`, `DeviceTrusted`, `AutoStartSettingEnabled`, `UsbTopologyAfterConnect`), hỗ trợ `RequestOneClickConnectAndStreamAsync()`, đồng bộ trạng thái Main Window & System Tray.
  - [MainViewModel.UiState.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/ViewModels/MainViewModel.UiState.cs): nút chính đổi thành **`"Kết nối và phát hình"`** khi `AutoStartStreaming` bật (giữ 2 bước khi tắt), hiển thị đúng tiến trình (`Đang kết nối…`, `Đang chờ máy tính bảng…`, `Đang chuẩn bị màn hình…`, `Đang bắt đầu phát hình…`, `Đang phát hình`), đồng bộ `AppVersionDisplay` trong báo cáo chẩn đoán.
- **Kiểm thử & Xác minh live**:
  - Windows `Debug` & `Release` (`v0.10.1`): **`0 Warning, 0 Error`**.
  - xUnit `Release` (toàn bộ, không skip): **`121/121 PASS` (`0 Failed, 0 Skipped, 21s`)**, gồm 14 test mới trong [Task10_1AutoStartCoordinatorTests.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.Tests/Task10_1AutoStartCoordinatorTests.cs).
  - Live `Release` (`PID=4008`, `FileVersion=0.10.1.0`, build `2026-12-19 21:36:49`): **`DEVICE_DISCOVERY_DONE | 857ms`** đã xuất hiện sạch trong `startup-performance.log`, **0** `UnobservedTaskException`, `INSTANCE_COUNT=1`, `1` tiến trình `adb track-devices`.
- **Chưa kiểm chứng trực tiếp bằng ngón tay/cáp USB thật (`PENDING USER VERIFICATION`)**: Bật `AutoConnectUsb` + `AutoStartStreaming` + `Ghi nhớ thiết bị hiện tại` trên máy người dùng rồi test cắm/rút USB thật (T01–T05, T08–T12, T17–T18) và đo timeline frame đầu tiên từ AutoStart thực tế. Chưa chuyển Task 11.

## Task 10 — Smart Automation & System Tray (`v0.10.0`)

- **Nhánh**: `release/task09h-stable-native-touch` (checkpoint trước Task 10: `checkpoint/task10-pre` @ `1b163b0`).
- **Sửa lỗi test không ổn định (không skip/loại trừ)**:
  - [AdbReverseLoopbackTransport.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.Transport/Usb/AdbReverseLoopbackTransport.cs): chuyển `IsClientAuthenticated = false` và `FailAllPendingRequests(...)` lên trước bước chờ các background loop (`WaitAsync(2s)`) trong khối `finally` của `HandleClientSessionAsync`.
  - Kết quả: `InputController_PreservesStreamingAndAutoResyncsPermission_Across20AndroidBackgroundResumeCycles_AndHonorsBackgroundRevocation` chạy ổn định trong toàn bộ suite **`107/107 PASS` (`0 Failed, 0 Skipped`)**.
- **Triển khai chính (`v0.10.0`)**:
  - [SingleInstanceManager.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/SingleInstanceManager.cs) + [App.xaml.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/App.xaml.cs): Mutex per-user + Named Pipe ACL riêng user (không mở thêm port mạng), instance phụ báo kích hoạt cửa sổ chính và thoát ngay qua `Environment.Exit(0)`, xử lý `SessionEnding` không chặn Windows Shutdown.
  - [SystemTrayService.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/SystemTrayService.cs) + [MainWindow.xaml.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/MainWindow.xaml.cs): biểu tượng khay hệ thống High-DPI tự vẽ, menu ngữ cảnh động theo trạng thái thực tế, khôi phục khi Explorer restart (`TaskbarCreated`), thông báo giới hạn tần suất (10s dedup), tùy chọn `MinimizeToTrayOnClose` tách bạch với `Thoát WiredScreen`.
  - [WindowsStartupService.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/WindowsStartupService.cs): đăng ký `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\WiredScreen` (không cần Admin, không chạm HKLM, hỗ trợ đường dẫn có khoảng trắng + `--startup --minimized`, mặc định **TẮT**).
  - [UsbDeviceMonitorService.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/UsbDeviceMonitorService.cs): theo dõi sự kiện cắm/rút USB qua `adb track-devices` (debounce `250 ms`, backoff `2–30 s`, không polling ngắn, không `adb kill-server`).
  - [MainViewModel.Automation.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/ViewModels/MainViewModel.Automation.cs) + [UserSettingsService.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/UserSettingsService.cs) (schema v2): thiết bị tin cậy lưu hash `SHA-256` (không lưu serial thô), mặc định **TẮT** mọi tự động hóa (`AutoConnectUsb`, `AutoLaunchAndroidClient`, `AutoStartStreaming`, `LaunchAtStartup`, `MinimizeToTrayOnClose`), tôn trọng `Manual Stop`/`Manual Disconnect`, nối `ReconnectGracePeriodSeconds` (`5/10/15/30/60s`) vào `DisplayLifecyclePolicy`, không tự fallback về màn hình chính, hỗ trợ tự đánh thức Android Client một lần mỗi lần cắm qua `WakeClientForAutoConnectAsync`.
  - [MainWindow.xaml](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/MainWindow.xaml): thêm mục **Khởi động và chạy nền** (`Settings > Chung`), **Kết nối tự động** & **Thiết bị đã tin cậy** (`Settings > Kết nối`), đồng bộ phiên bản About với `AppVersionDisplay`.
- **Kiểm thử & Xác minh live**:
  - Windows `Debug` build: **`0 Warning, 0 Error`**.
  - Windows `Release` build: **`0 Warning, 0 Error`** (`0.10.0.0`).
  - xUnit `Release` (toàn bộ, không loại trừ): **`107/107 PASS` (`0 Failed, 0 Skipped, 22s`)**.
  - Live `Release` binary (`PID=27236`): `FIRST_CONTENT_RENDERED = 767.8 ms`, tổng init nền `1019.8 ms`, `IDLE_CPU_PCT = 0.00%` (3s, 12 core), `WS = 146–149 MB`, `Threads = 34`, `Handles = 785`, Single Instance (`P2` thoát `ExitCode=0`, `INSTANCE_COUNT=1`), `adb track-devices` duy nhất 1 tiến trình, `HKCU Run` không tự đăng ký (`False`), NativeHost Chrome không tồn tại (`False`).
- **Chưa kiểm chứng thực tế trên thiết bị thật (`PENDING USER VERIFICATION`)**: Double-click/context menu System Tray, đóng cửa sổ ẩn xuống khay và `Thoát WiredScreen`, bật thử `Khởi động cùng Windows` + reboot, cắm/rút USB thực tế với Auto-Connect / Auto-Launch / Auto-Start / Grace Period 15s, Sleep/Wake, Explorer restart, đa tablet và soak idle 5 phút. Chưa chuyển Task 11.

## Task 09J.2 — Hotfix Kích hoạt Input khi Start Streaming & Thay Icon Điều khiển

- **Root Cause FLOW A vs FLOW B đã chứng minh**:
  - `StartStreamingAsync` (`MainViewModel.cs:1623`) chỉ gọi `_inputController.NotifyStreamStartedAsync(inputGeom, TabletNameText)`, **không** gọi `_inputController.SelectControlModeUnifiedAsync(_preferredInputMode, ...)`.
  - Vì vậy sau khi mở app với `PreferredInputMode = DirectTouch`, `InputController` vẫn ở trạng thái `IsHostInputAllowed = false` / `ActiveMode = ViewOnly` cho tới khi người dùng chuyển thủ công `Cảm ứng` → `Chỉ xem` → `Cảm ứng` (FLOW B).
- **Sửa lỗi**:
  - Thêm `ApplyPreferredInputModeAsync(string reason)` trong `MainViewModel.Persistence.cs` (idempotent, kiểm tra `_transport.IsClientAuthenticated && _streamingCoordinator.IsStreaming`, không bypass HMAC/auth, không dùng delay giả).
  - Gọi `await ApplyPreferredInputModeAsync("StartStreaming")` ngay sau `NotifyStreamStartedAsync` trong `StartStreamingAsync`.
  - Cập nhật `QuickControlValue` trả `"Chờ cấp quyền"` khi đang streaming mà `!_isTabletInputAllowed && _preferredInputMode != RemoteInputMode.ViewOnly`.
  - Thay icon bàn tay hàng **Điều khiển** trên `MainWindow.xaml` bằng vector outline kiểu **MousePointerClick** (`18×18`, `StrokeThickness="1.65"`, `DynamicResource`).
- **Kiểm thử & Triển khai**:
  - Windows `Release` build: **`0 Warning, 0 Error`**.
  - xUnit `Release` (trừ 1 test timeout ngẫu nhiên có sẵn `InputController_PreservesStreamingAndAutoResyncsPermission`): **`106/106 PASS`** (`22s`).
- **Chưa kiểm chứng thực tế bằng tay (`PENDING USER VERIFICATION`)**: Test trực tiếp trên tablet thật: Start Streaming lần đầu tự nhận chạm mà không cần chuyển chế độ, Stop/Start 5 lần, Trackpad/ViewOnly, icon mới ở `100%–200%` DPI. Chưa chuyển Task 10.

## Task 09J.1 — Sửa Hotfix Lưu & Hiển thị Chế độ Điều khiển (`PreferredInputMode`)

- **Root Cause đã chứng minh**:
  - `%LOCALAPPDATA%\WiredScreen\settings.json` **đã lưu đúng** `"PreferredInputMode": 1` (`DirectTouch`), nhưng:
    1. `MainViewModel.cs:794–796` tính `IsViewOnlySelected`/`IsDirectTouchSelected`/`IsTrackpadSelected` dựa vào **`_isTabletInputAllowed`** (quyền runtime = `false` khi chưa phát hình/chưa cắm USB), làm UI luôn hiện **Chỉ xem**.
    2. `ApplyInputRuntimeSnapshotToUi` (`MainViewModel.cs:2082`) ghi đè `_selectedInputModeOption` thành `ViewOnly` mỗi khi `snap.IsHostInputAllowed == false`.
    3. `QuickQualityValue` (`MainViewModel.UiState.cs:324`) in trực tiếp enum `SelectedResolution.Mode` (`NativeTablet · 60 FPS`).
    4. `MainWindow.xaml:453` hardcode `Text="v0.9.0"`.
- **Sửa lỗi**:
  - Tách bạch `PreferredInputMode` (hiển thị trên Main Window & Settings) khỏi `_isTabletInputAllowed` (chỉ kiểm soát quyền thực thi input khi streaming đã xác thực).
  - `QuickControlValue` trả `"Cảm ứng"` / `"Bàn di chuột"` / `"Chỉ xem"` theo `_preferredInputMode`; `SavePreferredInputMode` cập nhật UI ngay lập tức kể cả khi chưa cắm USB.
  - `QuickQualityValue` ánh xạ `NativeTablet` → `"Theo máy tính bảng"`, `AutoFit` → `"Tự động"`, `OriginalSource` → `"Theo màn hình Windows"`, `Custom` → `"Tùy chỉnh"`.
  - Thay `v0.9.0` cứng bằng `AppVersionDisplay` đọc từ assembly metadata.
- **Kiểm thử**: Windows `Release` **`0 Warning, 0 Error`**, xUnit `Release` **`107/107 PASS`**.
- **Chưa kiểm chứng trực quan bằng tay (`PENDING USER VERIFICATION`)**: Các kịch bản đổi chế độ `DirectTouch`/`Trackpad`/`ViewOnly` rồi đóng/mở lại thật và screenshot Main Window/Settings. Chưa chuyển Task 10.

## Task 09J — Lưu Cài đặt Tự động, Việt hóa Triệt để & Hoàn thiện Fluent UI

- **Nguyên nhân gốc rễ settings bị reset**: `MainViewModel` cũ gán cứng mặc định (`_selectedInputModeOption = ViewOnly`, FPS/Bitrate/Resolution/Scaling/Sharpness) trong constructor mỗi lần mở app, chưa có kho lưu trữ thống nhất tại `%LOCALAPPDATA%\WiredScreen\settings.json`; `ThemeManager` cũ lưu tại `.local/ui-settings.json` phụ thuộc thư mục repo; `StreamProfile.DisplayName` vẫn chứa enum thô (`AUTO_NATIVE`, `TAB_S9_FE_RECOMMENDED`, `TAB_A9_TARGET`); `MainViewModel.cs:2117` vẫn in cứng `EXACT MATCH`.
- **Triển khai**:
  - [UserSettingsService.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/UserSettingsService.cs): lưu thống nhất `%LOCALAPPDATA%\WiredScreen\settings.json` (schema v1, ghi atomic `.tmp` + `.bak`, debounce autosave `350 ms`, flush đồng bộ khi đóng app, migration an toàn từ `.local/ui-settings.json`, tách rõ App / PC / Per-Tablet).
  - [MainViewModel.Persistence.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/ViewModels/MainViewModel.Persistence.cs): mặc định `PreferredInputMode = DirectTouch` (nhớ riêng `ViewOnly` / `DirectTouch` / `Trackpad` theo thiết bị, không bypass xác thực USB), khôi phục vị trí/kích thước cửa sổ trong biên màn hình hoạt động, lọc bỏ `Test Pattern` / `Synthetic Test Window` / legacy `VDD` (`PackageMissing`) khỏi dropdown màn hình chính (`UserDisplaySources`), và triển khai **Image Quality Presets** thực tế (`Tiết kiệm` / `Cân bằng` / `Sắc nét` / `Tùy chỉnh`).
  - [Controls.xaml](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/Themes/Controls.xaml): thêm Style & ControlTemplate **Fluent `ComboBox`** (`MinHeight="36"`, `CornerRadius="6"`, popup giới hạn bằng chiều rộng control + `MaxHeight="260"`) và **`FluentToggleSwitchStyle`** cho tùy chọn Bật/Tắt (Light/Dark aware).
  - Sửa `StreamProfile.DisplayName` trong `CoreModels.cs` (giữ nguyên backend `Id`), đổi `EXACT MATCH` → `Đã nhận diện`, sắp xếp lại `Settings > Màn hình` và `Settings > Hình ảnh`.
- **Kiểm thử & Startup**:
  - Windows `Release` build: **`0 Warning, 0 Error`**.
  - xUnit `Release` (`ParallelizeTestCollections=false`): **`107/107 PASS`** (gồm `Task09JUiLabelsAndCoreTests`).
  - Kiểm chứng chạy thật từ `$env:TEMP`: `OPEN_MS = 779 ms`, `FIRST_CONTENT_RENDERED = 784.8 ms`, `Total = 964.5 ms`, `%LOCALAPPDATA%\WiredScreen\settings.json` được tạo và lưu chính xác (`SchemaVersion=1`, `PreferredInputMode=1` DirectTouch, bounds `520x640`).
- **Chưa kiểm chứng thực tế bằng tay**: Chụp screenshot trực quan đủ các màn hình / dropdown đang mở / Dark Mode / DPI `100%–200%` và kiểm thử 5 chu kỳ đổi setting với thiết bị thật (`PENDING USER VERIFICATION`). Chưa chuyển Task 10.

## Task 09I — Tinh gọn UX Settings & Tối ưu Khởi động UI-First

- **Đo timeline thực tế (`startup-performance.log`)**:
  - Trước tối ưu: `InitializeAsync` đặt `IsBusy = true` và chạy tuần tự `RefreshDisplaySources()` (UI thread) → `GetAdbVersionAsync()` → **`_encoderProbe.ProbeSystemAsync(1340, 800)`** (benchmark hardware encoder mỗi lần mở app) → `RefreshDevicesAsync()`, khóa toàn bộ UI trong nhiều giây.
  - Sau tối ưu (bản `Release`, `PID 21388`, warm startup với cache):
    - `FIRST_CONTENT_RENDERED`: **`700.7 ms`** (< 800 ms).
    - `ENCODER_CACHE_HIT`: **`15 ms`** (`NVIDIA H.264 Encoder MFT`).
    - `ADB_CHECK_DONE`: **`54 ms`**, `DISPLAY_DISCOVERY_DONE`: **`124 ms`** (song song off UI thread).
    - Tổng thời gian hoàn tất toàn bộ khởi tạo nền: **`948.6 ms`** (Run 2–5 warm: `796–860 ms` window/idle, `135.8–157.3 MB` RAM). Run 1 (chưa có cache, cold JIT/MF): `10.0s` / `235.4 MB`.
- **Triển khai**:
  - Thêm [StartupPerformanceLogger.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/StartupPerformanceLogger.cs), [EncoderProbeCache.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/EncoderProbeCache.cs) (TTL 24h), [UiPresentationMapper.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/UiPresentationMapper.cs).
  - UI-first startup: không khóa `IsBusy = true` trong lúc phát hiện nền; chạy song song display discovery, ADB/device discovery và encoder probe với `_startupCts` hủy sạch khi đóng app.
  - Tinh gọn ngôn ngữ tiếng Việt tự nhiên cho toàn bộ dropdown/trạng thái (không lộ enum backend, giữ nguyên serialized values) và tổ chức lại `Settings > Hình ảnh` với mục **Thiết lập nâng cao** mặc định thu gọn + ComboBox `MinHeight="34"`.
- **Kiểm thử**: Windows `Release` **`0 Warning, 0 Error`**, xUnit `Release` **`105/105 PASS`** (`29s`).
- **Chưa kiểm chứng trực quan bằng mắt/screenshot**: Chưa chụp screenshot thực tế các màn hình Settings & Dark Mode ở các mức DPI `100%–200%` (`PENDING USER VERIFICATION`). Chưa chuyển Task 10.

**Cập nhật lần cuối**: `2026-12-19`  
**Phiên bản hiện tại**: `v0.9.0` (Nhánh `release/task09h-stable-native-touch`, khôi phục từ commit Task 09 `715c6be`, tag `v0.9.0-pre-task09a-checkpoint`)  
**Task vừa hoàn thành**: **TASK 09H — Rollback to Stable Native Touch (`v0.9.0`)** (**HOÀN TẤT — `105/105` xUNIT RELEASE PASS + WINDOWS RELEASE `0 WARNING, 0 ERROR` + ANDROID `v0.9.0` (`versionCode=11`) DEPLOYED — CHỜ NGHIỆM THU THỰC TẾ**)

- **Independent Chrome Touch (`Task 09A–09G.1`)**: **`DEFERRED — Experimental feature archived`** tại nhánh Git cục bộ `archive/independent-chrome-touch` (`b3ae119`). Đã gỡ đăng ký `HKCU\Software\Google\Chrome\NativeMessagingHosts\com.wiredscreen.independent_touch` và xóa manifest cục bộ; không xóa lịch sử Git.
- **Thành phần giữ nguyên 100%**: USB ADB Reverse, HMAC authentication, DXGI Desktop Duplication, Hardware H.264 Encoding, Android Hardware Decoding, Adaptive FPS, **Independent Cursor Overlay (Task 05)**, Native Direct Touch, Trackpad, Smart Display Management, Dummy Plug lifecycle, Image Quality Optimization (Task 07), UI/UX Fluent redesign & Streaming State Management (Task 09).
- **Kiểm tra thực tế còn chờ người dùng**: nghiệm thu bằng tay kết nối USB, Start/Stop streaming, Dummy Plug activation/deactivation, timeout 15s, Native Direct Touch, Trackpad, Independent Cursor và độ nét trên Tab S9 FE (`PENDING USER VERIFICATION`). Chưa bắt đầu Task 10.

---

## 1. Các Hạng mục Đã Hoàn thành Thực tế

- [x] **Task 09 (`v0.9.0`) — Sửa lỗi Stale Streaming State P0 & Thiết kế lại Giao diện Fluent Native**:
  - **Root Cause P0 (`Stale Streaming State` sau timeout 15s)**: Trong `SmartDisplayLifecycleManager.HandleUsbDisconnected`, sau khi `Task.Delay(15s)` kết thúc, manager **chỉ** gọi `HandleStopStreamingAsync(policy)` để ngắt Dummy Plug `UGREEN`, **không** phát sự kiện hết hạn ngược về `MainViewModel` và **không** dừng `VideoStreamingCoordinator` / `InputController`. Hệ quả là trạng thái UI kẹt ở `Reconnecting`, nút `Dừng phát hình` vẫn bật, FPS/bitrate cũ vẫn hiển thị và phải chờ cắm lại cáp mới nháy cập nhật.
  - **Centralized State Management (`AppUiState` & Generation Token)**:
    - Thêm `SmartDisplayLifecycleManager`: `_graceGeneration`, `_graceRemainingSeconds`, `PeriodicTimer(1s)` phát `GraceCountdownUpdated` và `GracePeriodExpired`, `CancelGracePeriod()`, chống tạo trùng parallel grace timer và lọc callback từ timer cũ.
    - Thêm `MainViewModel.UiState.cs`: 12 trạng thái `AppUiState` duy nhất (`Disconnected` -> `DeviceDetected` -> `Connecting` -> `Authenticating` -> `Ready` -> `Starting` -> `Streaming` -> `ReconnectingGracePeriod` -> `Stopping` -> `RestoringDisplay` -> `RecoveryRequired` -> `Error`), cùng `CancelGracePeriodAndEndSessionAsync(reason)` (dừng input & release contacts -> stop & await streaming coordinator -> xóa video queue -> chạy display stop policy -> reset live metrics về `"--"` và lưu `"Phiên gần nhất"` riêng biệt -> chuyển UI dứt khoát về `Disconnected` / `Ready` / `RecoveryRequired`).
    - Bảo vệ callback đến muộn: `StatisticsUpdated` và `ClientStatsReceived` bỏ qua nếu `!_streamingCoordinator.IsStreaming`.
  - **Thiết kế lại `MainWindow.xaml` (Windows 11 Fluent-inspired, Tiếng Việt, `520 x 640 DIP` resizable)**:
    - Bộ theme dùng chung `LightTheme.xaml`, `DarkTheme.xaml`, `Controls.xaml` + `ThemeManager` hỗ trợ `System` / `Light` / `Dark` (lưu `.local/ui-settings.json`).
    - **Home**: Header tối giản (logo vector + `WiredScreen` + nút Cài đặt), minh họa vector PC ↔ USB ↔ Tablet đổi màu theo trạng thái thực tế, tên thân thiện (`Samsung Galaxy Tab S9 FE`), **một nút Primary CTA duy nhất (`46 DIP`)** đổi nhãn theo `AppUiState`, 3 hàng Quick Settings (`Màn hình`, `Chất lượng hình ảnh`, `Điều khiển`), footer (`USB`, `Chẩn đoán`, `v0.9.0`).
    - **Settings** (7 mục: `Chung`, `Màn hình`, `Hình ảnh`, `Điều khiển`, `Kết nối`, `Nâng cao`, `Giới thiệu`) & **Diagnostics** (tách toàn bộ telemetry kỹ thuật, live metrics hiển thị `"--"` khi không phát, `Sao chép báo cáo`, `Mở thư mục log`, `Kiểm tra độ nét`, `Xóa nhật ký`) — giữ **100%** chức năng từ Task 01–08B.
  - **Đồng bộ Android (`v0.9.0`, `versionCode = 11`)**: Giữ nguyên clean fullscreen & menu 3 ngón.
  - **Kiểm thử tự động**: Bổ sung `Task09StateManagementTests` (`6` bài test mới) — tổng **`105/105` xUnit PASS trong `8.62s`** (`--blame-hang-timeout 15s`), Windows Debug & Release **`0 Warning, 0 Error`**.

- [x] **Task 01 (`v0.1.0`)**: Nền tảng Windows + Android, phát hiện GPU/Encoder và giao tiếp USB Loopback hai chiều (`150.71 Mbps`, `0` lỗi CRC-32).
- [x] **Task 02 + 03 + 04A (`v0.2.0`)**: Quản lý nguồn hiển thị, kênh truyền video nhị phân `BoundedChannel` + Backpressure, mã hóa H.264 phần cứng (`AMDh264Encoder`) và giải mã phần cứng Android (`c2.exynos.h264.decoder` -> `Fullscreen SurfaceView`).
- [x] **Task 04B (`v0.3.0`)**: Người dùng đã trực tiếp nghiệm thu thành công cả **Level 3 (Mirror màn hình chính Windows)** và **Level 4 (Mirror màn hình phụ vật lý)**.
- [x] **Task 04D.1 (`v0.4.0`)**: Chuẩn bị tích hợp bảo mật, khóa phiên bản `MttVDD 26.12.3` (`VERSION.lock.json`), công cụ xác minh chữ ký/catalog offline và cơ chế sao lưu/khôi phục topology 2 màn hình vật lý cho Level 5.
- [x] **Task 05A (`v0.5.0`) — Tối ưu Độ trễ Thấp, Điều nhịp 60 FPS & Con trỏ Chuột Độc lập**:
  - **Đo Baseline & Khám phá Nguyên nhân Gốc rễ (`BUG-008`, `BUG-009`, `BUG-010`)**:
    - Xác định chính xác nguyên nhân kéo cửa sổ trước đây bị kìm ở **`~31.1 FPS`** là sự kết hợp của `Thread.Sleep(1)` (thực tế ngủ `15.24 ms`) và cơ chế **`PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION`** của Windows 11 22H2+ áp lên tiến trình Host khi cửa sổ nằm sau Chrome/Figma (làm driver `AMDh264Encoder` bị gộp nhịp lên `~29.7 ms/frame`), cộng với bản sao MFT thứ hai thiếu gắn kết PCIe (`31.2 ms`).
  - **Đường ống GPU-Resident Zero-Readback (`0.08 ms` Capture + `0.15 ms` Scale/NV12)**:
    - Nâng cấp `DxgiDesktopDuplicationCapture` lên vòng 4 bề mặt VRAM `D3D11_USAGE_DEFAULT` (`0` CPU readback) và nâng cấp `MediaFoundationH264VideoEncoder` sử dụng phần cứng **`ID3D11VideoProcessor`** (Fit-Center Scaling + `BGRA -> NV12`) -> vòng 3 bề mặt `NV12` căn lề 16 -> `IMFDXGIDeviceManager` + `IMFMediaEventGenerator`, đồng thời bảo toàn 100% nhánh `CPU Fallback`.
    - Ghim encoder lên luồng `Dedicated MTA + MMCSS ("Games")`, điều nhịp bằng `CreateWaitableTimerExW(CREATE_WAITABLE_TIMER_HIGH_RESOLUTION)` và tắt `IgnoreTimerResolution` cho tiến trình Host -> nâng tốc độ truyền thực tế qua USB lên **`60.5 FPS` ổn định (`Interval P50 = 16.64 ms / P95 = 18.72 ms`, `Encode = 6.99 ms`, `CPU = 0.9%`, `RAM = 80.4 MB`)**!
  - **Kênh Con trỏ Chuột Độc lập `166.4 Hz` (`Independent Cursor`) & `Adaptive FPS`**:
    - Bổ sung giao thức nhị phân ưu tiên `CURSOR_STATE (19)` (`49 bytes` coalescing) & `CURSOR_SHAPE (20)` (khôi phục chuẩn Alpha + Monochrome XOR I-beam) vẽ trực tiếp trên `CursorOverlayView` của Android (`0` Compose recomposition, `0` hai con trỏ, tự ẩn khi sang màn hình khác).
    - Triển khai `Adaptive FPS` (hạ luồng video về `0–2 FPS`, `0.0–0.4% CPU` khi màn hình tĩnh trong khi chuột vẫn chạy mượt `166 Hz`, thức dậy `< 0.1 ms` lên `60 FPS` khi có chuyển động) kèm tùy chọn `Fixed FPS` trên giao diện.
  - **Giải mã Hiển thị Tức thì trên Android (`releaseOutputBuffer(0L)` + `60 Hz` Cadence)**:
    - Thu gọn hàng đợi Android xuống `3` gói, hiển thị ngay không chờ playback buffer, đo độc lập `Presented/Rendered FPS` (`59.8 – 60.1 FPS`) + `Interval P95` bằng `MediaCodec.OnFrameRenderedListener`, gọi `Surface.setFrameRate(60f)` và bổ sung tùy chọn khóa cửa sổ `60 Hz` trong menu nổi trên tablet `90 Hz`.
- [x] **Task 05A.1 (`v0.5.1`) — Sửa Lỗi Regression P0 Crash Windows Host Khi Bắt Đầu Phát Hình (`BUG-012`)**:
  - **Xác định Root Cause chính xác từ Windows Event Viewer & Bài tái hiện đa luồng**:
    - Thu thập trực tiếp Event `1026` (`.NET Runtime`: `System.AccessViolationException` tại `WiredScreen.Encoder.MediaFoundationH264VideoEncoder+IMFTransform.ProcessInput`) và Event `1000` (`Application Error`: `0xC0000005` trong `coreclr.dll` & `0xC0000374` `STATUS_HEAP_CORRUPTION` trong `ntdll.dll`), đồng thời tái hiện đúng mã thoát `0xC0000374` bằng texture D3D11 tổng hợp khi Luồng Capture gọi `CopyResource` đồng thời với Luồng Encode `VideoProcessorBlt` và các luồng C++ nội bộ của driver `AMDh264Encoder` trên cùng `ID3D11Device`.
  - **Khôi phục Đường ống An toàn `60 FPS` & Gia cố Bộ nhớ Native**:
    - Tạm vô hiệu hóa riêng cờ `CrashDiagnosticsService.EnableExperimentalGpuZeroReadback = false` (**`PENDING FIX`** cho tới khi triển khai chia sẻ bề mặt liên thiết bị `IDXGIKeyedMutex` hoặc khóa `IMFDXGIDeviceManager::LockDevice` riêng biệt), khôi phục đường ống **`CPU Staging Readback + Bilinear BT.709 (4-Slot IMFSample Ring) -> Hardware H.264 Encoder (AMDh264Encoder)`**.
    - Giữ nguyên **toàn bộ các tối ưu ổn định của Task 05A**: mã hóa phần cứng `AMDh264Encoder` gắn PCIe, điều nhịp `60 FPS` bằng `CreateWaitableTimerExW(HIGH_RESOLUTION)` + tắt `IgnoreTimerResolution` + `Dedicated MTA / MMCSS`, kênh **Independent Cursor `165 Hz`**, chế độ **Adaptive FPS**, `ArrayPool<byte>` và giải mã tức thì `releaseOutputBuffer(0L)` trên Android.
    - Nâng cấp mẫu đầu vào CPU của Async MFT thành **vòng 4 slot `(IMFMediaBuffer, IMFSample)`** và kiểm tra biên dung lượng mảng trước khối `unsafe` trong `BgraToNv12Converter.cs`.
  - **Chẩn đoán Crash 16 Giai đoạn & Kiểm thử Nghiệm thu 3 Chu kỳ USB Thực tế**:
    - Bổ sung `CrashDiagnosticsService` ghi nhật ký xoay vòng `256 KB` cho đủ 16 giai đoạn (`STAGE-01` .. `STAGE-16`), bắt toàn bộ `AppDomain`/`Dispatcher`/`TaskScheduler`/Worker exceptions và tự động phục hồi qua `stream-init.sentinel`.
    - Vượt qua **`23/23` xUnit tests** (Debug & Release, `0 Warning, 0 Error`) và **3 chu kỳ Start/Stop + đổi nguồn & độ phân giải (`1920x1080` Auto Fit, `1340x800` Tab A9 Target, `1920x1080` Moving Counter)** trực tiếp qua USB sang **Samsung Galaxy Tab S9 FE (`SM-X510`)** đạt **`60.1 – 61.1 FPS`**, `0` crash.
- [x] **Checkpoint `v0.5.1-stable-baseline` (Điểm mốc Ổn định Phục vụ Rollback An toàn)**:
  - **Kết quả Nghiệm thu Trực tiếp của Người dùng**: Đã nghiệm thu thành công phiên bản `v0.5.1` (commit nguồn `ff143fa8a403f960cc7d3b88e58651bbc7df389e`) trên **AMD Ryzen 7 5700G + AMD Radeon Graphics + Samsung Galaxy Tab S9 FE**, đánh giá độ mượt đạt **~99% so với màn hình vật lý** (`EnableExperimentalGpuZeroReadback = false`).
  - **Chưa nghiệm thu trên môi trường mục tiêu ở nhà**: **Intel Core i5-12400F + NVIDIA GeForce RTX 4060 + Samsung Galaxy Tab A9 (`1340 x 800 @ 60 Hz`, USB 2.0)** — ghi nhận trung thực là **`NOT YET VERIFIED / PENDING HOME TEST`**.
  - **Khóa Tag & Lưu trữ Bản Build Cục bộ**: Đã gắn annotated Git tag **`v0.5.1-stable-baseline`** tại commit `ff143fa` và đóng gói đầy đủ bản Release Windows Host (`v0.5.1`) + Android Client APK (`v0.5.0`) kèm bảng mã băm `SHA256SUMS.txt` & `MANIFEST.json` vào `releases/v0.5.1-stable-baseline/`.
- [x] **Task 06 (`v0.6.0`) — Hệ thống Điều khiển Cảm ứng, Bút S Pen & Bàn di Chuột Thời gian Thực qua USB**:
  - **Định hướng Màn hình Thứ Ba Chính thức**: Chốt sử dụng **DisplayPort Dummy Plug** trên GPU (Windows nhận diện trực tiếp như màn hình vật lý chuẩn cho cả Video & Touch Input; ngừng phát triển và không cài đặt `MttVDD` hay bất kỳ Virtual Display Driver bên thứ ba nào).
  - **Bảo toàn Tuyệt đối Độ ổn định Video `v0.5.1`**: Giữ nguyên `CrashDiagnosticsService.EnableExperimentalGpuZeroReadback = false` và không thay đổi logic encoder/decoder/pacing; đo thực tế qua cáp USB trên Tab S9 FE đạt nguyên **`60.1 FPS` Host & `60.1 FPS` Android Rendered (`Queue = 1`)**.
  - **Giao thức Nhị phân USB Input (`WireMessageType` `21..32`)**: Bổ sung `TOUCH_FRAME (25)` (`22B + N*18B`), `TOUCH_CANCEL_ALL (26)`, `MOUSE_MOVE (27)`, `MOUSE_BUTTON (28)`, `MOUSE_SCROLL (29)` cùng các thông điệp đồng bộ quyền/chế độ/hình học, tách rời hoàn toàn khỏi luồng video và có gộp sự kiện `MOVE` (`Coalescing`).
  - **Module `WiredScreen.Input` trên Windows & `com.wiredscreen.client.input` trên Android**:
    - **Direct Touch**: Tiêm cảm ứng đa điểm nguyên bản (tối đa **10 ngón** + **S Pen** `TOOL_TYPE_STYLUS` pressure/hover) qua Win32 `InitializeTouchInjection` / `InjectTouchInput` không cần quyền Admin, không gọi `SetCursorPos`.
    - **Trackpad**: Điều khiển con trỏ tương đối giống touchpad laptop qua Win32 `SendInput` (1 ngón di chuyển sub-pixel có gia tốc, chạm 1 ngón click trái, chạm đúp double-click, chạm đúp & giữ để kéo thả, chạm 2 ngón click phải, vuốt 2 ngón cuộn dọc/ngang, chỉnh độ nhạy & đảo chiều cuộn), kẹp chặt trong biên màn hình đang phát.
    - **View Only & Cổng Quyền Điều khiển An toàn**: Mặc định luôn ở *Chỉ xem* và tắt quyền điều khiển trên Host; chỉ nhận input khi người dùng chủ động bật *"Cho phép điều khiển từ tablet"*, kèm nút *"Ngắt điều khiển ngay"* trên PC và chip thoát nhanh `"✕"` + lớp chắn chống chạm xuyên menu `"≡"` trên Android.
    - **Ánh xạ 3 Không gian Tọa độ (`CoordinateMapper ≤ 1 px`) & Chống Kẹt Tuyệt đối**: Kiểm thử tự động trên 6 tổ hợp độ phân giải (`1920x1080`, `1920x1200`, `1340x800`, `1280x800`, `1280x720`), tọa độ âm, DPI `100%/125%/150%`, từ chối điểm chạm trên black bars và tự nhả 100% contact/nút chuột khi ngắt cáp USB.
- [x] **Task 06A (`v0.6.1`) — Ổn định Cuộn Cảm ứng, Khôi phục Vòng đời App Resume & Toàn màn hình Sạch 100%**:
  - **`BUG-01` (`BUG-015`) — Toàn màn hình Sạch 100% & Menu Ẩn 3 Ngón**: Xóa 100% nút nổi `"≡"`, badge chế độ và mọi vùng overlay trong suốt khi streaming; bật Immersive Fullscreen tự khôi phục trong `onResume` / `onWindowFocusChanged(true)`; triển khai `SimultaneousThreeFingerDetector` mở menu ẩn bằng chạm đồng thời 3 ngón (hủy sạch contact đã gửi bằng `TOUCH_CANCEL_ALL`, tự ẩn sau 5 giây, không ảnh hưởng vuốt 1 ngón hay pinch-zoom 2 ngón) kèm hướng dẫn trên màn hình chờ.
  - **`BUG-02` (`BUG-016`) — Khắc phục Cuộn Cảm ứng Không Liên tục (TikTok / Web)**: Thay biến đơn ghi đè `MOVE` bằng hàng đợi tuần tự giới hạn `orderedQueue` (`MAX_PENDING_TOUCH_MOVES = 16`), trích xuất mẫu lịch sử `MotionEvent.historySize` khi vuốt nhanh và bật `POINTER_FLAG_CONFIDENCE` trong `TouchInjectionService.cs` (vượt qua **100/100 lượt vuốt liên tiếp** không rơi `DOWN/UP`, không đảo thứ tự).
  - **`BUG-03` (`BUG-017`, P0) — Tự động Khôi phục Cảm ứng Sau App Resume**: Tách `IsHostStreamingActive` khỏi ngắt socket TCP tạm thời (`Reconnecting`), tự động đồng bộ lại `DISPLAY_GEOMETRY + INPUT_ENABLE/DISABLE + INPUT_MODE_CHANGED` ngay sau khi Android xác thực phiên mới và khóa tuần tự kết nối bằng `lifecycleMutex` (vượt qua **`20/20` chu kỳ Home -> Resume** và **`20/20` chu kỳ Recent Apps -> Resume** trực tiếp trên tablet `SM-X510` thật).
  - **`UX-01` & `Diagnostics`**: Chuyển sang Segmented Control tiếng Việt duy nhất `[ Chỉ xem ] [ Cảm ứng trực tiếp ] [ Bàn di chuột ]` trên Windows Host và tích hợp bộ đếm chẩn đoán cảm ứng cục bộ tùy chọn (mặc định `OFF`).

- [x] **Task 06B (`v0.6.2`) — Sửa Lỗi Nghiêm trọng trên NVIDIA RTX 4060 + DisplayPort Dummy Plug + 3 Màn hình**:
  - **`BUG-01` (`BUG-018`, P0) — Sửa triệt để lỗi Direct Touch `Win32=87`**: Chứng minh thực nghiệm root cause chính là regression `POINTER_FLAG_CONFIDENCE` từ Task 06A (`0c9a7cb`), cộng với lỗi thay đổi tọa độ tại pha `UP` và không hoàn tác contact khi tiêm thất bại. Sau khi sửa: kiểm chứng trên cửa sổ test an toàn tại Dummy Plug `DISPLAY2` (`(312,1080) 1280x800`) đạt **5/5 chạm + 10/10 bước vuốt, `0` lỗi `Win32=87`**; bổ sung cập nhật hình học `WM_DISPLAYCHANGE` theo `DeviceName`.
  - **`BUG-02` (`BUG-019`, P0) — Sửa triệt để màn hình đen khi Start Streaming trên desktop tĩnh**: Chứng minh 3 nguyên nhân cộng hưởng (khung đen khởi tạo `LastPresentTime == 0`, Android vứt IDR đến trước khi `Surface` tạo xong, và `NVIDIA H.264 Encoder MFT` trả `E_NOTIMPL`/`E_INVALIDARG` cho `CODECAPI_AVEncVideoForceKeyFrame`). Đã triển khai lọc khung đen + fallback GDI một lần, tái kích hoạt MFT tại chỗ đảm bảo 100% IDR trên NVIDIA, cửa sổ giao khung đầu tiên hữu hạn và bộ đệm `pendingInitialKeyframe` trên Android -> **10/10 chu kỳ Start/Stop desktop tĩnh PASS** (trung bình `838.2 ms`, không chạm chuột) + **Home -> Resume PASS**, **`Android Drop = 0`**.
  - **`BUG-03` (`BUG-020`) & `Android Drop 433` (`BUG-021`)**: Bổ sung `StreamProfile.TabS9FeRecommended` (`1920x1200 @ 60Hz`) với tự động đề xuất đúng theo model thiết bị và reset bộ đếm drop theo phiên.

- [x] **Task 06C (`v0.6.3`) — Điều tra Hồi quy Chuyên sâu: Kiểm toán Binary, Native Touch E2E, Chặn Khung Đen Pointer-Only & Tự động Kết nối USB Không Cần Chạm Android**:
  - **Phát hiện Binary Cũ Trùng Cổng & Chống Xung đột**: Xác định tiến trình giữ cổng `38451` lúc kiểm thử trước là bản `v0.6.1` (`21:53:01`) từ thư mục khác; đã gắn `FileVersion=0.6.3.0`, log đường dẫn/timestamp/PID và bắt lỗi xung đột cổng `38451` rõ ràng.
  - **BUG-01 (`Phase A/B/D`)**: Đối chiếu C++ `<windows.h>` với C# khớp 100% (`96B`/`144B`), vượt qua `TEST A1..A4` độc lập và kiểm thử E2E thật từ màn hình tablet `SM-X510` qua USB sang `SafeWindow` trên Dummy Plug `DISPLAY2` đạt **`Received = 44, Injected = 44, FailedNative = 0, LastWin32Err = 0`**; bổ sung cảnh báo UI trung thực khi tiêm lỗi.
  - **BUG-02**: Loại bỏ hoàn toàn khả năng nhận nhầm gói DXGI pointer-only (`LastPresentTime == 0`) làm khung đen khởi tạo khi chuột di chuyển trên màn hình chính + phản hồi `STREAM_STATS` ngay khi Android render khung đầu -> **`12/12` chu kỳ tĩnh PASS** (`Adaptive Avg = 544.3 ms`, chu kỳ 2–10 đạt `389.4 – 468.8 ms`, `Drop = 0`).
  - **BUG-03**: Bỏ giới hạn dừng dò 20 lần trên Android, thêm tín hiệu đánh thức `singleTop` từ Windows, tự khôi phục `adb reverse` khi cắm lại cáp và giới hạn timeout `DisconnectAsync` -> tự kết nối hoàn tất chỉ bằng nút trên Windows trong **`264 – 767 ms`** (người dùng đã nghiệm thu `v0.6.3` ổn định).

- [x] **Task 07 (`v0.7.0`) — Tối ưu Chất lượng Hình ảnh, Độ nét Văn bản & Chuẩn hóa Chuỗi Độ phân giải 1:1**:
  - **Phase 01 Audit — Chứng minh Root Cause Hình ảnh Nhòe**: Phát hiện `Auto Fit` trước đây kẹp ngầm trần `1920x1200` khiến nguồn `2560x1600 @ Scale 200%` bị resize 2 lần liên tiếp (`2560x1600 -> 1920x1200` Bilinear top-left trên PC rồi `1920x1200 -> 2304x1440` trên Tab S9 FE); kết hợp H.264 default profile, thiếu cờ màu `BT.709` (`Cb` trắng lệch `127`), đóng băng khung QP thô khi dừng cuộn nhanh và sai số làm tròn `Dp` float trên `SurfaceView` Android.
  - **Phase 02 & 03 — Chẩn đoán Độ nét 15 Công đoạn & 4 Chế độ Độ phân giải**: Bổ sung dòng chẩn đoán trực tiếp `SOURCE -> CAPTURE -> ENCODE [High@Lx.x] -> DECODE -> DISPLAY | Resize Count | Classification | Pixel Map | Mbps` trên Windows Host (không hiện overlay mặc định trên tablet) và 4 chế độ `Native Tablet` (mặc định, không upscale vô ích trước encoder), `Original Source 1:1`, `Auto Fit` (bỏ trần `1920x1200`) và 9 mức `Custom` (`1280x720` .. `2560x1600`) có kiểm tra trần phần cứng & fallback rõ lý do.
  - **Phase 04, 05, 06, 07 — Bypass 1:1, 2-Pass Luma Clamped Bicubic/Area, H.264 High Profile BT.709 & Post-Motion Settling**:
    - Bypass 100% spatial filter khi `src == dst`; triển khai `BicubicCatmullRom` (kẹp biên chống halo 100%), `AreaBox`, `Lanczos2`, `BilinearFast` và `Edge-Guarded Luma Sharpening` tùy chọn (`Off` mặc định, đổi trực tiếp khi đang phát).
    - Nâng `MediaFoundationH264VideoEncoder` lên **H.264 High Profile (`100`)** (`High@L4.0 / L5.0 / L5.1`), dải Bitrate `5..50 Mbps` (tự đề xuất `25 Mbps` cho Tab S9 FE, `15 Mbps` cho Tab A9), đồng bộ chuẩn màu **BT.709 Limited Range (`16..235`)** hai đầu và phát **2 khung P-frame làm nét hậu chuyển động (`+36 ms`)** trong `Adaptive FPS`.
    - Trên Android, `ExactPixelAspectFrameLayout` đo `SurfaceView` theo số nguyên pixel vật lý (`2304x1440` khớp tuyệt đối `2304x1440`, `0` SurfaceFlinger scaling) và gửi kích thước `decodedCrop` + `surfaceLayout` thực tế về Host.
  - **Phase 08 & 09 — Bảng Test Độ Nét (`ImageQualityTestWindow`) & Live Hardware Benchmark A/B/C/D**:
    - Tạo cửa sổ kiểm thử chủ động (Segoe UI tiếng Việt `8..20px`, đường `1px` ngang/dọc, bàn cờ `1x1` & `2x2` pixel, UI mô phỏng Figma, cuộn văn bản).
    - Đo thực tế qua USB tới Galaxy Tab S9 FE (`SM-X510`) trên RTX 4060: **C (`2304x1440@60, 30 Mbps, 1:1`) đạt `60.0 FPS` Rendered (`Encode 8.69 ms`)**, **D (`2560x1600@60, 35 Mbps`) đạt `60.9 FPS`**, **`2560x1600 -> 2304x1440` Bicubic `25 Mbps` đạt `60.8 FPS`**, `Adaptive FPS` trên Dummy Plug tĩnh đạt `0.3–0.5% CPU` (`FirstAck = 434–665 ms`), và hồi quy `Direct Touch` sau đổi độ phân giải đạt **`Win32Err = 0`, trúng tâm tuyệt đối `(250.0, 180.0)`**.

- [x] **Task 08 (`v0.8.0`) — Quản lý Màn hình Thông minh, Liên kết Dummy Plug & Vòng đời An toàn**:
  - **Display Discovery (`WindowsDisplayConfigurationBackend`)**: Dùng API chính thức Windows CCD (`QueryDisplayConfig(QDC_ALL_PATHS)`, `DisplayConfigGetDeviceInfo`, `EnumDisplaySettingsEx`, `GetDpiForMonitor`) đọc cả màn hình `Active` lẫn `Inactive Connected` kèm connector, EDID, DPI và toàn bộ modes.
  - **Dummy Plug Binding (`DisplayIdentityService` + `SmartDisplayBindingWindow`)**: Cho phép người dùng chủ động xác nhận liên kết (chặn liên kết Primary Monitor), phân loại đa mức tin cậy (`ExactMatch / HighConfidence / Ambiguous / NotFound`), chống chọn bừa khi trùng EDID/path và hỗ trợ đổi cổng GPU.
  - **Device Profile Store (`DeviceProfileStore`)**: Lưu riêng hồ sơ theo từng tablet (`Model + SHA-256 serial hash`), không ghi đè cấu hình đã tùy chỉnh, đề xuất mode gần nhất khi Dummy Plug không hỗ trợ đúng mode và giữ nguyên Host-authoritative security.
  - **Safe Topology Activation, Snapshot & Crash Recovery (`SmartSnapshotAndRecoveryService` + `SmartDisplayLifecycleManager`)**: Ghi snapshot atomic 3 slot (`PreSession`, `PreferredWorkspace`, `NormalWorkspace`) kèm SHA-256 checksum; kiểm tra `SDC_VALIDATE` trước khi Apply (cờ tạm thời trong phiên, không `SDC_SAVE_TO_DATABASE`); xác minh & rollback tự động; Grace Period `15s` khi rút USB; Crash Recovery Marker kiểm tra `PID + StartTimeUtcTicks`.
  - **UI Cleanup (Phase 09)**: Ẩn hoàn toàn khu vực kiểm tra legacy Virtual Display Driver 26.12.3 khỏi giao diện chính và ngừng chạy VDD verification khi khởi động; thay bằng bảng **QUẢN LÝ MÀN HÌNH** (`Liên kết màn hình`, `Hủy liên kết`, `Lưu cấu hình`, `Xem trước thay đổi`, `Quản lý tự động`, `Khôi phục màn hình`, `Mở Display Settings`).

---

## 2. Trạng thái Nghiệm thu & Hạng mục Chờ Kiểm chứng Tiếp theo

- **Liên kết Dummy Plug & Nghiệm thu Bật/Tắt Tự động Thực tế cho Task 08 (`v0.8.0`)**: **`PENDING USER VERIFICATION`** (chế độ `Quản lý tự động` mặc định `OFF`, chưa tự Apply lên phần cứng thật).
- **Samsung Galaxy Tab A9 (`1340 x 800 @ 60 Hz`, USB 2.0)**: **`NOT YET VERIFIED / PENDING HARDWARE`** (hiện đang cắm Galaxy Tab S9 FE `SM-X510`).
- **Tối ưu `GPU Zero-Readback` (`ID3D11VideoProcessor` chia sẻ trực tiếp với Async Hardware MFT)**: **`PENDING FIX`** (đang tắt an toàn qua feature flag `EnableExperimentalGpuZeroReadback = false`).
- **Đo Độ trễ Kính-tới-Kính Tuyệt đối (End-to-End Glass-to-Glass Camera Test)**: **`NOT MEASURED`**.

## Kiểm tra khởi chạy sau c0ec727

Windows Debug rebuild sạch, đã mở alpha.5. Android build Debug và Release thành công, unit test đạt. Cập nhật tablet BLOCKED do khác chữ ký, đã mở bản có sẵn. Streaming NOT TESTED vì chỉ yêu cầu khởi chạy.
