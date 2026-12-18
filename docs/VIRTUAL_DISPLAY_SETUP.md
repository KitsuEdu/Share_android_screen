# Thiết lập Màn hình Mở rộng Thứ Ba — Level 5 (`VIRTUAL_DISPLAY_SETUP`)

Tài liệu này mô tả kiến trúc chuẩn bị màn hình độc lập thứ ba (`1340 x 800 @ 60 Hz` SDR Landscape) trên cấu hình **2 màn hình vật lý có sẵn**, cũng như đánh giá so sánh giữa **Virtual Display Driver (`MttVDD`)** và phương án phần cứng **HDMI / DisplayPort Dummy Plug**.

---

## 1. Bố cục Màn hình Mục tiêu (3 Màn hình Độc lập)

Cả máy phát triển (AMD Ryzen 7 5700G) và máy mục tiêu ở nhà (Intel Core i5-12400F + NVIDIA RTX 4060) đều đang gắn sẵn **2 màn hình vật lý**:

```mermaid
flowchart LR
    M1["Màn hình vật lý phụ (Level 4)\nGiữ nguyên độ phân giải & vị trí"] --- M2["Màn hình vật lý chính (Level 3)\nPrimary (0,0) — Giữ nguyên 100%"]
    M2 --- M3["Màn hình thứ 3 cho Galaxy Tab A9 (Level 5)\nExtend Desktop: 1340 x 800 @ 60 Hz SDR\n(Fallback: 1280x800 / 1280x720)"]
```

### Quy tắc Bất khả Xâm phạm đối với Màn hình Vật lý
1. **Không bao giờ thay đổi** độ phân giải, tần số quét hoặc tỷ lệ DPI của 2 màn hình vật lý.
2. **Không bao giờ đặt** màn hình ảo làm màn hình chính (`Primary Display`).
3. **Không bao giờ sử dụng** chế độ chỉ hiển thị trên màn hình ảo (*Show only on 3 / Second screen only*) để loại trừ rủi ro màn hình đen từ lỗi watchdog Issue `#531`.
4. **Không hardcode `\\.\DISPLAY3`**: `VirtualDisplayProvider` và `DisplayTopologySnapshotService` nhận diện màn hình ảo thông qua đường dẫn thiết bị thực tế (`MonitorDevicePath` / `AdapterDevicePath` chứa `MttVDD` hoặc `DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INDIRECT_VIRTUAL`).

---

## 2. Hai Phương án Triển khai Level 5 trên PC ở Nhà (RTX 4060 + Galaxy Tab A9)

### Phương án A: Phần mềm 100% — Gói `MttVDD` `26.12.3` Đã Khóa & Xác minh
- **Ưu điểm**: Không tốn thêm chi phí phần cứng, không chiếm cổng vật lý trên card RTX 4060, khai báo chính xác độ phân giải gốc **`1340 x 800 @ 60 Hz`** của Samsung Galaxy Tab A9 thông qua `vdd_settings.xml` tối giản.
- **Hạn chế cần lưu ý**: Phải cài driver UMDF2 bên thứ ba bằng quyền Admin trên máy cá nhân ở nhà; cần tuân thủ quy trình tạo Snapshot trước khi cài theo [INSTALLATION.md](../third-party/virtual-display-driver/INSTALLATION.md).

### Phương án B (Thay thế Không Cần Driver Bên Thứ Ba): HDMI / DisplayPort Dummy Plug
Card đồ họa rời **NVIDIA GeForce RTX 4060** thường có **4 cổng xuất hình vật lý** (thường là `3 x DisplayPort + 1 x HDMI`). Vì máy ở nhà mới sử dụng **2 màn hình vật lý**, trên card RTX 4060 vẫn còn trống **2 cổng vật lý**.

#### Đánh giá Kiến trúc Phương án Dummy Plug:
1. **Nguyên lý hoạt động**:
   - Cắm một đầu giả lập EDID (**HDMI Dummy Plug** hoặc **DisplayPort Dummy Plug**, chi phí rất thấp) vào cổng trống thứ 3 trên card RTX 4060.
   - Driver chính hãng **NVIDIA GeForce Game Ready / Studio Driver** (đã có chứng nhận WHQL 100%) tự động nhận diện đây là một màn hình vật lý thứ 3 hoàn toàn tự nhiên ở tầng phần cứng GPU.
2. **Mức độ tương thích với Source Code WiredScreen hiện tại**:
   - **Tương thích ngay lập tức (Zero Code Disruption)**: Màn hình thứ 3 từ Dummy Plug được `ExistingDisplayProvider` nhận diện y hệt như **Level 4 (Màn hình phụ vật lý)** đã được người dùng nghiệm thu thành công, thu hình trực tiếp bằng `DxgiDesktopDuplicationCapture` + ghép con trỏ chuột phần cứng + mã hóa phần cứng `NVENC` + truyền qua cáp USB sang Galaxy Tab A9!
   - **Không cần cài bất kỳ Virtual Display Driver bên thứ ba nào**, miễn nhiễm 100% với lỗi `WUDFVerifierFailure` (Issue `#531`), vấn đề Named Pipe DACL hay xung đột Anti-Cheat.
3. **Lưu ý nhỏ về độ phân giải `1340 x 800` trên Dummy Plug & Thay đổi cần thiết**:
   - Hầu hết Dummy Plug thương mại có sẵn EDID chuẩn 16:9/16:10 (`1280 x 800 @ 60 Hz`, `1280 x 720 @ 60 Hz`, `1920 x 1080 @ 60 Hz`).
   - Người dùng có thể dùng ngay `1280 x 800 @ 60 Hz` (rất sát tỷ lệ `1340 x 800` của Tab A9, được `BgraToNv12Converter` căn giữa sắc nét), hoặc tạo **Custom Resolution `1340 x 800 @ 60 Hz`** ngay trong **NVIDIA Control Panel** chính hãng của RTX 4060 mà không cần công cụ ngoài.
   - Rủi ro duy nhất: Nếu rút cáp USB tablet mà vẫn cắm Dummy Plug trên PC, Windows vẫn giữ màn hình thứ 3 mở rộng (người dùng chỉ cần rút Dummy Plug hoặc nhấn `Win + P` / tắt màn số 3 trong Windows Display Settings khi không dùng tablet).

---

## 3. Ý nghĩa 10 Trạng thái Sẵn sàng Level 5 trên Giao diện WiredScreen Host

Giao diện `WiredScreen Host v0.4` hiển thị trung thực một trong 10 trạng thái sau dựa trên kiểm tra hệ thống thực tế:

1. **`Chưa có driver`**: Chưa cài `MttVDD` và chưa tìm thấy gói offline trong `.local/vendor/...`.
2. **`Chưa xác minh`**: Có tệp trong `.local/vendor/...` nhưng sai tên phiên bản, lệch SHA-256 hoặc chữ ký/catalog không hợp lệ.
3. **`Đã xác minh tính toàn vẹn`**: Chưa cài `MttVDD`, gói offline đã khớp 100% SHA-256 + Authenticode + Catalog và đã bật cờ phê duyệt.
4. **`Chưa được phê duyệt cài đặt`**: Gói offline đã khớp 100% SHA-256 + Authenticode + Catalog (`REVIEW_REQUIRED`), nhưng `installationApproved = false` (trạng thái chuẩn trên máy công ty).
5. **`Driver không tương thích`**: Phát hiện `MttVDD` trên máy nhưng phiên bản khác với bản đã khóa `26.12.3`.
6. **`Driver đã cài`**: Phát hiện node PnP `Root\MttVDD` phiên bản `26.12.3.x` nhưng chưa bật cờ phê duyệt trong cấu hình dự án.
7. **`Sẵn sàng tạo màn hình`**: Driver `26.12.3` đã cài, hoạt động tốt (`OK`), đã phê duyệt, sẵn sàng mở rộng màn hình thứ 3.
8. **`Màn hình ảo đang hoạt động`**: Màn hình ảo thứ 3 đã gắn vào Windows Desktop và sẵn sàng phát qua USB sang tablet.
9. **`Lỗi cấu hình`**: Node PnP `MttVDD` báo lỗi cấu hình trong Device Manager.
10. **`Cần khôi phục`**: Phát hiện lỗi `Code 43` (watchdog crash) hoặc mất màn hình vật lý — cần chạy quy trình khôi phục ngay.
