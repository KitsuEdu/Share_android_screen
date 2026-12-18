# Hướng dẫn Cài đặt Thủ công An toàn — Virtual Display Driver `26.12.3` (Chỉ dành cho PC Cá nhân ở Nhà)

> **CẢNH BÁO QUAN TRỌNG:**
> - **TUYỆT ĐỐI KHÔNG** thực hiện quy trình này trên máy tính công ty (Environment A).
> - WiredScreen **không bao giờ tự động cài đặt driver**. Mọi bước cài đặt trên máy cá nhân ở nhà (Environment B: Core i5-12400F + RTX 4060) đều do người dùng chủ động kiểm tra và thực hiện.

---

## 1. Điều kiện Tiên quyết Bắt buộc (Pre-flight Checklist)

Trước khi cài đặt trên máy ở nhà, phải hoàn thành đủ 4 điều kiện sau:

1. **Đã sao chép gói offline đã kiểm tra** `VirtualDisplayDriver-x64.Driver.Only.zip` vào đường dẫn cục bộ của dự án:
   ```text
   .local\vendor\virtual-display-driver\26.12.3\package\VirtualDisplayDriver-x64.Driver.Only.zip
   ```
2. **Chạy script xác minh tính toàn vẹn & chữ ký số**:
   ```powershell
   powershell -ExecutionPolicy Bypass -File "scripts\diagnostics\verify-vdd-package.ps1"
   ```
   - Kết quả kiểm tra SHA-256 phải khớp `9238068c6288e05445381e7bfb111d71e1a554d44f5f9293d5156d181c83c066`.
   - Chữ ký `MttVDD.cat` & `MttVDD.dll` phải `Valid` (Thumbprint `3CF8CF26D8BA266C3A483AB7D26D4A818E317D76`, `SignPath Foundation`) và `CatalogVerified = True`.
3. **Lưu Snapshot cấu hình 2 màn hình vật lý hiện tại** (không cần quyền Admin):
   - Mở `WiredScreen Host` -> nhấn nút **"Lưu Snapshot Màn hình"** (hoặc chạy `powershell -ExecutionPolicy Bypass -File "scripts\recovery\recover-display.ps1" -SaveSnapshot`).
   - Đảm bảo tệp snapshot đã được lưu thành công trong `.local\display-snapshots\`.
4. **Cập nhật trạng thái phê duyệt chủ động trên máy ở nhà**:
   - Chỉ trên máy ở nhà, nếu bạn đồng ý cài đặt sau khi đọc `SECURITY_REVIEW.md`, đổi `"installationApproved": true` trong tệp cục bộ hoặc xác nhận cài thủ công theo các bước dưới đây.

---

## 2. Chuẩn bị Tệp Cấu hình Tối giản (`C:\VirtualDisplayDriver\vdd_settings.xml`)

Để phòng tránh lỗi giới hạn mode (`99ff2c3`) và giảm thiểu thời gian khởi tạo swapchain (`Issue #531`), tạo thư mục `C:\VirtualDisplayDriver` và chỉ đặt cấu hình tối giản 1 màn hình ảo SDR 60 Hz cho **Samsung Galaxy Tab A9 (`1340 x 800 @ 60 Hz`)** cùng 3 mức fallback chuẩn:

- Trong `WiredScreen Host`, bạn có thể xuất cấu hình chuẩn qua chức năng tạo XML tối giản hoặc lưu nội dung sau vào `C:\VirtualDisplayDriver\vdd_settings.xml`:

```xml
<?xml version="1.0" encoding="utf-8"?>
<vdd_settings>
  <monitors>
    <count>1</count>
  </monitors>
  <gpu>
    <friendlyname>default</friendlyname>
  </gpu>
  <global>
    <g_refresh_rate>60</g_refresh_rate>
  </global>
  <resolutions>
    <resolution>
      <width>1340</width>
      <height>800</height>
      <refresh_rate>60</refresh_rate>
    </resolution>
    <resolution>
      <width>1280</width>
      <height>800</height>
      <refresh_rate>60</refresh_rate>
    </resolution>
    <resolution>
      <width>1280</width>
      <height>720</height>
      <refresh_rate>60</refresh_rate>
    </resolution>
    <resolution>
      <width>1920</width>
      <height>1080</height>
      <refresh_rate>60</refresh_rate>
    </resolution>
  </resolutions>
  <logging>
    <SendLogsThroughPipe>false</SendLogsThroughPipe>
    <logging>false</logging>
    <debuglogging>false</debuglogging>
  </logging>
  <colour>
    <SDR10bit>false</SDR10bit>
    <HDRPlus>false</HDRPlus>
    <ColourFormat>RGB</ColourFormat>
  </colour>
  <cursor>
    <HardwareCursor>true</HardwareCursor>
    <CursorMaxX>128</CursorMaxX>
    <CursorMaxY>128</CursorMaxY>
    <AlphaCursorSupport>true</AlphaCursorSupport>
  </cursor>
  <edid>
    <CustomEdid>false</CustomEdid>
    <CustomDisplayId>false</CustomDisplayId>
    <PreventSpoof>false</PreventSpoof>
    <EdidCeaOverride>false</EdidCeaOverride>
  </edid>
  <iddcx>
    <D3D12SwapChain>false</D3D12SwapChain>
    <VirtualI2c>false</VirtualI2c>
    <StaticDesktopReencodeFrameCount>0</StaticDesktopReencodeFrameCount>
  </iddcx>
</vdd_settings>
```

> **Lưu ý kỹ thuật**: Đặt `<D3D12SwapChain>false</D3D12SwapChain>` và `<SendLogsThroughPipe>false</SendLogsThroughPipe>` để buộc driver dùng đường ống D3D11 ổn định lâu năm và giảm bề mặt trao đổi qua Named Pipe.

---

## 3. Cài đặt Thủ công Gói `Driver.Only` (Trên PC ở Nhà)

**Không cài** `VirtualDriverControl-2.0.1-x64.exe` và **không cài** `Virtual Audio Driver`.

1. Giải nén 3 tệp đã xác minh (`MttVDD.inf`, `MttVDD.cat`, `MttVDD.dll`) từ `.local\vendor\virtual-display-driver\26.12.3\extracted\` ra một thư mục tạm sạch.
2. Mở **Device Manager** (`devmgmt.msc`) trên PC ở nhà:
   - Chọn tên máy tính ở dòng trên cùng -> menu **Action** -> **Add legacy hardware**.
   - Chọn **Next** -> **Install the hardware that I manually select from a list (Advanced)** -> **Next**.
   - Chọn nhóm **Display adapters** -> **Next** -> nhấn **Have Disk...**.
   - Trỏ tới đúng tệp `MttVDD.inf` vừa xác minh -> chọn **Virtual Display Driver** (`Hardware ID: Root\MttVDD`) -> hoàn tất.
3. Mở **Windows Settings -> System -> Display**:
   - Kiểm tra 2 màn hình vật lý vẫn giữ nguyên độ phân giải và màn hình chính (`Make this my main display`) không thay đổi.
   - Đảm bảo màn hình thứ 3 (`Virtual Display`) ở chế độ **Extend desktop to this display** với độ phân giải **`1340 x 800 @ 60 Hz`**.
   - **Tuyệt đối không chọn** *"Show only on 3"* (chỉ hiển thị trên màn hình ảo).
4. Trong `WiredScreen Host`, nhấn **"Làm mới màn hình"**, chọn nguồn **`Màn hình ảo (Level 5)`** và nhấn **"2. Bắt đầu phát hình"**.
