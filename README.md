# WiredScreen

**WiredScreen** là giải pháp phần mềm cá nhân biến máy tính bảng Android thành **màn hình mở rộng độc lập (Extend Display)** thực sự cho máy tính Windows thông qua **một sợi cáp USB Type-C duy nhất**, hoạt động hoàn toàn **offline** với độ trễ thấp.

---

## 1. Đặc điểm cốt lõi

- **Extend Display thực sự** (lộ trình hoàn thiện qua Task 01 -> Task 08): Windows nhận diện màn hình thứ hai độc lập để kéo thả cửa sổ và di chuyển chuột liên tục giữa PC và tablet.
- **100% Offline & Riêng tư**: Truyền trực tiếp qua cáp USB (`ADB Reverse Loopback 127.0.0.1` ở giai đoạn đầu, hướng tới `AOAP` ở giai đoạn nâng cao). Không dùng Internet, không dùng Wi-Fi, không phụ thuộc mạng LAN, không dùng USB Tethering, không có cloud/tài khoản/quảng cáo/telemetry.
- **Tương thích đa phần cứng (Zero Hardcoding)**:
  - Hỗ trợ tự động phát hiện và kiểm thử thực tế **NVIDIA NVENC**, **AMD AMF**, **Intel Quick Sync**, **Media Foundation Hardware MFT** và **Software H.264 Fallback** mà không nạp cứng DLL gây lỗi chéo hãng.
  - Phát triển linh hoạt giữa **Environment A (Máy văn phòng — AMD Ryzen 7 5700G + Galaxy Tab S9 FE)** và **Environment B (Máy mục tiêu ở nhà — Intel Core i5-12400F + RTX 4060 + Galaxy Tab A9 1340x800 @ 60Hz qua USB 2.0)**.

---

## 2. Cấu trúc thư mục

```text
WiredScreen/
├── AGENTS.md                 # Quy tắc bắt buộc dành cho AI Agent & Developer
├── README.md                 # Hướng dẫn cài đặt, build, chạy và chuyển máy
├── CHANGELOG.md              # Lịch sử phiên bản
├── .gitignore                # Quy tắc loại trừ file tạm, build output, SDK cục bộ
├── windows/                  # WiredScreen Host (.NET 8 LTS, WPF, C#, Media Foundation/DXGI)
│   ├── WiredScreen.sln
│   ├── WiredScreen.Core/
│   ├── WiredScreen.Encoder/
│   ├── WiredScreen.Transport/
│   ├── WiredScreen.App/
│   └── WiredScreen.Tests/
├── android/                  # WiredScreen Client (Kotlin, Jetpack Compose, MediaCodec, SurfaceView)
│   ├── app/
│   ├── gradle/wrapper/
│   ├── gradlew / gradlew.bat
│   ├── build.gradle.kts
│   └── settings.gradle.kts
├── shared/                   # Đặc tả giao thức nhị phân v1 & schema profile thiết bị
├── drivers/                  # Ghi chú chiến lược Virtual Display Driver (Task 02)
├── scripts/                  # Bộ script PowerShell tự động hóa (hỗ trợ đường dẫn có khoảng trắng)
├── docs/                     # Bộ 16 tài liệu kiến trúc, giao thức, kiểm thử & tiến độ
└── releases/                 # Nơi chứa gói phát hành cục bộ (Task 08)
```

---

## 3. Yêu cầu công cụ để Build

| Thành phần | Công cụ yêu cầu | Ghi chú |
|---|---|---|
| Hệ điều hành | Windows 10/11 64-bit | Không cần quyền Administrator để build hoặc chạy Task 01 |
| Windows Host | **.NET 8.0 LTS SDK** (`8.0.x`) | Có thể cài toàn máy hoặc bản portable cấp user tại `%LOCALAPPDATA%\Microsoft\dotnet` |
| Android Client | **JDK 17** (Eclipse Temurin / JBR) | Gradle 8.9 Wrapper đã đi kèm sẵn trong `android/` |
| Android SDK | **Platform 34**, **Build-Tools 34+**, **Platform-Tools (`adb`)** | Tự động nhận qua `ANDROID_HOME`, `ANDROID_SDK_ROOT` hoặc `%LOCALAPPDATA%\Android\Sdk` |

Kiểm tra nhanh môi trường bằng PowerShell:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\setup\check-environment.ps1
```

---

## 4. Cách Build và Chạy

### 4.1. Build & kiểm thử tự động Windows Host

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build\build-windows.ps1
```

Chạy ứng dụng Windows Host:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build\run-windows.ps1
```

### 4.2. Build Android Debug APK

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build\build-android.ps1 -RunUnitTests
```

File APK đầu ra nằm tại: `android\app\build\outputs\apk\debug\app-debug.apk`.

### 4.3. Cài đặt APK lên máy tính bảng Samsung Galaxy Tab

1. Trên máy tính bảng Samsung Galaxy Tab, bật **Developer Options** -> bật **USB Debugging**.
2. Cắm cáp USB Type-C vào máy tính và chọn chế độ USB **Truyền tệp (File Transfer / MTP)** nếu được hỏi.
3. Chấp nhận hộp thoại xác nhận khóa RSA (**Allow USB debugging**) trên màn hình máy tính bảng.
4. Chạy lệnh triển khai an toàn (tự động lọc đúng máy tính bảng Samsung/Tab, không tác động tới điện thoại khác đang cắm cùng lúc):

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\deploy\deploy-android.ps1 -LaunchApp
```

---

## 5. Cách kiểm tra kết nối USB hai chiều (Task 01 PoC)

1. Mở **WiredScreen Host** trên Windows.
2. Kiểm tra mục **Thông tin GPU**, **H.264 Encoder khả dụng** và chọn đúng máy tính bảng trong danh sách **Thiết bị USB**.
3. Chọn profile (`TAB_A9_TARGET` hoặc `AUTO_NATIVE`) rồi bấm **Kết nối (Connect)**.
   - Ứng dụng sẽ mở máy chủ TCP chỉ trên `127.0.0.1:38451` và gắn `adb -s <serial> reverse tcp:38451 tcp:38451` cho riêng thiết bị đã chọn.
4. Mở ứng dụng **WiredScreen** trên máy tính bảng Android (hoặc bấm **Kiểm tra lại kết nối**).
5. Hai bên tự động thực hiện **Handshake xác thực HMAC**, đồng bộ thông tin thiết bị & năng lực `MediaCodec H.264` và chuyển sang trạng thái **Đã kết nối hai chiều (Connected)**.
6. Bấm **Kiểm tra Ping** hoặc **Chẩn đoán & Đo USB (Diagnostics)** trên Windows để đo RTT, tốc độ truyền hai chiều và kiểm chứng toàn vẹn dữ liệu CRC-32.

---

## 6. Cách tiếp tục dự án trên máy tính khác (ví dụ PC ở nhà)

Dự án được thiết kế **không chứa bất kỳ đường dẫn tuyệt đối hay cấu hình gắn cứng theo máy nào**:

1. Sao chép hoặc `git clone` repository sang máy tính mới.
2. Cài đặt **.NET 8.0 LTS SDK**, **JDK 17** và **Android SDK (API 34 + Platform-Tools)** nếu máy mới chưa có.
3. Chạy `.\scripts\setup\check-environment.ps1` để xác nhận công cụ.
   - Không cần sửa thủ công `local.properties`: script `build-android.ps1` tự động sinh `android/local.properties` cục bộ dựa trên `ANDROID_HOME` hoặc `%LOCALAPPDATA%\Android\Sdk` của máy mới.
   - Trên PC ở nhà dùng **NVIDIA RTX 4060**, module `WindowsHardwareEncoderProbe` sẽ tự động phát hiện GPU NVIDIA qua DXGI và kiểm thử encoder phần cứng tương ứng mà không cần đổi mã nguồn.
4. Nếu sử dụng AI Agent để làm tiếp Task 02+, yêu cầu Agent đọc `AGENTS.md` và `docs/PROGRESS.md` trước khi bắt đầu.
