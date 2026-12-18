# Báo cáo Kiểm tra Môi trường Thực tế (ENVIRONMENT_REPORT)

**Ngày kiểm tra**: `2026-12-18`  
**Môi trường được kiểm tra**: **Environment A — Máy phát triển / Văn phòng (Office)**

---

## 1. Thông tin Hệ thống Windows (System Information)

| Hạng mục | Kết quả kiểm tra thực tế |
|---|---|
| **Windows Edition & Version** | Microsoft Windows 11 Pro 64-bit (`10.0.26300`, Build `26300`) |
| **Kiến trúc hệ thống** | `x64` (64-bit), quyền phiên làm việc chuẩn (Non-Admin: `IsAdmin = False`) |
| **CPU** | AMD Ryzen 7 5700G with Radeon Graphics (`8 nhân / 16 luồng`, xung cơ bản ~3.80 GHz) |
| **Bộ nhớ RAM** | Tổng vật lý `32 GB` (`31.39 GB` khả dụng hệ thống, trống `~11.85 GB` tại thời điểm kiểm tra) |
| **GPU** | `AMD Radeon(TM) Graphics` (Chip ID `0x1638`, WDDM `3.1`, Driver `31.0.21927.6001`) |
| **DirectX & Feature Levels** | **DirectX 12** — Feature Levels: `12_1, 12_0, 11_1, 11_0, 10_1, 10_0, 9_3, 9_2, 9_1` |
| **Bộ nhớ GPU** | Dedicated VRAM: `495 MB` | Shared System Memory: `16,073 MB` | Tổng: `16,569 MB` |
| **Danh sách màn hình hiện tại** | 1. `\\.\DISPLAY1` (ASUS PA248QV, HDMI): `1920 x 1200 @ 60 Hz`, DPI `96 (100%)`<br>2. `\\.\DISPLAY2` (ASUS PA247CV, DVI, Primary): `1920 x 1080 @ 60 Hz`, DPI `96 (100%)` |

---

## 2. Phân loại Công cụ Phát triển (Development Tools Audit)

| Công cụ | Trạng thái | Phiên bản / Ghi chú thực tế | Phân loại giai đoạn |
|---|---|---|---|
| **Git** | `AVAILABLE` | `git version 2.56.1.windows.1` | `REQUIRED NOW` |
| **PowerShell** | `AVAILABLE` | Windows PowerShell `5.1.26100.10248` | `REQUIRED NOW` |
| **.NET 8.0 LTS SDK** | `AVAILABLE` *(Đã cài user-scope)* | `8.0.428` (Runtime & WPF Desktop `8.0.34`, cài portable cấp user không cần Admin) | `REQUIRED NOW` |
| **JDK 17** | `AVAILABLE` | OpenJDK Temurin `17.0.21.1+2` (64-bit) — `JAVA_HOME` đã cấu hình sẵn | `REQUIRED NOW` |
| **Android SDK** | `AVAILABLE` | Có sẵn Platforms `android-34`, `android-36`; Build-Tools `34.0.0`, `35.0.0`, `36.0.0` | `REQUIRED NOW` |
| **ADB (Platform-Tools)** | `AVAILABLE` | `1.0.41` (Version `37.0.3-16887417`) có sẵn trong `PATH` và trong Android SDK | `REQUIRED NOW` |
| **Gradle Wrapper** | `AVAILABLE` | `Gradle 8.9` (khởi tạo từ bản phân phối chính thức đã cache sẵn trên máy, kèm Kotlin `2.0.21` qua AGP `8.7.3`) | `REQUIRED NOW` |
| **Biến `ANDROID_HOME`** | `OPTIONAL` *(Tự xử lý)* | Chưa đặt sẵn ở cấp hệ thống, nhưng các script và `AdbClient` đã tự động dò vị trí SDK chuẩn và tự sinh `local.properties` | `OPTIONAL` |
| **Visual Studio C++ / `cl.exe` / CMake / Ninja** | `MISSING` | Chưa cài bộ C++ Desktop Workload trên máy này; **không chặn Task 01** vì `.NET 8` gọi thẳng COM Interop tới DXGI & Media Foundation | `OPTIONAL` / `REQUIRED LATER` *(chỉ khi cần viết module C++ native riêng)* |
| **FFmpeg CLI** | `MISSING` | Không có sẵn; không cần thiết vì đã viết công cụ kiểm thử trực tiếp Media Foundation MFT bằng C# | `OPTIONAL` |
| **Quyền cài Driver hệ thống** | `BLOCKED` *(Trên máy công ty)* | Phiên làm việc chuẩn `IsAdmin = False` và tuân thủ quy định không cài driver trên máy công ty | `REQUIRED LATER` *(Chỉ cần trên PC cá nhân ở nhà ở Task 02, hoặc dùng màn hình phụ sẵn có tại văn phòng)* |

### Hướng dẫn cài đặt từ nguồn chính thức khi chuyển sang máy mới (nếu thiếu):
- **.NET 8 LTS SDK**: Tải bộ cài chính thức từ `https://dotnet.microsoft.com/download/dotnet/8.0` hoặc dùng script chính thức `dotnet-install.ps1 -Channel 8.0`.
- **JDK 17**: Eclipse Adoptium Temurin 17 (`https://adoptium.net/`) hoặc JBR đi kèm Android Studio.
- **Android SDK & Platform-Tools**: Cài qua Android Studio hoặc Android Command-line Tools chính thức từ `https://developer.android.com/studio`.

---

## 3. Kết quả Kiểm tra Thiết bị Android Thực tế qua USB

Thiết bị phát triển đang kết nối trực tiếp qua cáp USB và đã được cấp quyền ADB (`device`):

| Thông số | Giá trị truy vấn thực tế từ thiết bị |
|---|---|
| **Thiết bị & Mã Model** | **Samsung Galaxy Tab S9 FE** (`samsung SM-X510`, codename `gts9fewifi`) |
| **SoC & Kiến trúc ABI** | Samsung Exynos 1380 (`s5e8835` / `erd8835`), `arm64-v8a` (`arm64-v8a, armeabi-v7a, armeabi`) |
| **Phiên bản Android** | **Android 16** (`API Level 36`) |
| **Bộ nhớ RAM** | Tổng `5,841,452 kB` (~5.7 GB / bản 6 GB RAM), trống khả dụng `~1.68 GB` |
| **Độ phân giải & Mật độ** | Vật lý & Logic: `2304 x 1440` (Landscape) / `1440 x 2304` (Portrait), mật độ `280 dpi` (`~249 ppi`) |
| **Tần số quét hỗ trợ** | `90.0 Hz` (mặc định), hỗ trợ chuyển đổi `90.0 Hz / 60.0 Hz / 30.0 Hz` |
| **Pin & Cấp nguồn USB** | Mức pin `55–56%`, `usb: true` (đang nhận nguồn qua cổng USB PC), nhiệt độ mát **`25.5 °C`** |
| **Chế độ USB & AOAP** | `sys.usb.state = ptp,adb` | Công bố đầy đủ `android.hardware.usb.accessory` & `android.hardware.usb.host` |
| **Hardware H.264 Decoder** | **`c2.exynos.h264.decoder`** (`hw-accelerated: 1, software-only: 0`), hỗ trợ `LowLatency = True`, hỗ trợ đầy đủ `1340 x 800` ở `30 FPS` & `60 FPS` (trần codec lên tới `8192x8192`) |

---

## 4. Tổng kết Giới hạn & Blocker Hiện tại

- **Không có Blocker nào đối với Task 01**: Cả Windows Host, Hardware Encoder Smoke Test, Android APK và giao tiếp USB hai chiều trên Samsung Galaxy Tab S9 FE đều hoạt động và vượt qua kiểm thử thực tế.
- **Lưu ý cho Task 02 trên máy công ty**: Máy văn phòng chạy quyền non-admin và không được phép cài driver hệ thống, nhưng máy văn phòng lại đang có sẵn **2 màn hình vật lý** (`1920x1200` + `1920x1080`). Do đó ở Task 02–04 có thể test toàn bộ pipeline Capture + Streaming trên màn hình phụ có sẵn tại văn phòng, còn Virtual Display Driver ký số sẽ được triển khai trên máy tính cá nhân ở nhà (Environment B).
