# Chính sách Khóa Phiên bản Trình điều khiển (`DRIVER_VERSION_PINNING`)

Tài liệu này mô tả cơ chế **Version Pinning** áp dụng cho trình điều khiển màn hình ảo dùng ở Level 5 của dự án **WiredScreen**.

---

## 1. Thông tin Phiên bản Đã Khóa Hiện tại

Toàn bộ thông số khóa nằm tại [VERSION.lock.json](../third-party/virtual-display-driver/VERSION.lock.json) và [SHA256SUMS.txt](../third-party/virtual-display-driver/SHA256SUMS.txt):

- **Tên thành phần**: `Virtual Display Driver` (`MttVDD` — IddCx UMDF2)
- **Repository chính thức**: `https://github.com/VirtualDrivers/Virtual-Display-Driver`
- **Tag phát hành đã khóa**: `26.12.3` (`DriverVer = 12/03/2026,26.12.3.103`)
- **Full Git Commit SHA (40 ký tự)**: `baae153a41ab5f2fae47a29268456116ecc12599`
- **Tên gói cố định**: `VirtualDisplayDriver-x64.Driver.Only.zip` (`189,381` bytes)
- **SHA-256 gói nén**: `9238068c6288e05445381e7bfb111d71e1a554d44f5f9293d5156d181c83c066`
- **Chứng thư ký số**: `CN=SignPath Foundation, O=SignPath Foundation, L=Lewes, S=Delaware, C=US` (`Thumbprint: 3CF8CF26D8BA266C3A483AB7D26D4A818E317D76`)

---

## 2. Phân biệt Minh bạch Nguồn gốc Checksum

1. **Hash tự tính cục bộ**: `9238068c6288e05445381e7bfb111d71e1a554d44f5f9293d5156d181c83c066` (tính bằng SHA-256 trên tệp tải trực tiếp từ release tag `26.12.3`).
2. **Metadata từ GitHub Releases REST API**: Trường `assets[].digest` của `VirtualDisplayDriver-x64.Driver.Only.zip` công bố `sha256:9238068c6288e05445381e7bfb111d71e1a554d44f5f9293d5156d181c83c066` (khớp 100%).
3. **Tệp checksum ký rời bởi tác giả**: Nhà phát hành **không** cung cấp tệp `SHA256SUMS.asc` ký GPG riêng. Do đó, WiredScreen không bao giờ coi một tệp là an toàn chỉ dựa vào SHA-256 mà bắt buộc xác thực đồng thời **chữ ký Authenticode của `MttVDD.cat` & `MttVDD.dll`** cùng **băm thành viên PE/INF bên trong `MttVDD.cat`**.

---

## 3. Ghi nhận Trạng thái Upstream Sau `26.12.3`

Tại thời điểm kiểm tra (`2026-12-18`):
- **Chưa có bản GitHub Release chính thức nào mới hơn `26.12.3`** (`26.12.3` là bản phát hành mới nhất, trước đó là `26.12.2` và `25.7.23`).
- Trên nhánh mặc định của upstream có 4 commit mới hơn `baae153` chưa đóng gói thành bản release đã ký số, đáng chú ý là:
  - `e0fc5effefc23bf79b1b9f61123b3fc42e9397ba`: *Keep swap-chain setup and cleanup off IddCx callbacks* (khắc phục lỗi watchdog Issue `#531`).
  - `99ff2c3b5e3bbb7d98f0f38f5553fe50cc126ae8`: *Keep configured modes within the IddCx monitor limit*.
  - `dc71c43...`: *Report completion statistics for indirect display frames*.
- **Quy tắc tuân thủ**: WiredScreen **không tự động kéo nhánh `master`**, **không tự động build binary chưa ký số** và **không tự nâng phiên bản**. Khi nhà phát hành tung ra bản release chính thức tiếp theo (ví dụ `26.12.4+`) đã được SignPath ký số và bao gồm `e0fc5ef` + `99ff2c3`, phiên bản đó phải trải qua một đợt kiểm tra bảo mật mới trước khi cập nhật `VERSION.lock.json`.

---

## 4. Quy trình Kiểm tra Bắt buộc (`verify-vdd-package.ps1`)

Chạy lệnh sau để kiểm tra gói cục bộ bất kỳ lúc nào (hoàn toàn chỉ đọc):

```powershell
powershell -ExecutionPolicy Bypass -File "scripts\diagnostics\verify-vdd-package.ps1"
```

Bảng mã phân loại đầu ra:
- `VERIFIED`: Khớp toàn bộ tên tệp, SHA-256, `DriverVer` INF, chữ ký Authenticode, thành viên Catalog và `installationApproved == true`.
- `REVIEW_REQUIRED`: Khớp 100% toàn vẹn mật mã & chữ ký/catalog nhưng `installationApproved == false` (trạng thái mặc định an toàn trong Git).
- `PACKAGE_MISSING`: Chưa chép gói offline vào `.local/vendor/virtual-display-driver/26.12.3/package/`.
- `VERSION_MISMATCH`: Sai tên tệp hoặc sai `DriverVer` trong `MttVDD.inf`.
- `HASH_MISMATCH`: Sai lệch SHA-256 so với `VERSION.lock.json`.
- `SIGNATURE_INVALID` / `SIGNATURE_UNKNOWN`: Chữ ký số bị hỏng, thiếu chữ ký hoặc sai Thumbprint chứng thư.
- `CATALOG_NOT_VERIFIED`: `MttVDD.dll` hoặc `MttVDD.inf` không khớp băm thành viên trong `MttVDD.cat`.
