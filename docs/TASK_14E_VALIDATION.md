# Task 14E · WiredScreen 1.1.0-alpha.6

## Kiểm tra PC nhà

- **LIVE PASS** — Windows 11, Core i5-12400F, RTX 4060, driver NVIDIA 32.0.16.1088. Bộ kiểm tra synthetic đã lưu của máy ghi nhận NVIDIA H.264 Encoder MFT mã hóa được khung mục tiêu 1340 × 800. **NOT TESTED** — benchmark trình chiếu Alpha 6, FPS, độ trễ và tải hệ thống thực tế.
- **LIVE PASS** — PnP nhận `Root\MttVDD`, INF hiện tại `oem68.inf`, version `11.30.4.434`, provider MikeTheTech, Code 0. Target VDD by MTT đang active tại 1920 × 1080 @ 60 Hz. Code 22 trước đây là trạng thái thiết bị bị tắt. Lần kiểm tra hiện tại không tái hiện mã này.
- PnPUtil báo SignPath Foundation và catalog cục bộ có Authenticode `Valid`. WMI báo `IsSigned=False`. Chưa xác minh catalog membership của từng file hoặc đối chiếu checksum gói phân phối nên kết quả không dùng để duyệt cài đặt.
- XML cục bộ khai báo một màn hình. CCD công bố sáu kích thước gồm 800 × 600, 1206 × 720, 1366 × 768, 1920 × 1080, 2560 × 1440 và 3840 × 2160. Cả 1920 × 1200 và 1340 × 800 đều vắng trong XML và mode của target MttVDD. UGREEN là target khác và đang chạy 1920 × 1200 @ 60 Hz. Màn hình Mi là Primary, LG và UGREEN là các màn hình vật lý còn lại.
- **LIVE PASS** — Không thấy tiến trình TwinDesk khi kiểm tra và CCD vẫn thấy target. Alpha 5 đã có kết quả trình chiếu độc lập TwinDesk ở Task 14B. **NOT TESTED** — phiên trình chiếu Alpha 6 khi TwinDesk đã thoát. **BLOCKED** — cài driver độc lập trên máy sạch.
- **LIVE PASS** — ADB thấy Galaxy Tab S9 FE (SM-X510), 2304 × 1440, 280 dpi, Android công bố 30/60/90 Hz. **BLOCKED** — Tab A9 không có trên USB. APK Debug Alpha 6 bị Android từ chối cập nhật vì khác chữ ký. Giữ bản đã cài và dữ liệu của thiết bị.

## Cài đặt và phục hồi driver

Gói 25.7.23 chưa qua phê duyệt phân phối hoặc cài đặt theo chính sách repo. Alpha 6 kiểm tra trạng thái driver có sẵn và các mode Windows công bố. Hộp thoại nâng quyền, cài đặt, kích hoạt PnP, ghi XML, reload và khôi phục tự động đều chưa có.

Với driver đã cài và target tương thích, luồng dự kiến trong app gồm ba thao tác. Chọn phương thức và liên kết nguồn, kết nối tablet qua USB, rồi chọn đề xuất và bấm **Áp dụng và trình chiếu**. Máy sạch chưa có luồng cài độc lập hoàn chỉnh. Mirror và Dummy Plug dùng các đường cấu hình hiện có.

Khi gặp lỗi hiển thị, dừng phiên để WiredScreen chạy chính sách khôi phục phiên hiện có. Dùng chức năng khôi phục topology đã lưu theo [hướng dẫn phục hồi](VIRTUAL_DISPLAY_SETUP.md) nếu cần. Khôi phục XML thuộc giao dịch riêng và cần bản sao nguyên byte đã đối chiếu hash, đúng phiên bản và đúng thiết bị hiện tại. Xem các bước xác minh PnP, CCD, binding và topology trong [báo cáo Alpha 5](VIRTUAL_DISPLAY_ALPHA5_TESTS.md). Dữ liệu của máy cũ chỉ dùng để tham khảo.

## Thiết lập tablet

- Android gửi kích thước mode vật lý lớn nhất, kích thước logic, danh sách tần số quét và các bộ kích thước/FPS đã kiểm tra cùng một bộ giải mã H.264 phần cứng. Các trường mới là tùy chọn để Host đọc được thông điệp Android cũ.
- **Settings → Hình ảnh** cho xem đề xuất và xác nhận khôi phục Cân bằng riêng. Khi đủ dữ liệu và cửa sổ đang có focus, ứng dụng có thể chuyển đến trang này sau xác thực lần đầu. Trong khay hệ thống chưa có thông báo riêng. Chọn áp dụng sẽ ghi nhớ profile. Lựa chọn chỉ dùng một phiên, giao diện DPI 100–200% và tương thích Light/Dark chưa được nghiệm thu.
- Profile lưu cấu hình hình ảnh, FPS, bitrate, adaptive FPS, cấu hình điều khiển và phương thức hiển thị theo khóa tablet. Việc khôi phục dựa vào dữ liệu lưu cục bộ. Kiểm thử reconnect, hai tablet và migration còn mở. Chưa ưu tiên benchmark đã đo trong bộ chọn preset.
- **AUTOMATED PASS** — mô hình 1340 × 800 @ 60 Hz cho Cân bằng 60 FPS và Tiết kiệm 30 FPS nếu cả hai bộ tham số được báo hỗ trợ. Sắc nét trùng được gộp. Tablet mô phỏng 2400 × 1500 cho Cân bằng 1920 × 1200 tối đa 60 FPS, Sắc nét 2400 × 1500 tối đa 30 FPS, Tiết kiệm 1200 × 750 tối đa 30 FPS. Đây là kết quả kiểm thử chức năng, chưa phải số FPS đo được.

## Ma trận T01–T30

Windows Release build 0 lỗi, 148/148 unit test đạt và 0 skip. Android clean assembleDebug thành công. Debug và Release mỗi cấu hình đạt 6/6 unit test, 0 skip.

| ID | Trạng thái | Bằng chứng hoặc blocker |
| --- | --- | --- |
| T01 | AUTOMATED PASS | Mô phỏng thiếu driver |
| T02 | AUTOMATED PASS | Mô phỏng PnP Code 22 |
| T03 | BLOCKED | Chưa có thao tác quản trị được phê duyệt |
| T04 | LIVE PASS | CCD nhận lại target driver đã cài. Streaming chưa thử |
| T05 | BLOCKED | Chưa có gói cài đã phê duyệt |
| T06 | LIVE PASS + AUTOMATED PASS | Đối chiếu XML, CCD và kiểm thử phân loại thiếu mode |
| T07 | BLOCKED | Giao dịch ghi XML và reload chưa có |
| T08 | NOT TESTED | Chưa có giao dịch thêm mode |
| T09 | BLOCKED | Chưa có giao dịch reload để thử lỗi |
| T10 | BLOCKED | Tab A9 không cắm |
| T11 | AUTOMATED PASS | Giới hạn mô phỏng 1340 × 800 |
| T12 | AUTOMATED PASS một phần | Tablet vô danh qua DTO mô phỏng, chưa thử USB |
| T13 | AUTOMATED PASS | Lọc theo cặp kích thước/FPS và nguồn |
| T14 | AUTOMATED PASS | Gộp preset trùng |
| T15 | NOT TESTED | Chưa nghiệm thu quay lại thiết bị đã lưu |
| T16 | NOT TESTED | Chưa rút/cắm cáp |
| T17 | NOT TESTED | Chưa thử mở lại cùng profile đã áp dụng |
| T18 | BLOCKED | Chỉ có một tablet kết nối |
| T19 | NOT TESTED | Chưa thử chỉnh tay qua lần kết nối lại |
| T20 | NOT TESTED | CCD thấy UGREEN. Chưa thử trình chiếu |
| T21 | NOT TESTED | Chưa thử Mirror |
| T22 | NOT TESTED | Chưa thử Direct Touch tâm và bốn góc hoặc căn con trỏ |
| T23 | NOT TESTED | Chưa thử năm chu kỳ Start/Stop |
| T24 | NOT TESTED | Không thực hiện giao dịch topology trong đợt audit |
| T25 | BLOCKED | Chưa có workflow cài driver để thử hủy |
| T26 | NOT TESTED | Bộ chọn preset xử lý cục bộ. Chưa chạy thử offline đầu cuối |
| T27 | NOT TESTED | Chưa nghiệm thu trên khay hệ thống |
| T28 | NOT TESTED | Chưa thử với bản sao settings cũ |
| T29 | BLOCKED | Chưa có installer |
| T30 | NOT TESTED | Chưa chạy One-click từ profile Alpha 6 đã thiết lập |

Còn cần tablet A9 thật, APK cập nhật cùng chữ ký hoặc chấp thuận riêng cho việc thay thế bản Android, và quyết định về gói driver trước khi mở luồng cài đặt hoặc cập nhật XML. Task 14E chưa nghiệm thu.

