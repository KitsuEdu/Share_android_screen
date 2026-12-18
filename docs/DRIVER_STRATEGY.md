# Chiến lược và Đánh giá Virtual Display Driver (DRIVER_STRATEGY)

> **Trạng thái trên Máy văn phòng (Environment A):** Đã hoàn tất đánh giá nguồn chính thức và hiện thực hóa đầy đủ adapter `VirtualDisplayProvider` trong module `WiredScreen.Display`. Tuân thủ nghiêm nguyên tắc an toàn doanh nghiệp: **KHÔNG cài đặt driver hệ thống trên máy công ty**, đánh dấu trạng thái thực tế là **`UNVERIFIED (PENDING HOME TEST)`**.

---

## 1. Giải pháp Đề xuất Chính thức: `VirtualDrivers/Virtual-Display-Driver` (MttVDD)

Sau khi đối chiếu các yêu cầu kỹ thuật của Windows 11 (Secure Boot bật, không dùng Test Signing Mode, hỗ trợ độ phân giải lẻ `1340 x 800 @ 60 Hz` của Samsung Galaxy Tab A9, có thể điều khiển động từ C# và tương thích DXGI Desktop Duplication), giải pháp tốt nhất được chọn là:

| Hạng mục đánh giá | Thông tin kỹ thuật xác thực |
|---|---|
| **Tên dự án** | **Virtual Display Driver (VDD / MttVDD)** — thuộc tổ chức **VirtualDrivers** (MikeTheTech & zjoasan) |
| **Repository chính thức** | `https://github.com/VirtualDrivers/Virtual-Display-Driver` |
| **Phiên bản đối chiếu** | Nhánh phát hành `v24.12.x` – `v26.x` (kèm `Virtual Driver Control 2.0.x`, nền tảng **Microsoft IddCx 1.4+ / UMDF 2**) |
| **Giấy phép (License)** | **MIT License** (Mã nguồn mở rõ ràng, cho phép sử dụng cá nhân và tích hợp phần mềm tự do) |
| **Chữ ký số & Secure Boot** | Các bản release chính thức được ký số hợp lệ (thông qua **SignPath.io Foundation** / chứng thư tin cậy trên Windows 10/11 x64). **Không yêu cầu tắt Secure Boot** và **không cần bật Windows Test Signing Mode**. |
| **Hỗ trợ `1340 x 800 @ 60 Hz`** | **Có**. Khai báo trực tiếp thẻ `<resolution><width>1340</width><height>800</height><refresh_rate>60</refresh_rate></resolution>` trong `C:\VirtualDisplayDriver\vdd_settings.xml`. |
| **Khả năng Capture màn hình ảo** | Hoạt động ở tầng WDDM Indirect Display (`IddCx`), xuất hiện như một `IDXGIOutput` chuẩn trên GPU chính (NVIDIA RTX 4060 hoặc AMD Radeon) -> **`DxgiDesktopDuplicationCapture` của WiredScreen thu hình trực tiếp không cần sửa đổi**. |

---

## 2. Quy trình Kiểm tra Chữ ký, Cài đặt và Gỡ cài đặt (Dành cho PC ở nhà — Environment B)

### 2.1. Kiểm tra chữ ký số trước khi cài đặt
Trước khi cài bất kỳ gói driver nào tải từ trang GitHub Releases chính thức của `VirtualDrivers/Virtual-Display-Driver`, chạy lệnh PowerShell sau để xác minh chữ ký số hợp lệ (`Status == Valid`):

```powershell
Get-AuthenticodeSignature "C:\VirtualDisplayDriver\MttVDD.cat" | Format-List Status, StatusMessage, SignerCertificate
```

### 2.2. Phương thức cài đặt (Chỉ thực hiện trên PC cá nhân ở nhà với quyền Admin)
- **Cách 1 (Khuyên dùng — Qua WinGet hoặc bộ cài chính thức)**:
  ```powershell
  winget install --id=VirtualDrivers.Virtual-Display-Driver -e
  ```
- **Cách 2 (Cài gói Driver-Only sạch qua `nefconw` / `pnputil`)**:
  1. Đặt tệp cấu hình `C:\VirtualDisplayDriver\vdd_settings.xml` (được tạo tự động bởi `VirtualDisplayProvider.GenerateTabA9VddSettingsXml()`).
  2. Nạp gói INF vào Driver Store và tạo node thiết bị ảo:
     ```powershell
     pnputil /add-driver "C:\VirtualDisplayDriver\MttVDD.inf" /install
     # Hoặc dùng công cụ đi kèm của gói release (nefconw.exe --create-device-node ... --install-driver)
     ```

### 2.3. Phương thức gỡ cài đặt sạch sẽ
1. Đưa số lượng màn hình ảo về `0` hoặc gỡ thiết bị trong Device Manager (`Display adapters -> Virtual Display Driver`).
2. Xóa gói driver khỏi Windows Driver Store:
   ```powershell
   pnputil /enum-drivers | Select-String -Context 2,4 "MttVDD"
   pnputil /delete-driver oemXX.inf /uninstall /force
   ```
3. Xóa thư mục cấu hình `C:\VirtualDisplayDriver`. Toàn bộ hệ thống trở về nguyên trạng 100%.

---

## 3. Cơ chế Điều khiển từ Ứng dụng Windows (`WiredScreen.Display`)

Module [VirtualDisplayProvider.cs](../windows/WiredScreen.Display/VirtualDisplayProvider.cs) đã triển khai sẵn 3 chức năng thực tế:

1. **`InspectDriverStatus()`**: Kiểm tra sự hiện diện thực tế của `C:\VirtualDisplayDriver\vdd_settings.xml` và Named Pipe `\\.\pipe\MTTVirtualDisplayPipe`. Nếu chưa cài (như trên máy công ty hiện tại), báo rõ trạng thái `UNVERIFIED` và khóa mục chọn màn hình ảo kèm lý do minh bạch trên giao diện.
2. **`GenerateTabA9VddSettingsXml()`**: Sinh cấu hình XML chuẩn chứa sẵn độ phân giải `1340 x 800 @ 60 Hz` (Galaxy Tab A9), `1280 x 800 @ 60 Hz`, `1920 x 1200 @ 60 Hz` và `2304 x 1440 @ 60 Hz` (Galaxy Tab S9 FE) kèm `HardwareCursor = true`.
3. **`TrySendPipeCommandAsync(command)`**: Giao tiếp bất đồng bộ qua Named Pipe `\\.\pipe\MTTVirtualDisplayPipe` để gửi lệnh điều khiển động (`setmonitorcount 1`, `reload`, hoặc `setmonitorcount 0` khi ngắt kết nối để Windows tự động thu hồi mọi cửa sổ đang nằm trên tablet về lại màn hình chính).

---

## 4. Rủi ro Tương thích & Phương án Dự phòng

- **Rủi ro**: Một số trò chơi có Anti-Cheat cấp nhân hoặc trình phát DRM (`ProtectedContent`) có thể từ chối chạy khi phát hiện adapter `IddCx`, hoặc Windows giữ nhớ vị trí cửa sổ cũ trên màn hình ảo nếu rút cáp đột ngột mà không gỡ màn hình ảo.
- **Giảm thiểu**: Tự động gửi lệnh tắt màn hình ảo khi ngắt kết nối USB; đồng thời luôn giữ phương án dự phòng phần cứng **HDMI / DisplayPort Dummy Plug (~70.000 VNĐ)** cắm vào cổng dư của card **RTX 4060** ở nhà (hoạt động với `ExistingDisplayProvider` + `DxgiDesktopDuplicationCapture` mà không cần cài bất kỳ phần mềm driver nào).
