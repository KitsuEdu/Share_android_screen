# Task 14D.2 — WiredScreen 1.1.0-alpha.5

## Cấu hình MttVDD và khả năng phục hồi

- **LIVE PASS** — kiểm tra driver đang dùng qua Hardware ID Root\MttVDD, instance ROOT\DISPLAY\0000 và INF 11.30.4.434. Đã dừng Host thử nghiệm và xác nhận TwinDesk đã thoát, target inactive và chỉ có một target virtual trên adapter trước khi ghi XML.
- XML gốc SHA-256: 226ECB57F4D423AF7BFB8B37AC963882DEA221213C0169178C37B40104C50E23.
- XML đã áp dụng SHA-256: 68207F9E34508D73ABA774CA12DD8362364BE29C44E7BC1A1F362EE5E594F824. Candidate thêm bốn phần tử resolution dưới resolutions, mỗi phần tử có refresh_rate = 60, với width × height lần lượt 2304 × 1440, 1340 × 800, 1920 × 1200 và 2560 × 1600. Diff không đổi mục cũ hay số lượng màn hình.
- **LIVE PASS** — PowerShell nâng quyền riêng cho giao dịch XML và PnP. Công cụ [PnPUtil của Windows](https://learn.microsoft.com/en-us/windows-hardware/drivers/devtest/pnputil-command-syntax) báo restart thành công sau lệnh theo đúng instance. Windows công bố cả bốn mode mới ở 60 Hz, PnP OK, binding khớp và strict CCD validation trả Win32 0 cho cả bốn mode. Vòng thử tắt rồi bật bằng CCD khôi phục đầu ra DXGI. Cả hai màn hình vật lý giữ thiết bị, vị trí, kích thước, tần số, xoay và vai trò màn hình chính.
- Hồ sơ cục bộ trong %LOCALAPPDATA%\WiredScreen-Experimental\driver-backups\task14d2-20261221-170136 gồm XML gốc/candidate, snapshot topology, log PnP và trạng thái giao dịch COMMITTED. Khi cần phục hồi, dừng các phiên và di chuyển các cửa sổ khỏi target, xác minh hash backup và đúng Hardware ID/instance, phục hồi XML nguyên byte rồi chạy PnPUtil /restart-device "ROOT\DISPLAY\0000" với quyền quản trị, sau đó đối chiếu PnP, CCD, binding và topology với snapshot. Script giao dịch có nhánh tự phục hồi khi xác minh thất bại hoặc hết thời gian. Nhánh hoàn tác XML thật chưa được kích hoạt.
- **NOT TESTED** — mở lại TwinDesk để kiểm tra khả năng ghi đè XML.

## Native và phép đo

- **LIVE PASS** — 2304 × 1440 @ 60 Hz thực tế trên Windows. Log FirstValidDxgiDesktopTexture, FirstFrameAcquired và FirstFrameConverted ghi 2304 × 1440 cho nguồn, target và coded. Encoder AMDh264Encoder trả access unit H.264 và tablet Galaxy Tab S9 FE báo decoded crop và SurfaceView layout đều 2304 × 1440. Giao diện chẩn đoán hiển thị thu phóng 1:1. Bộ chuyển BGRA → NV12 dùng nhánh cùng kích thước. Tablet dùng client 1.0.0-rc1 đã cài để thực hiện phép đo. Chuyển màu sang NV12 và nén H.264 vẫn hoạt động.
- Nguồn WPF synthetic chạy chuyển động liên tục, đếm các CompositionTarget.Rendering có RenderingTime khác nhau. Sáu lượt chính dùng cùng mẫu chuyển động, target 60 FPS, 30 giây warmup và lấy mẫu khoảng mỗi 10 giây trong cửa sổ ít nhất 60 giây. Số FPS nguồn là cadence ứng dụng đo được và độc lập với FPS DXGI. Số CPU là phần trăm tổng năng lực CPU logic của tiến trình Host. RAM là working set Host. GPU là mẫu per-process từ Windows, engine Video Codec của AMD là bộ đếm chung.
- Đặt bitrate 25 Mbps trong mọi lượt. Codec báo CBR Unsupported và MeanBitRate Applied. Cột Mbps đo trung bình lượng payload H.264 được Host đưa vào hàng đợi, có thể vượt 25 Mbps. Đây là tốc độ payload phía Host, chưa có bộ đếm byte USB tuyến vật lý. Host P95 là P95 giữa các lần enqueue trong từng mẫu, Android P95 là cadence present. Báo cáo dùng mẫu P95 cao nhất trong từng lượt, không có pooled P95 hay thống kê độ trễ end-to-end. Backpressure gồm lượt phải chờ khi hàng đợi đầy và lần enqueue thất bại. Không quy đổi số đó thành số frame rơi. Encoder drops chưa có bộ đếm độc lập.

### FPS và khung hình

| Nguồn / pacing | Cửa sổ (s) | Nguồn FPS | Capture | Encode | Host enqueue | Android nhận / giải mã / present | P95 Host / Android (ms) |
| --- | ---: | ---: | ---: | ---: | ---: | --- | --- |
| 1920x1080-Adaptive | 60.7 | 59.93 | 60.1 | 60.1 | 60.1 | 59.9 / 60.2 / 60.2 | 22.3 / 24.7 |
| 1920x1080-Fixed | 60.6 | 59.98 | 60.5 | 60.5 | 60.5 | 60.1 / 59.7 / 59.8 | 20.3 / 24.6 |
| 1920x1080-LegacySource | 60.6 | 37.70 | 36.6 | 37.1 | 37.1 | 37.3 / 37.6 / 37.6 | 50.6 / 64.8 |
| 1920x1200-Adaptive | 60.6 | 59.95 | 60.5 | 60.2 | 60.2 | 60.0 / 60.2 / 59.8 | 21.7 / 29.0 |
| 1920x1200-Fixed | 60.7 | 59.91 | 60.6 | 60.6 | 60.6 | 60.3 / 60.1 / 60.1 | 21.1 / 26.4 |
| 2304x1440-Adaptive | 60.7 | 59.85 | 60.0 | 54.2 | 54.2 | 53.3 / 53.3 / 53.2 | 25.5 / 46.9 |
| 2304x1440-Fixed | 60.7 | 59.90 | 60.6 | 48.5 | 48.5 | 48.5 / 48.5 / 48.5 | 26.3 / 32.1 |

### Tài nguyên, hàng đợi và độ trễ từng giai đoạn

| Nguồn / pacing | CPU Host % | RAM Host MiB | GPU 3D / Codec % | Capture / CSC / Encode / Decode (ms) | Host Mbps | Q tối đa Host / Android | Ghi đè thô | Backpressure | Android drops |
| --- | ---: | ---: | --- | --- | ---: | --- | ---: | ---: | ---: |
| 1920x1080-Adaptive | 4.4 | 310.6 | 6.7 / 43.3 | 15.2 / 1.2 / 11.4 / 14.4 | 50.1 | 2 / 0 | 0 | 257 | 0 |
| 1920x1080-Fixed | 4.8 | 307.8 | 7.1 / 44.0 | 14.6 / 1.4 / 11.5 / 14.6 | 50.4 | 2 / 1 | 3 | 15 | 0 |
| 1920x1080-LegacySource | 2.7 | 296.5 | 4.3 / 27.4 | 14.6 / 1.2 / 11.5 / 15.2 | 30.9 | 2 / 0 | 3 | 20 | 0 |
| 1920x1200-Adaptive | 5.2 | 309.3 | 7.6 / 48.6 | 14.9 / 1.2 / 12.6 / 15.1 | 50.2 | 2 / 1 | 3 | 476 | 0 |
| 1920x1200-Fixed | 5.3 | 317.1 | 7.4 / 48.4 | 15.3 / 1.3 / 12.8 / 15.0 | 50.5 | 2 / 1 | 144 | 683 | 0 |
| 2304x1440-Adaptive | 5.7 | 330.8 | 11.4 / 60.3 | 16.4 / 1.8 / 16.0 / 18.4 | 45.1 | 2 / 1 | 347 | 177 | 0 |
| 2304x1440-Fixed | 5.4 | 334.3 | 10.6 / 56.0 | 16.3 / 1.8 / 16.9 / 17.0 | 40.4 | 2 / 0 | 707 | 2811 | 0 |


- **Nguồn của kết quả khoảng 38 FPS đã tái hiện.** Chạy lại nguồn cũ WPF DispatcherTimer 16 ms với 1920 × 1080 Adaptive cho 37,7 cập nhật/giây, DXGI 36,6, encode 37,1 và Android present 37,6 FPS. Với nguồn kiểm chứng gần 60 cập nhật/giây, cùng độ phân giải, pacing và bitrate cấu hình, cả chuỗi đạt khoảng 60 FPS. Nhịp nguồn cũ là giới hạn chính đã tái hiện. Bộ đếm backpressure +169 của Alpha.4 phản ánh áp lực hàng đợi tại lượt đó.
- **Native vẫn thấp hơn 60 FPS.** DXGI giữ 60,0–60,6 FPS. Thời gian capture gồm thời gian AcquireNextFrame chờ cập nhật desktop và thu frame, nên không thể coi 16 ms đó là thời gian copy GPU. CSC đo 1,8 ms ở native, encode 16,0–16,9 ms với ngân sách khung 16,7 ms. Host ghi đè nhiều raw frame khi encoder tiêu thụ chậm. Fixed native có +2.811 lượt backpressure và chỉ enqueue 48,5 FPS. Android nhận, giải mã và trình bày đều 48,5 FPS trong lượt đó. Kết quả xác định phần hụt lớn xảy ra phía Host trước khi Android nhận. Chưa có phép cô lập băng thông USB vật lý. [Tài liệu AcquireNextFrame](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_2/nf-dxgi1_2-idxgioutputduplication-acquirenextframe)
- **25 Mbps thực nhận chưa được xác nhận.** Host log xác nhận cấu hình 25.000.000 bps và cả sáu lượt có encoder AMD phần cứng. Hardware MFT báo CBR Unsupported. Payload enqueue đo 40,4–50,5 Mbps trong sáu lượt dùng nguồn mới. Android báo 0 decoder drops trong các cửa sổ đo.
- Pacing Host dùng deadline đơn điệu theo target FPS. Fixed có thể lặp ảnh cuối khi thiếu cập nhật desktop, Adaptive giảm gửi khi desktop tĩnh. Hai chế độ cùng đạt gần 60 ở hai mode thấp hơn. Benchmark giữ nguyên pipeline và cấu hình chất lượng trong từng độ phân giải.

## Vòng đời và giới hạn nghiệm thu


- **LIVE PASS** — sáu lượt Start/Stop qua UI. Mode đúng tại mỗi lần Start, tự bật MttVDD từ inactive ở các lượt kế tiếp và tắt về inactive sau Stop. Sau khi mở lại Host, Auto chọn 2304 × 1440 @ 60 Hz trên S9 FE. Đối chiếu snapshot gốc sau thử cho thấy cả hai màn hình vật lý giữ topology và DPI.
- **LIVE PASS** — tái kết nối socket USB qua dừng và mở lại riêng client Android. Host hiện Grace Period 13 giây và giữ đầu ra ảo active. Log xác thực lại với ReconnectCount=1 và stage AndroidFirstFrameAcknowledged ghi RenderFps dương trong cùng stream generation. **NOT TESTED** — rút/cắm cáp vật lý.
- **BLOCKED** — kiểm tra Direct Touch tâm và bốn góc qua ADB chưa thu được sự kiện đến cửa sổ synthetic trên Windows dù Host báo Allowed=True. Hai ảnh tablet chưa cho thấy con trỏ đổi vị trí dù đã xác minh tọa độ con trỏ PC. Chưa xác nhận căn chỉnh con trỏ hoặc Direct Touch trên phiên native này.
- **NOT TESTED** — nghiệm thu phần cứng UGREEN, Mirror live, Safe Pause live và USB Auto Present bằng rút/cắm cáp thực tế trong Alpha.5. One-click qua nút Bắt đầu từ target inactive được kiểm tra live. Các đường chức năng cũ vẫn dùng cùng mã nguồn.


## Hồi quy

- **AUTOMATED PASS** — Windows Release rebuild, 0 cảnh báo, 0 lỗi. Windows xUnit 137/137, 0 skip. Android assembleDebug và 6/6 unit test, 0 skip. Không thay đổi streaming pipeline, mức chất lượng hay Experimental GPU Zero-Readback.
