# Báo cáo Đối chiếu & Kiểm chứng Bảo mật — Virtual Display Driver `26.12.3`

**Ngày đối chiếu**: `2026-12-18`  
**Đối tượng**: `https://github.com/VirtualDrivers/Virtual-Display-Driver`  
**Tag khóa**: `26.12.3`  
**Full Commit SHA**: `baae153a41ab5f2fae47a29268456116ecc12599`  
**Gói kiểm tra**: `VirtualDisplayDriver-x64.Driver.Only.zip` (`189,381` bytes)

---

## 1. Xác minh Nguồn gốc, Chữ ký Số & Catalog

1. **SHA-256 gói nén**:
   - Tính trực tiếp trên file tải về: `9238068c6288e05445381e7bfb111d71e1a554d44f5f9293d5156d181c83c066`.
   - Khớp 100% với trường `assets[].digest` trên GitHub Releases REST API của tag `26.12.3`.
   - *Lưu ý minh bạch*: Nhà phát hành không đăng tệp `SHA256SUMS.asc` ký GPG riêng ngoài GitHub Releases; do đó tính xác thực dựa trên chữ ký Authenticode của `MttVDD.cat` và `MttVDD.dll`.
2. **Chữ ký Authenticode & Chuỗi Chứng thư (`X509Chain`)**:
   - Cả `MttVDD.cat` và `MttVDD.dll` đều có chữ ký **Valid**:
     - **Subject**: `CN=SignPath Foundation, O=SignPath Foundation, L=Lewes, S=Delaware, C=US`
     - **Issuer**: `CN=GlobalSign GCC R45 CodeSigning CA 2020, O=GlobalSign nv-sa, C=BE`
     - **Root CA**: `CN=GlobalSign Code Signing Root R45, O=GlobalSign nv-sa, C=BE`
     - **Thumbprint**: `3CF8CF26D8BA266C3A483AB7D26D4A818E317D76`
     - **Hiệu lực**: `2024-12-17T11:24:26Z` -> `2027-09-07T17:23:55Z`
     - **Timestamp**: `CN=DigiCert SHA256 RSA4096 Timestamp Responder 2026 1`
3. **Liên kết Mật mã Catalog (`WinTrust / CryptCATAdmin`)**:
   - Đã kiểm tra thực tế bằng `CryptCATOpen` / `CryptCATEnumerateMember` và `CryptCATAdminCalcHashFromFileHandle2`:
     - `MttVDD.cat` chứa đúng 4 mục băm thành viên tương ứng với PE SHA-256 + PE SHA-1 của `MttVDD.dll` và File SHA-256 + File SHA-1 của `MttVDD.inf`.
     - Không có tệp thực thi `.exe` hay driver âm thanh nào ẩn bên trong gói `Driver.Only.zip` (chỉ có 4 tệp: `MttVDD.cat`, `MttVDD.dll`, `MttVDD.inf`, `vdd_settings.xml`).
4. **Trạng thái WHQL**:
   - **`NOT_WHQL_ATTESTED`**: Gói được ký bằng chứng thư Code Signing của SignPath Foundation (hợp lệ cho UMDF 2 user-mode driver chạy dưới `WUDFHost.exe` mà không cần tắt Secure Boot hay bật Test Signing), nhưng **chưa có chữ ký Microsoft Windows Hardware Compatibility Publisher (WHQL)**.

---

## 2. Đối chiếu Mã nguồn Thực tế tại Commit `baae153a41ab5f2fae47a29268456116ecc12599`

### 2.1. Phát hiện Bảo mật Quan trọng về Named Pipe `\\.\pipe\MTTVirtualDisplayPipe`
- Kiểm tra trực tiếp `Virtual Display Driver (HDR)/MttVDD/Driver.cpp` (dòng `2393–2435`):
  ```cpp
  const wchar_t* sddl = L"D:(A;;GA;;;WD)";
  ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, SDDL_REVISION_1, &sa.lpSecurityDescriptor, NULL);
  hPipe = CreateNamedPipeW(PIPE_NAME, PIPE_ACCESS_DUPLEX, ..., PIPE_UNLIMITED_INSTANCES, 512, 512, 0, &sa);
  ```
- **Đánh giá rủi ro**:
  - Biểu thức SDDL `D:(A;;GA;;;WD)` cấp quyền **`GA` (Generic All)** cho **`WD` (Everyone / World)** cùng với `PIPE_UNLIMITED_INSTANCES`.
  - Trong hàm `HandleClient(HANDLE hPipe)` (dòng `2180–2376`), chỉ duy nhất lệnh mới `SETREENCODECOUNT` (dòng `2363`) gọi `IsPipeClientAdministrator(hPipe)` để kiểm tra quyền Admin. Tất cả các lệnh thay đổi cấu hình và khởi động lại driver khác (`SETDISPLAYCOUNT`, `SETGPU`, `LOGGING`, `LOG_DEBUG`, `HDRPLUS`, `SDR10`, `CUSTOMEDID`, `HARDWARECURSOR`) **không kiểm tra `IsPipeClientAdministrator`** — bất kỳ tiến trình quyền thấp nào trên cùng máy cũng có thể gửi lệnh ghi vào `vdd_settings.xml` hoặc ép `ReloadDriver`.
- **Biện pháp bảo vệ trong WiredScreen**:
  - Đặt `"namedPipeControlApproved": false` trong `VERSION.lock.json`.
  - **Đã gỡ bỏ hoàn toàn mã kết nối/gửi lệnh qua `MTTVirtualDisplayPipe` khỏi `VirtualDisplayProvider.cs`**. WiredScreen chỉ đọc trạng thái thiết bị qua PnP / Windows CCD (`QueryDisplayConfig`) và quản lý bố cục màn hình qua API chính thức của Windows.

### 2.2. Đối chiếu Issue `#531` và các Commit sau `26.12.3` (`e0fc5ef`, `99ff2c3`)
- Tag `26.12.3` là bản release mới nhất trên GitHub Releases tính đến thời điểm kiểm tra (`2026-12-03T04:17:19Z`, chưa có bản release chính thức mới hơn trên trang Releases).
- Tuy nhiên, trên nhánh chính của upstream sau thời điểm phát hành `26.12.3` khoảng 6–7 giờ có các commit sửa lỗi quan trọng **chưa nằm trong gói binary đã ký `26.12.3`**:
  1. **Issue `#531` & Commit `e0fc5effefc23bf79b1b9f61123b3fc42e9397ba` (`2026-12-03T10:39:32Z`)**:
     - *Nội dung*: `Keep swap-chain setup and cleanup off IddCx callbacks`.
     - *Bằng chứng trong `26.12.3` (`baae153`)*: `AssignSwapChain` (dòng `3977`) gọi `GetOrCreateDevice(RenderAdapter)` khởi tạo D3D và hủy `previousProcessor` ngay bên trong callback của IddCx; nếu thao tác chuyển chế độ (đặc biệt khi dùng chế độ *"Second screen only"* làm tắt màn hình vật lý) kéo dài quá ~5 giây, watchdog của IddCx sẽ đánh lỗi `WUDFVerifierFailure (0x10f / 0x10e)`, tắt `WUDFHost.exe` và có thể để màn hình vật lý bị đen.
  2. **Commit `99ff2c3b5e3bbb7d98f0f38f5553fe50cc126ae8` (`2026-12-03T11:01:08Z`)**:
     - *Nội dung*: `Keep configured modes within the IddCx monitor limit`.
     - *Bằng chứng trong `26.12.3` (`baae153`)*: `VirtualDisplayDriverMonitorQueryModes` (dòng `4270`) nhân toàn bộ danh sách `<resolutions>` với `<g_refresh_rate>` mà chưa cắt ngưỡng trần bộ đệm mode của IddCx nếu người dùng khai báo quá nhiều độ phân giải/tần số quét.
- **Chính sách xử lý**:
  - Theo quy tắc Version Pinning, **không tự ý kéo nhánh `master` chưa phát hành/chưa ký số** để tự biên dịch driver.
  - Giữ cố định gói đã ký `26.12.3` nhưng áp dụng **điều kiện vận hành an toàn nghiêm ngặt**:
    1. Cấu hình `vdd_settings.xml` tối giản chỉ gồm **1 tần số quét `60 Hz`** và **4 độ phân giải SDR** (`1340x800`, `1280x800`, `1280x720`, `1920x1080`) -> tổng số target modes cực nhỏ, không bao giờ chạm giới hạn của commit `99ff2c3`.
    2. Chỉ sử dụng chế độ **Extend Desktop** bên cạnh 2 màn hình vật lý sẵn có; **tuyệt đối không chuyển sang chế độ chỉ dùng màn hình ảo (*Second screen only*)** và **bắt buộc chụp Snapshot topology 2 màn hình vật lý** trước khi bật màn hình ảo để `recover-display.ps1` khôi phục tức thì nếu cần.

---

## 3. Kết luận Phân loại Theo Môi trường

| Môi trường | Phán quyết | Lý do kỹ thuật & Chính sách |
|---|---|---|
| **Máy tính công ty (Environment A)** | **`REJECTED`** | Không cài driver bên thứ ba chưa có chứng nhận WHQL, có Named Pipe `D:(A;;GA;;;WD)` mở quyền Everyone và chưa chứa bản vá watchdog `e0fc5ef`. Chỉ cho phép dùng Level 1–4 hoặc giải pháp phần cứng Dummy Plug nếu được phép. |
| **Máy cá nhân ở nhà (Environment B)** | **`APPROVE WITH CONDITIONS`** | Chỉ cài gói `Driver.Only` offline sau khi `verify-vdd-package.ps1` xác nhận hash + chữ ký `SignPath Foundation`, đã tạo bản sao lưu 2 màn hình vật lý, dùng `vdd_settings.xml` tối giản 4 mode 60Hz SDR và không cài `VirtualDriverControl` hay `Virtual Audio Driver`. |
