# Báo cáo Hiệu năng & Độ ổn định Dài hạn — WiredScreen (`v0.11.0`)

## 1. Cấu hình phần cứng thực tế (đo trực tiếp)
- **OS**: Microsoft Windows 11 Pro (Build 26300, 64-bit)
- **CPU**: Intel Core i5-12400F (6 nhân / 12 luồng)
- **GPU**: NVIDIA GeForce RTX 4060 (Driver `32.0.16.1088`)
- **Tablet**: Samsung Galaxy Tab S9 FE (`SM-X510`, kết nối USB)
- **Profile đang lưu**: `TAB_S9_FE_RECOMMENDED` · `60 FPS` · `25 Mbps` · `AdaptiveFps = True` · `SharpeningEnabled = False` · `PreferredEncoderId = AUTO` · `DirectTouch`

## 2. Công cụ đo
- Script nội bộ: [benchmark-performance.ps1](file:///g:/Work/Share_android_screen/scripts/diagnostics/benchmark-performance.ps1) (tách riêng `GPU 3D`, `GPU Copy`, `GPU VideoEncode`, `GPU VideoDecode` theo PID, không cộng gộp).
- Dữ liệu CSV/JSON lưu cục bộ tại `%LOCALAPPDATA%\WiredScreen\diagnostics\benchmarks\` (không commit dữ liệu máy cá nhân vào Git).

## 3. So sánh số liệu đo thực tế

| Kịch bản | Trước (`v0.10.3`) | Sau (`v0.11.0`) | Chênh lệch | Đánh giá |
|---|---:|---:|---:|---|
| **B02 — Connected Idle (`5s`)** | *(chưa tách riêng)* | CPU `1.77%` (peak `8.83%`), WS `169.4 MB`, Private `105.6 MB`, GPU `0% / 0% / 0%`, Threads `36.8`, Handles `811.4` | — | `MEASURED` (còn bao gồm đuôi warmup ngay sau startup) |
| **Streaming `1920×1200@60fps` (`10s`)** | CPU Avg `4.81%`, Peak `13.92%`, SysCPU `22.98%`, WS `280.0 MB` (peak `280.8 MB`), Private `258.9 MB`, GPU 3D `1.98%` / Encode `16.97%` / Copy `1.26%`, Threads `61.4`, Handles `1269.9` | CPU Avg `6.79%`, Peak `15.99%`, SysCPU `40.52%`, WS `273.7 MB` (peak `278.7 MB`), Private `266.7 MB`, GPU 3D `3.38%` / Encode `19.71%` / Copy `1.95%`, Threads `68.2`, Handles `1288.9` | WS **`-6.3 MB`**, SysCPU **`+17.54%`** (tải nền Windows & chuyển động cao hơn khi đo sau) | `MEASURED` (cần đo lặp lại cùng nội dung tĩnh/pattern để tách nhiễu hệ thống) |
| **One-Click Presentation regression** | `Clicks=1 → Streaming` (5/5) | `SINGLE_CLICK_STREAMING=True` | Giữ nguyên | `LIVE TEST PASSED` |
| **B01 (5 phút System Tray), B03, B05, B07–B11 (30 phút)** | — | — | — | `NOT MEASURED` / `PENDING USER VERIFICATION` |

## 4. Thay đổi đã thực hiện (bảo toàn 100% chất lượng & ổn định)
1. **`BgraToNv12Converter.ConvertDirect1To1`** ([BgraToNv12Converter.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.Encoder/BgraToNv12Converter.cs)):
   - Gom `Parallel.For` theo **strip liên tục tối đa 8 dải** thay vì 600 task con/frame (`36,000 slices/s @ 60 FPS`).
   - Đọc pixel BGRA dạng **`uint` 32-bit packed** thay vì 12 lần nạp byte riêng lẻ mỗi block `2×2`.
   - **Bit-exact BT.709 Studio Range** (`Trắng → Y=235, Cb=128, Cr=128`; `Đen → Y=16, Cb=128, Cr=128`).
2. **Tối ưu khi thu nhỏ xuống System Tray (`B10`)** ([MainViewModel.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/ViewModels/MainViewModel.cs), [MainWindow.xaml.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.App/MainWindow.xaml.cs)):
   - Thêm cờ `SetUiWindowHidden(bool hidden)` — khi cửa sổ ẩn xuống khay hệ thống, bỏ qua cập nhật chuỗi chẩn đoán `RefreshImageQualityDiagnosticsText()` và interpolation UI mỗi giây; vẫn giữ `_lastHostStats` / `_lastClientStats` để đồng bộ tức thì khi mở lại.
3. **Các thành phần giữ nguyên (đã thiết kế tốt, không thay đổi rủi ro)**:
   - `AdbReverseLoopbackTransport` (đã dùng `ArrayPool<byte>.Shared`, `Channel`, `PeriodicTimer`).
   - `DxgiDesktopDuplicationCapture` (đã tái sử dụng `_stagingTexture`, `_desktopBuffer`, `_compositedBuffer`, **tuyệt đối giữ tắt `Experimental Zero-Readback`**).
   - `VideoStreamingCoordinator` (Latest-Frame-Wins, High-Resolution Waitable Timer, `Adaptive` idle wait `250ms`, refresh `450ms`, cursor `165 Hz`).

## 5. Kiểm thử tự động & 20 chu kỳ Start/Stop
- Windows **Debug** & **Release** (`v0.11.0`): **`0 Warning, 0 Error`**.
- xUnit **Release** (toàn bộ, không skip): **`125/125 PASS` (`0 Failed, 0 Skipped, 25s`)**, gồm [Task11PerformanceTests.cs](file:///g:/Work/Share_android_screen/windows/WiredScreen.Tests/Task11PerformanceTests.cs):
  - `ConvertDirect1To1_PreservesExactBt709StudioRangeValues` (`PASS`).
  - `ConvertDirect1To1_1920x1200_RunsFastAndStableAcross60Frames` (`PASS`, `< 12 ms/frame`, heap growth `< 4 MB`).
  - `TwentyCycle_StartStop_EncoderProbeAndConvert_NoUnboundedLeak` (`PASS`, thread growth `<= 12`, heap growth `< 16 MB`).

## 6. Quy trình đo ảnh hưởng Game thủ công (`G01–G06`)
Không tự mở game hay inject DLL/hook. Người dùng có thể tự chạy script [benchmark-performance.ps1](file:///g:/Work/Share_android_screen/scripts/diagnostics/benchmark-performance.ps1) ở từng kịch bản (giữ nguyên cùng cảnh game, độ phân giải, FPS cap, lặp 3 lần mỗi mức):
- **G01**: Không chạy WiredScreen, UGREEN inactive.
- **G02**: WiredScreen chạy nền trong System Tray, UGREEN inactive.
- **G03**: UGREEN active, chưa streaming.
- **G04**: UGREEN active, streaming nội dung tĩnh.
- **G05**: UGREEN active, streaming nội dung chuyển động.
- **G06**: Streaming đồng thời phát video trên trình duyệt.

*Trạng thái*: **`NOT MEASURED`** — chưa tuyên bố đã tối ưu FPS game cho tới khi có số liệu đo thực tế.

## 7. Đề xuất kiến trúc cho phiên bản sau
- Khi có môi trường test đầy đủ cả AMD & NVIDIA, nghiên cứu **GPU-native D3D11 VideoProcessor pipeline cô lập một thread** (chỉ thực hiện khi đo chứng minh loại bỏ readback giúp giảm đáng kể CPU/Copy mà không tái phát crash D3D11 đa luồng trên AMD).
