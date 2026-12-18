# Đặc tả Giao thức Truyền thông & Video Streaming USB (USB_PROTOCOL)

## 1. Kiến trúc Kênh Vận chuyển

WiredScreen truyền toàn bộ thông điệp điều khiển và luồng video H.264 trực tiếp qua cáp USB vật lý bằng cơ chế **ADB Reverse TCP Loopback**:

1. **Windows Host** chỉ mở `TcpListener` trên địa chỉ nội bộ `127.0.0.1:38451` (`TCP_NODELAY = true`, `SendBuffer = ReceiveBuffer = 1 MiB`). Tuyệt đối **không** bind `0.0.0.0`, không mở cổng mạng công ty, không dùng Wi-Fi/LAN hay USB Tethering.
2. **Windows Host** tạo đường hầm riêng cho thiết bị đã chọn: `adb -s <serial> reverse tcp:38451 tcp:38451`.
3. **Android Client** kết nối tới `127.0.0.1:38451` (bị khóa cứng bởi `network_security_config.xml` cấm mọi kết nối cleartext ra ngoài loopback).

---

## 2. Cấu trúc Khung dữ liệu Nhị phân (Binary Framing v1)

### 2.1. Header Chung 24 Bytes (Big-Endian)

| Offset | Kích thước | Kiểu | Trường | Mô tả |
|---|---|---|---|---|
| `0` | 4 bytes | `uint32` | `Magic` | `0x5753524E` (`"WSRN"`). |
| `4` | 1 byte | `uint8` | `Version` | Phiên bản giao thức (`1`). |
| `5` | 1 byte | `uint8` | `MessageType` | Mã loại thông điệp (`1..18`). |
| `6` | 2 bytes | `uint16` | `Flags` | Bitmask `VideoFrameFlags` (`0x0001 = Keyframe`, `0x0002 = CodecConfig`, `0x0004 = EndOfStream`). |
| `8` | 4 bytes | `uint32` | `MessageId` | Số thứ tự thông điệp tăng dần hoặc ID đối chiếu `PING`/`PONG`. |
| `12` | 8 bytes | `int64` | `TimestampUnixMs` | Thời điểm gửi (UTC ms). |
| `20` | 4 bytes | `uint32` | `PayloadLength` | Độ dài phần payload (`0 .. 4,194,304` bytes — kiểm tra chặt trước khi cấp phát mảng). |

### 2.2. Sub-Header Nhị phân 16 Bytes cho `VIDEO_CONFIG` & `VIDEO_FRAME`

Để đạt hiệu năng cao và độ trễ thấp, dữ liệu video **tuyệt đối không mã hóa Base64 và không bọc trong JSON**. Payload của gói `VIDEO_CONFIG (14)` và `VIDEO_FRAME (15)` là mảng byte nhị phân thuần có cấu trúc:

| Offset trong Payload | Kích thước | Kiểu | Trường | Mô tả |
|---|---|---|---|---|
| `0` | 8 bytes | `uint64` | `FrameId` | Số thứ tự khung hình H.264 (hoặc `StreamGeneration` đối với `VIDEO_CONFIG`). |
| `8` | 8 bytes | `int64` | `PresentationTimestampUs` | Nhãn thời gian hiển thị tính bằng micro-giây (`µs`) kể từ đầu phiên stream. |
| `16 .. N` | `PayloadLength - 16` | `byte[]` | `AnnexBNalData` | Chuỗi H.264 Annex-B NAL Units nguyên bản (`00 00 00 01` + SPS/PPS hoặc IDR/P-Slice). |

---

## 3. Danh sách Toàn bộ Thông điệp (`WireMessageType`)

| Mã | Tên | Hướng | Định dạng | Chức năng |
|---|---|---|---|---|
| `1` | `HELLO` | Android -> PC | JSON | Khởi tạo kết nối kèm `nonceHex` và chữ ký `HMAC-SHA256`. |
| `2` | `HELLO_ACK` | PC -> Android | JSON | Xác nhận phiên, cấp `sessionId` và chữ ký đối ứng của Host. |
| `3` | `DEVICE_INFO` | Hai chiều | JSON | Đồng bộ tên máy, OS, ABI, độ phân giải, DPI, tần số quét. |
| `4` | `CAPABILITIES` | Hai chiều | JSON | Đồng bộ danh sách H.264 hardware codec, low-latency, độ phân giải tối đa. |
| `5` | `PING` | Hai chiều | Binary (8B) | Heartbeat tự động mỗi `2.5s` và đo độ trễ USB RTT. |
| `6` | `PONG` | Hai chiều | Binary (8B) | Phản hồi tức thì cho gói `PING`. |
| `7` | `TEST_DATA` | Hai chiều | Binary | Khối dữ liệu nhị phân tổng hợp có gắn `CRC-32` để benchmark băng thông USB. |
| `8` | `TEST_RESULT` | Hai chiều | JSON | Kết quả đối chiếu `CRC-32` của khối `TEST_DATA`. |
| `9` | `DISCONNECT` | Hai chiều | JSON | Đóng phiên chủ động và thông báo lý do. |
| `10` | `ERROR` | Hai chiều | JSON | Báo lỗi giao thức / xác thực phiên. |
| `11` | `STREAM_CONFIG` | PC -> Android | JSON | Cấu hình luồng video (`width`, `height`, `codedWidth`, `codedHeight`, `fps`, `bitrateBps`, `encoderName`, `sourceName`). |
| `12` | `STREAM_START` | PC -> Android | JSON | Lệnh chuyển Android sang chế độ hiển thị toàn màn hình `SurfaceView`. |
| `13` | `STREAM_STOP` | PC -> Android | JSON | Lệnh dừng giải mã, hủy `SurfaceView` xóa sạch frame cũ và về màn hình chờ. |
| `14` | `VIDEO_CONFIG` | PC -> Android | **Binary** | `16B SubHeader + SPS/PPS Annex-B` cấu hình `csd-0` / `csd-1` cho `MediaCodec`. |
| `15` | `VIDEO_FRAME` | PC -> Android | **Binary** | `16B SubHeader + H.264 Access Unit` (`Flags & 1` đánh dấu IDR Keyframe). |
| `16` | `REQUEST_KEYFRAME` | Android -> PC | JSON | Yêu cầu encoder Windows phát ngay khung IDR + SPS/PPS mới (khi mới gắn Surface hoặc phục hồi nghẽn). |
| `17` | `STREAM_STATS` | Android -> PC | JSON | Báo cáo định kỳ `1s/lần`: FPS nhận/giải mã/hiển thị, tên decoder, thời gian decode, RAM, pin & nhiệt độ tablet. |
| `18` | `STREAM_ERROR` | Android -> PC | JSON | Báo cáo sự cố khởi tạo hoặc giải mã `MediaCodec` về Host. |

---

## 4. Điều phối Ưu tiên Control vs Video & Chống Tích lũy Độ trễ (Backpressure)

1. **Không để Video làm nghẽn Control Messages**:
   - Các gói `VIDEO_FRAME` không ghi thẳng từ luồng encode xuống socket mà đi qua `BoundedChannel` có sức chứa tối đa **3 khung hình (`MaxVideoQueueCapacity = 3`)**.
   - Các gói điều khiển (`STREAM_CONFIG`, `STREAM_STOP`, `PING`/`PONG`, `VIDEO_CONFIG`) lấy khóa ghi trực tiếp giữa hai khung video liên tiếp, đảm bảo lệnh dừng stream hay heartbeat luôn được gửi đi trong vài mili-giây.
2. **Bảo toàn chuỗi tham chiếu H.264 (Reference Frame Integrity)**:
   - Tại `VideoStreamingCoordinator`, trước khi capture/encode khung mới, nếu `PendingVideoQueueDepth >= 2`, hệ thống **loại bỏ khung hình thô ngay trước khi đưa vào encoder** (`DroppedPreEncodeFrames++`). Nhờ đó chuỗi tham chiếu `P-frame` của H.264 không bị đứt gãy, hình ảnh trên tablet không bao giờ bị nhòe ô vuông (macroblock corruption).
   - Trong trường hợp hiếm gặp một gói đã encode bị từ chối ở cửa hàng đợi hoặc hàng đợi 6 khung bên Android bị đầy, cờ đồng bộ `REQUEST_KEYFRAME` lập tức kích hoạt `ICodecAPI(CODECAPI_AVEncVideoForceKeyFrame = 1)` để phục hồi hình ảnh nguyên vẹn ngay ở khung kế tiếp.
