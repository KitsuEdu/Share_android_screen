# Đặc tả Yêu cầu Hệ thống (REQUIREMENTS)

## 1. Phân loại Mức độ Ưu tiên

- **P0 (Bắt buộc / Cốt lõi)**: Điều kiện tiên quyết để sản phẩm hoạt động đúng mục tiêu, an toàn và di chuyển được giữa hai máy tính.
- **P1 (Quan trọng)**: Hoàn thiện trải nghiệm sử dụng hàng ngày, tối ưu hiệu năng dài hạn và điều khiển cảm ứng.
- **P2 (Mở rộng / Nâng cao)**: Tự động hóa sâu, System Tray, kết nối không cần bật USB Debugging (AOAP) nếu khả thi.

---

## 2. Yêu cầu Chức năng (Functional Requirements)

| Mã | Nhóm | Mô tả yêu cầu | Ưu tiên | Giai đoạn |
|---|---|---|---|---|
| FR-01 | Khám phá thiết bị | Tự động phát hiện máy tính bảng Android kết nối vật lý qua cáp USB, phân biệt trạng thái `device`, `unauthorized`, `offline`. | P0 | Task 01 |
| FR-02 | An toàn đa thiết bị | Khi có nhiều thiết bị Android cùng kết nối, không tự động tác động nhầm vào điện thoại/emulator khác; mọi lệnh ADB chỉ định rõ `-s <serial>`. | P0 | Task 01 |
| FR-03 | Phát hiện phần cứng | Tự động nhận diện GPU (DXGI) và kiểm thử thực tế khả năng khởi tạo + mã hóa H.264 của NVENC / AMF / QSV / Media Foundation MFT. | P0 | Task 01 |
| FR-04 | Giao tiếp USB Loopback | Thiết lập kênh truyền hai chiều qua `127.0.0.1` + `adb reverse` cho riêng thiết bị đã chọn, có handshake xác thực phiên, Ping/Pong, truyền khối nhị phân kèm CRC-32 và tự dọn dẹp tunnel. | P0 | Task 01 |
| FR-05 | Chẩn đoán Android | Ứng dụng Android tự truy vấn `MediaCodecList` để liệt kê H.264 hardware decoder, độ phân giải, tần số quét, RAM, pin, nhiệt độ và gửi về Windows Host. | P0 | Task 01 |
| FR-06 | Profile cấu hình | Hỗ trợ chuyển đổi giữa `TAB_A9_TARGET` (`1340x800@60fps, 15 Mbps`) và `AUTO_NATIVE` (tự nhận diện theo thiết bị). | P0 | Task 01 |
| FR-07 | Màn hình mở rộng ảo | Tạo màn hình thứ hai độc lập trên Windows (Extend Display) với độ phân giải khớp máy tính bảng và tháo gỡ sạch sẽ khi ngắt kết nối. | P0 | Task 02 |
| FR-08 | Thu hình & Mã hóa | Capture màn hình thứ hai bằng DXGI Desktop Duplication và mã hóa H.264 phần cứng thời gian thực độ trễ thấp. | P0 | Task 04 |
| FR-09 | Giải mã & Hiển thị | Giải mã luồng H.264 bằng Android `MediaCodec` phần cứng trực tiếp lên `SurfaceView` ở chế độ toàn màn hình ngang (landscape). | P0 | Task 04 |
| FR-10 | Tự phục hồi kết nối | Xử lý ngắt kết nối chủ động, đứt cáp đột ngột và tự động reconnect có giới hạn kèm exponential backoff. | P1 | Task 01 / 03 |
| FR-11 | Điều khiển cảm ứng | Ánh xạ tọa độ chạm trên tablet về không gian màn hình mở rộng Windows (click, right-click, kéo thả, cuộn). | P1 | Task 06 |
| FR-12 | Tiện ích & AOAP | Thu gọn xuống System Tray, lưu cấu hình theo thiết bị và nghiên cứu giao thức Android Open Accessory Protocol (AOAP). | P2 | Task 07 |

---

## 3. Yêu cầu Phi chức năng (Non-Functional Requirements)

| Mã | Hạng mục | Chỉ tiêu yêu cầu | Ưu tiên |
|---|---|---|---|
| NFR-01 | Offline & Bảo mật mạng | Không kết nối Internet/LAN/Wi-Fi khi vận hành; máy chủ TCP chỉ bind vào `127.0.0.1`, tuyệt đối không bind `0.0.0.0`. | P0 |
| NFR-02 | Tính khả chuyển | Source code clone sang máy khác (từ máy AMD văn phòng sang máy Intel+NVIDIA ở nhà) build được ngay không cần sửa đường dẫn trong code. | P0 |
| NFR-03 | Bảo toàn hệ thống công ty | Không cần quyền Admin cho Task 01, không tự cài driver, không tắt bảo mật Windows, không chạy `adb kill-server` hay `adb reverse --remove-all`. | P0 |
| NFR-04 | Ngân sách CPU & RAM | Mục tiêu trên PC ở nhà khi hoàn thiện streaming: CPU tăng thêm trung bình `< 5%`, RAM Windows Host `< 250 MB`, RAM Android Client `< 200 MB`. | P1 |
| NFR-05 | Độ trễ & Khung hình | Mục tiêu streaming: tối thiểu `30 FPS` khi chuyển động, mục tiêu `60 FPS`, độ trễ hiển thị đầu-cuối (end-to-end) `< 50 ms`, không tích lũy trễ theo thời gian. | P1 |
| NFR-06 | Độ bền vận hành | Không rò rỉ bộ nhớ, không ghi frame tạm ra ổ cứng, chịu được phiên làm việc liên tục `8 giờ`. | P1 |
| NFR-07 | Giao diện & Vòng đời | UI Windows tiếng Việt chuyên nghiệp, không khóa UI thread; Android giải phóng socket/coroutine ngay khi dừng phiên. | P0 |

---

## 4. Tiêu chí Nghiệm thu (Acceptance Criteria — Phạm vi Task 01)

1. **AC-01**: Windows Solution (`WiredScreen.sln`) biên dịch thành công (`0 Error`) bằng `.NET 8 LTS` và chạy giao diện thực tế không treo luồng UI.
2. **AC-02**: Module encoder tự động nhận diện đúng GPU hệ thống, chạy smoke test bằng khung hình tổng hợp và phân biệt chính xác encoder nào thực sự mã hóa được `1340x800` so với encoder chỉ được liệt kê tên.
3. **AC-03**: Android Project biên dịch ra `app-debug.apk` bằng Gradle Wrapper, cài đặt và mở thành công trên Samsung Galaxy Tab S9 FE mà không tác động tới thiết bị Android khác.
4. **AC-04**: Windows Host và Android Client hoàn tất xác thực `HELLO` / `HELLO_ACK` qua cáp USB (`127.0.0.1:38451`), trao đổi thông tin phần cứng hai chiều, đo được `PING`/`PONG` RTT, truyền dữ liệu nhị phân hai chiều với `0` lỗi CRC-32, và tự gỡ đúng cổng reverse tunnel khi ngắt kết nối.
