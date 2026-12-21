# Task 14E.1 · WiredScreen 1.1.0-alpha.7

## Windows và driver

Đã kiểm tra PC nhà Windows 11, RTX 4060 và Tab S9 FE (SM-X510). MttVDD đang dùng version INF `11.30.4.434`, provider MikeTheTech. PnPUtil nhận SignPath Foundation. WMI trả `IsSigned=False`; đây là một thuộc tính khác với phép xác minh catalog trực tiếp. WiredScreen xác minh Authenticode của catalog, membership SHA-256 của INF và DLL, SHA-256 khớp giữa INF đang công bố và INF trong Driver Store. SHA-256 của ba file Driver Store được ghi cùng snapshot cục bộ. Nguồn archive upstream chưa xác minh được và không dùng kết quả này để phê duyệt cài một gói mới.

| Lần kiểm tra | Mode theo kích thước |
| --- | --- |
| Trước | 800 × 600, 1206 × 720, 1366 × 768, 1920 × 1080, 2560 × 1440, 3840 × 2160 |
| Sau | Sáu mode cũ, thêm 1340 × 800, 1920 × 1200, 2304 × 1440 và 2560 × 1600, đều có 60 Hz |

**LIVE PASS** — Bấm **Thiết lập ngay** trong WiredScreen, kiểm tra danh sách mode và chấp nhận UAC trên PC. XML nguyên byte đã được sao lưu và kiểm tra SHA-256 trước khi ghi atomic. PnPUtil thực hiện restart đúng instance, PnP trở lại Code 0. Host xác minh binding, DXGI, SDC_VALIDATE strict cho cả bốn mode mới và topology vật lý khớp snapshot. Sau đó target trở về trạng thái tắt như ban đầu, dropdown giữ các mode vừa xác minh. Mi vẫn là Primary. UGREEN và LG giữ kích thước, vị trí, tần số, xoay và DPI theo snapshot. Alpha 7 không ghi cấu hình scale. Windows báo scale của riêng target ảo là 100% ở 1920 × 1200 và 125% ở 2304 × 1440.

XML gốc SHA-256 `20A94A8D02738D0E70581B4BEC1D263D9B85F5EBBA7AD9BF868214893B185185`. XML đã áp dụng SHA-256 `FB4863767875F84DBB7EA48B6AE60BF080F8C9BDEC2B1D8A1F6D0371FDD1A051`. Backup, fingerprint package và snapshot nằm trong thư mục dữ liệu experimental cục bộ. Khôi phục từ **Cài đặt → Màn hình → Tùy chọn nâng cao → Khôi phục cấu hình driver** yêu cầu snapshot có driver, target và SHA-256 XML hiện tại khớp. Hộp thoại và UAC xuất hiện trước khi ghi. Trên máy khác, thao tác tự động hỗ trợ đúng driver đã có, một target MttVDD độc lập và XML ở đường dẫn chuẩn mà tài khoản có quyền ghi. Cài driver trên máy sạch vẫn là việc riêng.

## Trình chiếu và hiệu năng

Tab S9 FE dùng client đã cài `1.0.0-rc1` (versionCode 12). Cả hai lượt đã xác thực USB, đổi độ phân giải Windows thực tế, capture DXGI ở đúng kích thước, mã hóa NVIDIA H.264 phần cứng và có tín hiệu Android đã render frame. Không cần cập nhật Android để trình chiếu với hai mode này. Đã thử nút **Đề xuất lại cấu hình**. Client đang cài không gửi danh sách cặp kích thước/FPS của giao thức mới, nên app báo thiếu dữ liệu. Chưa có cấu hình ký Release cùng chứng chỉ trên PC. Hai lượt chọn trực tiếp từ danh sách mode Windows.

| Mode | Probe encoder synthetic trung bình | Tín hiệu khung đầu tiên từ Android |
| --- | --- | --- |
| 1920 × 1200 @ 60 Hz | 2,39 ms/khung | 442,7 ms |
| 2304 × 1440 @ 60 Hz | 2,66 ms/khung | 537,8 ms |

Probe synthetic xác minh encoder và kích thước, không đo FPS trình chiếu ổn định. First-frame ACK là số đo khởi động từ log pipeline, không phải độ trễ hiển thị liên tục. Chưa chạy benchmark nguồn chuyển động ổn định.

## Ma trận nghiệm thu

| ID | Kết quả |
| --- | --- |
| T01–T04 | LIVE PASS · Windows công bố cả bốn mode, strict CCD trả 0 |
| T05 | LIVE PASS · Bốn mode hiện trong dropdown WiredScreen |
| T06–T08 | LIVE PASS · DXGI, NVIDIA H.264 và Android first-frame ACK ở hai mode |
| T09 | LIVE PASS · Bản cuối mở lại, One-click lấy đúng 2304 × 1440 trước khi phát |
| T10 | LIVE PASS + AUTOMATED PASS · Chạy nút thiết lập lại giữ nguyên SHA-256 và không hiện UAC hay restart |
| T11 | NOT TESTED · Direct Touch và căn con trỏ |
| T12 | LIVE PASS · Năm lượt Start/Stop qua các bản Alpha 7 trong đợt kiểm tra. Hai lượt cuối trên đúng bản bàn giao |
| T13–T14 | LIVE PASS · UGREEN, Mi và LG giữ topology vật lý trong giao dịch |
| T15 | LIVE PASS · Nút Thiết lập ngay ghi XML và reload thành công |
| T16 | LIVE PASS một phần · Lỗi khởi động helper lần đầu không ghi XML, đã sửa và thử lại. Chưa thử bấm No trên UAC |
| T17 | AUTOMATED PASS · Chèn lỗi strict CCD trong môi trường cô lập, XML gốc được phục hồi và yêu cầu restart lần hai |
| T18 | LIVE PASS một phần · Probe RTX 4060 ở hai mode. Chưa đo FPS ổn định có tải chuyển động |

Windows Release 0 cảnh báo, 0 lỗi. Toàn bộ 152/152 test đạt, 0 skip trên bản bàn giao. Android clean assembleDebug thành công, Debug và Release mỗi cấu hình 6/6 unit test đạt. Bản đang mở dùng mã nguồn `7898983`. Task 14E vẫn còn các hạng mục nghiệm thu và client Android mới.
