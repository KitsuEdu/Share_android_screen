# Đặc tả Giao thức Truyền thông USB (USB_PROTOCOL)

## 1. Kiến trúc Kênh Vận chuyển

Ở giai đoạn nền tảng (Task 01 – Task 06), WiredScreen vận chuyển dữ liệu trực tiếp qua cáp USB vật lý bằng cơ chế **ADB Reverse TCP Loopback**:

1. **Windows Host** mở máy chủ TCP gắn chặt vào địa chỉ `127.0.0.1` (mặc định cổng `38451`). Tuyệt đối **không** lắng nghe trên `0.0.0.0` hoặc IP mạng LAN.
2. **Windows Host** gọi lệnh chỉ định đích danh thiết bị:
   ```text
   adb -s <selected_serial> reverse tcp:38451 tcp:38451
   ```
3. **Android Client** mở socket TCP tới `127.0.0.1:38451` (kèm `network_security_config.xml` chặn mọi lưu lượng cleartext ra ngoài loopback). Daemon `adbd` trên tablet chuyển tiếp trực tiếp luồng byte qua USB Bulk Endpoint về `adb.exe` trên PC và đi thẳng vào socket loopback của Windows Host.

Ưu điểm:
- Hoạt động **100% offline** (ngay cả khi cả PC và Tablet đều bật chế độ Máy bay / rút dây mạng LAN).
- Không thay đổi cấu hình mạng doanh nghiệp như USB Tethering.
- Bật `TCP_NODELAY` ở cả hai đầu giúp loại bỏ độ trễ gom gói Nagle.

---

## 2. Cấu trúc Khung dữ liệu Nhị phân (Binary Framing v1)

Mọi thông điệp trên luồng TCP đều bắt đầu bằng **Header cố định 24 bytes** theo thứ tự byte **Big-Endian (Network Byte Order)**, theo sau là phần `Payload` có độ dài từ `0` đến `4,194,304` bytes (4 MiB):

| Offset | Kích thước | Kiểu dữ liệu | Tên trường | Mô tả |
|---|---|---|---|---|
| `0` | 4 bytes | `uint32` | `Magic` | Hằng số nhận diện `0x5753524E` (ASCII: `"WSRN"`). |
| `4` | 1 byte | `uint8` | `Version` | Phiên bản giao thức (`1`). |
| `5` | 1 byte | `uint8` | `MessageType` | Mã loại thông điệp (`1..10`). |
| `6` | 2 bytes | `uint16` | `Flags` | Cờ mở rộng (dự phòng cho keyframe/compression, hiện đặt `0`). |
| `8` | 4 bytes | `uint32` | `MessageId` | Định danh tăng dần của gói tin (hoặc ID đối chiếu phản hồi `PONG` / `TEST_RESULT`). |
| `12` | 8 bytes | `int64` | `TimestampUnixMs` | Thời điểm gửi tính bằng mili-giây UTC của bên gửi. |
| `20` | 4 bytes | `uint32` | `PayloadLength` | Kích thước `Payload` tính bằng byte (`0 <= PayloadLength <= 4194304`). |
| `24` | `N` bytes | `byte[]` | `Payload` | Nội dung thông điệp (UTF-8 JSON cho gói điều khiển hoặc Raw Binary cho gói dữ liệu). |

### Xử lý Partial Read / Partial Write
Vì TCP là giao thức dòng byte (byte-stream) có thể cắt một gói lớn thành nhiều mảnh nhỏ hoặc gộp nhiều gói nhỏ vào cùng một lần đọc qua USB:
- Cả Windows (`WireFraming.ReadFrameAsync`) và Android (`WireProtocol.readFrame`) đều sử dụng vòng lặp `ReadExact` đọc đủ đúng 24 bytes header trước, kiểm tra tính hợp lệ của `Magic`, `Version` và giới hạn `PayloadLength <= 4 MiB`, sau đó mới cấp phát đúng kích thước và lặp đọc cho tới khi nhận đủ toàn bộ `PayloadLength` bytes.
- Mọi thao tác ghi lên socket đều được đồng bộ hóa nguyên tử (`SemaphoreSlim` trên C#, `synchronized(writeLock)` trên Kotlin) để header và payload của hai luồng không bao giờ bị đan xen nhau.

---

## 3. Bảng Mã Thông điệp (Message Types)

| Mã | Tên | Hướng | Định dạng Payload | Mục đích |
|---|---|---|---|---|
| `1` | `HELLO` | Android -> Windows | JSON (`HelloPayload`) | Khởi tạo phiên, gửi phiên bản ứng dụng, `nonceHex` ngẫu nhiên và `authTagHex`. |
| `2` | `HELLO_ACK` | Windows -> Android | JSON (`HelloAckPayload`) | Xác nhận phiên, cấp `sessionId`, phản hồi chữ ký `authProofHex` và `selectedProfileId`. |
| `3` | `DEVICE_INFO` | Hai chiều | JSON (`PeerDeviceInfoPayload`) | Trao đổi tên máy, hệ điều hành, kiến trúc CPU, độ phân giải, DPI và tần số quét. |
| `4` | `CAPABILITIES` | Hai chiều | JSON (`PeerCapabilitiesPayload`) | Công bố danh sách codec H.264 phần cứng, hỗ trợ low-latency và độ phân giải/FPS tối đa. |
| `5` | `PING` | Hai chiều | Binary (8 bytes timestamp) | Đo độ trễ khứ hồi (Round-Trip Time) và kiểm tra kết nối sống (keep-alive). |
| `6` | `PONG` | Hai chiều | Binary (echo 8 bytes) | Phản hồi ngay lập tức gói `PING` giữ nguyên `MessageId` và payload gốc. |
| `7` | `TEST_DATA` | Hai chiều | Binary (`CRC32 + Flags + Data`) | Khối dữ liệu nhị phân tổng hợp dùng để đo tốc độ truyền tải và kiểm chứng toàn vẹn dữ liệu. |
| `8` | `TEST_RESULT` | Hai chiều | JSON (`TestResultPayload`) | Báo cáo kết quả kiểm tra `CRC-32`, số byte thực nhận và thời gian xử lý (µs). |
| `9` | `DISCONNECT` | Hai chiều | JSON (`DisconnectPayload`) | Thông báo đóng phiên chủ động để đầu bên kia giải phóng tài nguyên ngay. |
| `10` | `ERROR` | Hai chiều | JSON (`ErrorPayload`) | Báo mã lỗi giao thức/xác thực trước khi từ chối hoặc đóng phiên. |

---

## 4. Cơ chế Xác thực Phiên Tối thiểu (Handshake Authentication)

Để ngăn chặn trường hợp một tiến trình cục bộ không liên quan trên PC hoặc trên Android vô tình mở kết nối vào cổng `127.0.0.1:38451` và gửi dữ liệu rác:

1. Android sinh `clientNonce` ngẫu nhiên 128-bit bằng `SecureRandom`, tính `authTag = HMAC-SHA256(DomainKey, "WIREDSCREEN-USB-V1:CLIENT_HELLO:" + clientNonce + ":AndroidClient")` và gửi trong gói `HELLO` (thời gian chờ tối đa 6 giây).
2. Windows kiểm tra `protocolId == "WIREDSCREEN-USB-V1"` và đối chiếu `authTag`. Nếu sai, Windows trả gói `ERROR("HANDSHAKE_AUTH_FAILED")` và đóng ngay kết nối.
3. Nếu hợp lệ, Windows cấp `sessionId`, tính `hostProof = HMAC-SHA256(DomainKey, "WIREDSCREEN-USB-V1:HOST_ACK:" + clientNonce + ":" + sessionId)` gửi về trong `HELLO_ACK`.
4. Android xác minh `hostProof` khớp với `clientNonce` của chính mình trước khi chuyển sang trạng thái `CONNECTED`.

---

## 5. Xử lý Mất kết nối, Reconnect và Dọn dẹp Tunnel

- **Ngắt chủ động**: Bên ngắt gửi gói `DISCONNECT`, đóng socket; Windows Host tự động gọi `adb -s <serial> reverse --remove tcp:38451` để chỉ xóa đúng mapping của ứng dụng, tuyệt đối không ảnh hưởng tới các cổng `adb reverse` của dự án khác.
- **Đứt kết nối đột ngột (rút cáp / đóng app)**: Lệnh đọc frame phát hiện `EOF` ngay lập tức, hủy các request đang chờ trong `ConcurrentDictionary`, đưa Windows Host về trạng thái chờ kết nối lại; phía Android kích hoạt bộ đếm reconnect tối đa 12 lần với **exponential backoff** (`1s -> 2s -> 4s -> 5s`) và tự dừng khi hết lượt hoặc khi ứng dụng vào `onStop()`.
