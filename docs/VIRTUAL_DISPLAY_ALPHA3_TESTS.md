# Task 14D — Mode Windows và thông tin hình ảnh thực tế

QuickQualityValue trên alpha.2 lấy ScreenWidth/ScreenHeight của tablet khi dùng NativeTablet, hoặc kích thước cấu hình dự kiến, kể cả khi đang phát. Log alpha.2 cùng phiên máy này ghi DXGI và đầu ra encode 1920×1080. Alpha.3 lấy SourceWidth/SourceHeight và giới hạn FPS của ActiveConfiguration khi đang phát. Lúc chờ, UI ghi Dự kiến. Thông tin trình chiếu tách nguồn, kích thước truyền, decoder, vùng hiển thị và FPS Android. Thiếu số liệu thì hiển thị Chưa xác định.

## Driver và giới hạn

MttVDD 25.7.23, INF 11.30.4.434. Cấu hình tại C:\VirtualDisplayDriver\vdd_settings.xml. Windows đã công bố 800×600, 1366×768, 1152×720, 1920×1080, 2560×1440 và 3840×2160. Windows công bố 60 Hz cho cả sáu kích thước. Không có 1340×800, 1920×1200, 2304×1440 hoặc 2560×1600 trong danh sách hiện tại.

Ứng dụng dùng mode công bố, ưu tiên đúng kích thước rồi cùng tỷ lệ, chọn theo tần số ưu tiên. Nếu không có ứng viên, giữ kích thước hiện tại và báo lý do; không sửa lựa chọn đã lưu. Strict CCD, marker và xác minh lại DXGI áp dụng riêng cho target đã liên kết. Lựa chọn kích thước và tần số được ghi theo tablet trong settings thử nghiệm. Danh sách đã thấy khi active được giữ để hiển thị khi inactive và kiểm tra lại sau khi bật.

CCD không tạo thêm mode chưa được công bố. Muốn thử native 2304×1440 cần phê duyệt riêng việc sao lưu XML và topology, thêm mode vào cấu hình driver dùng chung, nạp lại cấu hình bằng cơ chế upstream trong cửa sổ bảo trì rồi đọc lại mode. Nếu lỗi, hoàn nguyên bản XML đã sao lưu và nạp lại. Động tác nạp lại có thể làm gián đoạn các màn hình khác trên adapter ảo. Chưa sửa XML hay thử nạp lại trong task này.

## Nghiệm thu

- LIVE PASS: thẻ idle ghi Dự kiến; one-click từ inactive nhận dữ liệu Tab S9 FE, fallback cùng tỷ lệ 1152×720 @ 60 Hz, DXGI và encoder 1152×720, Android báo hiển thị. Thẻ chính xác nhận 1152 × 720 · 60 FPS. Dừng đưa target về inactive, đối chiếu hai path vật lý giữ nguyên.
- NOT TESTED: kiểm tra riêng card alpha.3 ở 1920×1080, Direct Touch tâm/bốn góc và cursor sau đổi mode, thử crash, kéo cáp theo hai trường hợp grace, năm chu kỳ mới, UGREEN vật lý, và đóng lúc đang phát. Kết quả alpha.2 không thay thế nghiệm thu alpha.3.
- BLOCKED: validation live các mode 1920×1200, 2304×1440 @ 60/90 do driver chưa công bố. Không đủ mode để benchmark ba độ phân giải theo yêu cầu.

Tham khảo [Windows CCD](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setdisplayconfig) và [MttVDD 25.7.23](https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/tag/25.7.23).
