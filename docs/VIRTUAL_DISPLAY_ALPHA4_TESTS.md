# Task 14D.1 — Alpha.4, Auto mode và thử nghiệm XML

Checkpoint cục bộ checkpoint/task14d1-alpha3. Không thay driver, không thay RC2, TwinDesk hoặc Android.

## XML và rollback

- XML đang dùng tại C:\VirtualDisplayDriver\vdd_settings.xml. SHA-256 bản gốc: 226ECB57F4D423AF7BFB8B37AC963882DEA221213C0169178C37B40104C50E23.
- Backup nguyên byte vdd_settings.original.xml, before.topology.json và XML dự thảo vdd_settings.candidate.xml trong thư mục %LOCALAPPDATA%\WiredScreen-Experimental\driver-backups\task14d1-20261221-164930. XML dự thảo SHA-256 68207F9E34508D73ABA774CA12DD8362364BE29C44E7BC1A1F362EE5E594F824.
- Gói cài 25.7.23, INF 11.30.4.434. DLL MttVDD đã cài có Authenticode Valid. Schema vdd_settings/resolutions/resolution có width, height và refresh_rate. Dự thảo chỉ chèn bốn mục 2304×1440, 1340×800, 1920×1200 và 2560×1600 với refresh_rate 60. Các thiết lập khác, gồm count=1, giữ nguyên.
- Driver ghép các g_refresh_rate toàn cục vào từng độ phân giải. Windows có thể công bố các refresh rate toàn cục cho mode mới. Alpha.4 dùng 60 Hz trong phép đo này.
- **BLOCKED:** phiên chạy không nâng quyền. Upstream ghi nhận reload qua công cụ của hãng, nhưng máy này chỉ xác minh được driver đã cài và chưa có đường reload đã được phê duyệt có thể dùng để áp dụng lẫn rollback. Không gọi named pipe của MttVDD hoặc task của TwinDesk. Không ghi XML vào đường dẫn đang dùng.
- Quy trình khi có đường reload phù hợp: đóng Host, xác nhận không có ứng dụng dùng các output của adapter, so khớp hash gốc với backup, áp dụng dự thảo, reload đúng MttVDD một lần, rồi đối chiếu PnP, mode, binding và topology vật lý trước khi strict validate mode mới. Nếu kiểm tra thất bại, chép backup nguyên byte trở lại, reload bằng cùng cơ chế và đối chiếu lại topology đã sao lưu. Nếu topology vật lý đã đổi từ bên ngoài, tránh ép một snapshot cũ lên toàn desktop.
- TwinDesk bản cài đọc/ghi cùng XML. _writeCount có thể sửa số monitor và addMode có thể chỉnh danh sách resolution. Không có căn cứ kết luận mở ứng dụng sẽ luôn ghi đè. Cần kiểm tra lại hash sau khi TwinDesk thay cấu hình màn hình.

## Auto mode

Ưu tiên chính xác kích thước yêu cầu, sau đó mode cùng tỷ lệ nếu giữ ít nhất xấp xỉ 90% số điểm ảnh của mode tương thích tốt nhất trong giới hạn tablet. Nếu mode cùng tỷ lệ nhỏ hơn đáng kể, chọn mode tương thích chi tiết hơn và giữ tỷ lệ nội dung trong pipeline hình ảnh. Lọc theo giới hạn decoder đã khai báo và mức trần của planner encoder. Chọn tay chỉ xét kích thước người dùng yêu cầu trong các mode Windows công bố. Khi Windows từ chối strict validation, giữ mode đang chạy.

AUTOMATED PASS: 4 ca mới kiểm tra native, ưu tiên 1920×1200, giữ 1920×1080 thay cho 1152×720, giới hạn decoder và lựa chọn tay. Windows Release 137/137. Mã Android không thay đổi.

## Live và giới hạn

Windows vẫn công bố 800×600, 1152×720, 1366×768, 1920×1080, 2560×1440 và 3840×2160 ở 60 Hz. 1920×1200 và 2304×1440 chưa được công bố; so sánh ba độ phân giải và nghiệm thu native 1:1 đang BLOCKED.

- LIVE PASS: one-click từ inactive, CCD 1920×1080 @ 60 Hz, DXGI 1920×1080, log encoder 1920×1080, Android báo đã hiển thị. Hai đường vật lý được đối chiếu trước và trong phép thử.
- LIVE PASS: 5/5 chu kỳ UI Start/Stop; Android báo hiển thị ở mỗi lượt, Stop trả target về inactive, hai đường vật lý giữ nguyên.
- NOT TESTED: touch tâm/bốn góc, cursor alignment, USB grace/reconnect, UGREEN vật lý và Mirror live trong lượt này.

### Benchmark một mode khả dụng

1920×1080 @ 60 Hz, mục tiêu video 60 FPS Adaptive, 25 Mbps, AMD H.264 và cửa sổ tổng hợp chuyển động. Sáu mẫu, 63 giây sau warmup. CPU trung bình 2,58% trên 16 luồng logic, RAM 313,8 MiB, GPU 3D 5,0%, GPU Video Codec chung 27,7%. Capture/Encode 38,9 FPS, Android Present 38,2 FPS. Trung bình các P95 mẫu của Host/Android lần lượt 38,1/43,9 ms. Trong cửa sổ đo, stale raw tăng 12 và backpressure tăng 169. Các mẫu Android báo 0 decoder drop. GPU Encode riêng, EncoderDrops và độ trễ từng giai đoạn theo cả cửa sổ đo chưa đo được.

Tham khảo [Virtual Driver Control 25.7.23](https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/tag/25.7.23), [cách MttVDD đọc cấu hình](https://github.com/VirtualDrivers/Virtual-Display-Driver/blob/d437ebc9b44a14ce6e5cc9c8b7f6beb08d6faf77/Virtual%20Display%20Driver%20%28HDR%29/MttVDD/Driver.cpp#L1523) và [PnPUtil](https://learn.microsoft.com/en-us/windows-hardware/drivers/devtest/pnputil-command-syntax).
