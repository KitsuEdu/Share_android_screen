# Theo dõi Lỗi và Cách Xử lý (BUGS)

Tài liệu này ghi nhận trung thực toàn bộ các lỗi kỹ thuật đã phát hiện và khắc phục trong quá trình phát triển và kiểm thử thực tế trên thiết bị.

---

## Giai đoạn Task 01 (v0.1.0)

| Bug ID | Mức độ | Mô tả & Các bước tái hiện | Nguyên nhân gốc rễ (Root Cause) | Giải pháp khắc phục | Trạng thái |
|---|---|---|---|---|---|
| **BUG-001** | Cao | Gọi COM Interop `IMFTransform::ProcessOutput` trong C# ném `COMException (0x80070057 E_INVALIDARG)`. | CLR marshaler mặc định bọc mảng `MFT_OUTPUT_DATA_BUFFER[]` thành `SAFEARRAY` thay vì con trỏ struct C. | Gắn `[PreserveSig]` cho toàn bộ COM vtable và truyền `ref MFT_OUTPUT_DATA_BUFFER`. | **Resolved** |
| **BUG-002** | Trung bình | `Microsoft AVC DX12 Encoder` được liệt kê là Hardware H.264 MFT nhưng lỗi `0x80041000` khi `SetOutputType`. | Yêu cầu gắn trước `IMFDXGIDeviceManager` D3D12. | Luôn chạy smoke test khung NV12 thực tế; chỉ chọn encoder vượt qua bước xuất gói H.264 (`AMDh264Encoder`). | **Resolved** |
| **BUG-003** | Thấp | Lỗi biên dịch `CS0234: System.IO.Hashing` khi build `WiredScreen.Core`. | Namespace dư thừa không nằm trong runtime mặc định. | Xóa `using` dư thừa, giữ `WiredScreen.Core` zero-dependency. | **Resolved** |
| **BUG-004** | Trung bình | Lỗi `ParserError: Unexpected token '?.Source'` trên Windows PowerShell 5.1. | Toán tử `?.` chỉ có trên PowerShell 7+. | Chuẩn hóa toàn bộ script về cú pháp tương thích 100% PowerShell 5.1. | **Resolved** |

---

## Giai đoạn Task 02 + Task 03 + Task 04A (v0.2.0 — First Live Screen)

| Bug ID | Mức độ | Mô tả & Các bước tái hiện | Nguyên nhân gốc rễ (Root Cause) | Giải pháp khắc phục | Trạng thái |
|---|---|---|---|---|---|
| **BUG-005** | Cao | Lỗi CLR marshaler (`MngdSafeArrayMarshaler`) khi gọi `IMFMediaType::GetBlob` để đọc `MF_MT_MPEG_SEQUENCE_HEADER` (`SPS/PPS`) trong unit test encoder mới. | Tham số `byte[]` và `uint[]` trong `[ComImport]` mặc định bị CLR ánh xạ thành `SAFEARRAY`. | Đổi sang dùng `IMFAttributes::GetAllocatedBlob(out IntPtr, out uint)` kèm `Marshal.FreeCoTaskMem`, và đổi `GetStreamIDs` sang `out uint`. | **Resolved (7/7 xUnit PASS)** |
| **BUG-006** | Trung bình | Khi đặt mục tiêu `60 FPS` cho `SyntheticTestPatternCapture`, tốc độ phát thực tế bị kìm ở `~30.5 FPS` dù tổng thời gian Capture + Encode chỉ mất `< 10 ms`. | Trên Windows, `Task.Delay(1..14)` phụ thuộc độ phân giải đồng hồ hệ thống mặc định `15.625 ms` (64 Hz), khiến mỗi nhịp chờ ngắn bị ngủ lố lên 1–2 chu kỳ hệ thống (`31.25 ms` ~ `32 FPS`). | Song song hóa `Parallel.For` khi dựng khung hình và tinh chỉnh bộ điều nhịp trong `VideoStreamingCoordinator`: chỉ dùng `Task.Delay` khi `waitMs > 17.5 ms` (15/30 FPS), dùng `Thread.Sleep(1)` + `SpinWait` ngắn cho mốc sub-16ms, đưa luồng 60 FPS lên chuẩn **`60.0 FPS` Capture / `58.5–59.5 FPS` Render trên tablet**. | **Resolved (Đã kiểm chứng 60 FPS)** |
| **BUG-007** | Trung bình | Xuất hiện cảnh báo `DECODER_INIT_ERROR (IllegalArgumentException)` thoáng qua trong 100 ms đầu khi vừa chuyển sang chế độ toàn màn hình trên Android. | Race condition giữa luồng UI (`SurfaceHolder.surfaceCreated` gọi `attachSurface`) và luồng IO (`enqueueVideoFrame` thấy `workerRunning == false` trước khi luồng UI mở khóa `lifecycleLock`), dẫn tới lệnh gọi `tryStartCodecLocked()` thứ hai cấu hình chồng lên `Surface` đang được giữ bởi `MediaCodec` thứ nhất, kèm việc gửi lặp `VIDEO_CONFIG` khi format start-code khác biệt. | Thêm chốt kiểm tra idempotent `if (mediaCodec != null && workerRunning.get()) return true` ngay đầu `tryStartCodecLocked()` và chuẩn hóa `SPS/PPS` 4-byte start code ngay từ khi khởi tạo encoder phía Windows. | **Resolved (0 cảnh báo)** |
