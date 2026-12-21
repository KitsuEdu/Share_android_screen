# Task 14C — Vòng đời màn hình ảo bằng CCD

Bản thử nghiệm **WiredScreen v1.1.0-alpha.1** nằm trên nhánh cục bộ experiment/task14-virtual-display và worktree riêng. Checkpoint checkpoint/task14c-rc2 trỏ đến 58f5b23. Bản RC2 đã cài, bộ cài, APK Release và keystore nằm ngoài lần build này. Settings, profile, binding, cache, log và marker của bản alpha dùng %LOCALAPPDATA%\WiredScreen-Experimental. Hai Host dùng cùng khóa single-instance và cùng transport USB loopback.

## Kiến trúc

- Phương thức hiển thị gồm phản chiếu, Dummy Plug và màn hình ảo. Đường Dummy Plug tiếp tục dùng DisplayIdentityService, SmartDisplayLifecycleManager, DeviceProfileStore và SmartSnapshotAndRecoveryService. Vòng đời màn hình ảo tái sử dụng dữ liệu CCD, phần liệt kê DXGI, USB grace period, cấu hình tablet, capture, encoder và input hiện có.
- Nhận diện target bằng dữ liệu CCD và node PnP cha của monitor. Kiểm tra Hardware ID MttVDD, nhà sản xuất, trạng thái devnode và phiên bản driver. Binding chỉ khớp khi đúng đường monitor/adapter, instance driver, connector và EDID đang công bố. Adapter LUID, ID CCD và tên GDI chỉ dùng trong lần query hiện tại. Chặn Primary, clone, target không có hoặc khớp nhiều kết quả.
- Quản lý CCD chỉ bật sau khi target đã liên kết có bằng chứng round trip live trong lần khởi động Windows hiện tại. Binding và phương thức hiển thị lưu riêng; tự quản lý mặc định tắt. Khi TwinDesk xuất hiện, chặn thao tác quản lý. Màn hình ảo active vẫn có thể làm nguồn capture.
- Các thao tác CCD giữ nguyên các path khác, kể cả path của ứng dụng khác. Xác minh Win32 strict trước mỗi apply, query lại ngay trước apply. Snapshot ở mức path/mode dùng checksum, ghi atomic và kiểm tra đọc lại. Marker lưu PID và thời điểm của tiến trình ghi, kèm topology trước và sau dự kiến. Restore từ chối khi cấu hình hiện tại khác trạng thái dự kiến hoặc Windows đã reboot. Không có watchdog riêng.
- START resolve target sau xác thực, bật bằng CCD khi có baseline đã kiểm chứng, đọc lại DXGI rồi dùng pipeline hiện có. Hậu kiểm danh tính tại lúc mở lại DXGI để tránh chuyển nhầm output. STOP giải phóng input/capture rồi chạy chính sách khôi phục trước phiên, tắt target hoặc giữ active. Không chọn màn hình chính khi target mất.
- A–E dùng SDC_VALIDATE và SDC_USE_SUPPLIED_DISPLAY_CONFIG. Apply chỉ dùng SDC_APPLY và SDC_USE_SUPPLIED_DISPLAY_CONFIG. Chưa đổi gói driver, XML hoặc Scheduled Tasks. Đường quản lý này không dùng IPC của driver hoặc TwinDesk.

## Topology đã kiểm tra trên máy AMD

A dùng nguyên bảng. B chỉ bỏ dòng màn hình ảo. C mô phỏng, D và C live khôi phục đủ ba dòng. E chỉ đổi tần số của màn hình ảo thành 60/1. Tất cả đường đang hoạt động đều TargetAvailable, không clone, rotation 1 (identity). Màn hình ảo khớp định danh PnP/CCD chính xác, DXGI xác nhận trước và sau phép thử live.

| Path | Primary | Mode | Refresh rational | Vị trí |
|---|---|---|---|---|
| PA247CV | Có | 1920 × 1080 | 60/1 | (0, 0) |
| PA248QV | Không | 1920 × 1200 | 60/1 | (-1920, -72) |
| VDD by MTT | Không | 1920 × 1080 | 244/1 | (-1495, 1128) |

| Kịch bản | Strict Win32 | Bằng chứng |
|---|---:|---|
| A. Giữ nguyên | 0 | Dry run |
| B. Tắt riêng target | 0 | Dry run và CCD live |
| C. Bật lại từ inactive mô phỏng | 0 | Dry run |
| C. Bật lại từ inactive thật | 0 | Windows vẫn công bố target và source, CCD live bật lại thành công |
| D. Khôi phục | 0 | Dry run và xác minh topology sau khi bật lại |
| E. Đặt riêng 60 Hz | 0 | Mode 1920 × 1080 @ 60 Hz đã được áp dụng, phát qua USB và khôi phục 244 Hz |

Chạy thử các chính sách live ở lớp backend. Tắt target → inactive, bắt đầu lại → active và có DXGI, restore pre-session → inactive, giữ luôn active → active. Cả hai màn hình vật lý giữ nguyên, marker đã được dọn sau khi topology trở về baseline.

## So sánh ngắn 244 Hz và 60 Hz

Cùng cửa sổ đồ họa tổng hợp trên VDD, cấu hình gửi 1920 × 1080, mục tiêu 60 FPS Adaptive, 25 Mbps. Mỗi lượt lấy 5 mẫu trong khoảng 14 giây, bắt đầu khoảng 42 giây sau khi phát. FPS và GPU là trung bình các mẫu, P95 là trung bình của các P95 cửa sổ ngắn đã làm tròn. Đây là phép so sánh ngắn, chưa đủ để chọn một tần số mặc định.

| Chỉ số | 244 Hz | 60 Hz |
|---|---:|---:|
| CPU Host theo UI | 2,22% | 1,94% |
| RAM working set | 318,3 MiB | 337,5 MiB |
| GPU 3D | 4,2% | 4,6% |
| GPU Video Codec chung | 25,0% | 24,4% |
| GPU Copy | 0% | 0% |
| Capture / Encode FPS | 37,4 / 37,0 | 38,3 / 38,3 |
| Android Present FPS | 38,8 | 36,4 |
| Host / Android frame interval P95 | 36,8 / 42,8 ms | 39,6 / 45,8 ms |
| Tăng StaleRawOverwrites trong cửa sổ mẫu | 79 | 1 |
| Tăng TransportBackpressureDrops trong cửa sổ mẫu | 59 | 11 |
| EncoderDrops / GPU Encode riêng | NOT MEASURED | NOT MEASURED |

Task 14B đọc dòng UI Q / Drop, khi đó dùng DroppedPreEncodeFrames, là tổng stale raw và backpressure. Báo cáo sao chép đã có các trường riêng, còn UI live chưa hiển thị. Alpha tách hai bộ đếm trên UI và hiển thị EncoderDrops là chưa đo vì coordinator hiện phát giá trị mặc định 0 cho trường đó. Sửa format P95 từ 0.1 thành 0.0; cách hiển thị cũ thêm chữ số 1 ở cuối, bảng trên lấy phần mili-giây đã làm tròn trước chữ số định dạng đó.

## Giới hạn trên phần cứng

- Đã kiểm chứng Windows 11 AMD với MttVDD 25.7.23, INF 11.30.4.434, và tablet Tab S9 FE. Các mode 1340×800 @ 60, 1920×1200 @ 60, 2304×1440 @ 60/90 vắng trong danh sách Windows công bố cho target hiện tại.
- Kết quả Dxgi/CCD chỉ có ý nghĩa với danh tính và driver đã kiểm chứng. Khi Windows không còn công bố target inactive hoặc topology thay đổi bên ngoài, chế độ tự động dừng. Có thể phát bình thường nếu target đã active.
- Chưa nghiệm thu reboot, mất driver thật, AMD/NVIDIA khác, Tab A9, visual overlay trên tablet và rút cáp USB trong phiên alpha.

Tham khảo [SetDisplayConfig](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setdisplayconfig) và [QueryDisplayConfig](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-querydisplayconfig).
