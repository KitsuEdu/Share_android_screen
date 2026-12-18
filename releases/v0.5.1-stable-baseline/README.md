# WiredScreen — Checkpoint `v0.5.1-stable-baseline`

Đây là điểm mốc ổn định (**Stable Rollback Baseline**) được khóa sau khi người dùng trực tiếp nghiệm thu thực tế đạt độ mượt **~99% so với màn hình vật lý**.

## 1. Định danh Phiên bản & Git

- **Annotated Git Tag**: `v0.5.1-stable-baseline`
- **Source Commit Hash**: `ff143fa8a403f960cc7d3b88e58651bbc7df389e` (`ff143fa`)
- **Windows Host Version**: `v0.5.1` (.NET 8.0 WPF Release)
- **Android Client Version**: `v0.5.0` (giao thức `appVersion = "0.5.0"`, `build.gradle.kts` `versionName = "0.3.0"`, `versionCode = 3`)
- **Cờ an toàn bắt buộc**: `CrashDiagnosticsService.EnableExperimentalGpuZeroReadback = false`

## 2. Trạng thái Nghiệm thu Thực tế theo Môi trường

- **Environment A (Office — AMD Ryzen 7 5700G + AMD Radeon Graphics + Samsung Galaxy Tab S9 FE qua USB ADB Reverse)**:
  - **ĐÃ NGHIỆM THU TRỰC TIẾP BỞI NGƯỜI DÙNG (`USER VERIFIED`)** — truyền màn hình vật lý thực tế (Level 3 & Level 4) ổn định ở `60 FPS` (`AMDh264Encoder` <-> `c2.exynos.h264.decoder`) kết hợp kênh con trỏ chuột độc lập `165 Hz`, độ mượt đánh giá đạt **~99% so với màn hình vật lý**, `0` crash.
- **Environment B (Primary Target / Home — Intel Core i5-12400F + NVIDIA GeForce RTX 4060 + Samsung Galaxy Tab A9 `1340 x 800 @ 60 Hz` USB 2.0)**:
  - **CHƯA NGHIỆM THU (`NOT YET VERIFIED / PENDING HOME TEST`)**.

## 3. Danh mục Tệp Build Cục bộ & Mã băm SHA-256

*(Các tệp nhị phân `.exe`, `.dll`, `.zip`, `.apk` được lưu cục bộ tại thư mục này và được loại trừ khỏi Git theo quy tắc `.gitignore`)*

| Thành phần | Đường dẫn cục bộ trong `releases/v0.5.1-stable-baseline/` | SHA-256 |
|---|---|---|
| Windows Host Executable | `windows-host/WiredScreen.App.exe` | `5e88db323448daa744557afec043f119efc6a0a2800d2c74f258e2821675fb9e` |
| Windows Host Release Bundle | `WiredScreen-WindowsHost-v0.5.1-Release-win-x64.zip` | `05b44b61468420c37351431dc1586c64cfe7914208a1104a3d3e5f036f520419` |
| Android Client Release APK (Unsigned) | `android-client/WiredScreen-AndroidClient-v0.5.0-release-unsigned.apk` | `7a14d27d4768ae1f7d6c3ab08800d88b5c43cc39cbd552417863a7376aa5d0a7` |
| Android Client Installable APK (Debug-Signed) | `android-client/WiredScreen-AndroidClient-v0.5.0-installable-debug.apk` | `bb386944589c3b7d76479811749f69e03c783d33c4e65b9408fa082970e18c9f` |

## 4. Hướng dẫn Khôi phục (Rollback) khi Cần

Nếu bất kỳ task tiếp theo nào phát sinh regression:
1. Dùng bản chạy sẵn cục bộ ngay lập tức: chạy `releases\v0.5.1-stable-baseline\windows-host\WiredScreen.App.exe` và cài `releases\v0.5.1-stable-baseline\android-client\WiredScreen-AndroidClient-v0.5.0-installable-debug.apk` qua `adb -s <serial> install -r`.
2. Hoặc kiểm tra lại đúng mã nguồn mốc ổn định bằng Git: `git checkout v0.5.1-stable-baseline`.
