# Chính sách Bảo mật Dependency & Kiểm soát Thành phần Bên Thứ Ba (`DEPENDENCY_SECURITY`)

Tài liệu này quy định các nguyên tắc bảo mật bắt buộc đối với toàn bộ thư viện, công cụ và trình điều khiển hệ thống bên thứ ba trong dự án **WiredScreen**.

---

## 1. Các Nguyên tắc Cốt lõi

1. **Không Tự động Cập nhật / Không Tự động Tải xuống**:
   - Ứng dụng Windows (`WiredScreen.App`) và ứng dụng Android (`com.wiredscreen.client`) hoạt động **100% offline** trong lúc vận hành.
   - Cấm tuyệt đối mọi hành vi tự tải xuống driver, installer hoặc DLL khi mở ứng dụng (`automaticDownload = false`, `automaticUpdate = false`).
2. **Phân tách Xác minh Toàn vẹn (`Verification`) và Phê duyệt Cài đặt (`Approval`)**:
   - **Verification**: Xác nhận toán học rằng tệp nhị phân chưa bị sửa đổi (khớp SHA-256 đã khóa), có chữ ký số Authenticode hợp lệ với chuỗi chứng thư tin cậy, và toàn bộ tệp thành phần (`INF`, `DLL`) nằm trong danh mục chữ ký số (`CAT`).
   - **Approval**: Quyết định quản trị cho phép cài đặt thành phần đó lên một môi trường cụ thể sau khi đã đánh giá mã nguồn, quyền truy cập IPC (Named Pipe / IOCTL), rủi ro ổn định (watchdog) và chính sách tổ chức.
   - Một gói đạt `VERIFIED` về mặt mật mã vẫn trả về `REVIEW_REQUIRED` và bị khóa cài đặt khi `"installationApproved": false`.
3. **Không Thực thi Mã Bên Thứ Ba Chưa Kiểm chứng**:
   - Không tích hợp, không cài đặt và không chạy các trình quản lý GUI đóng gói lớn của bên thứ ba (như `VirtualDriverControl-2.0.1-x64.exe` ~111 MB) hoặc driver âm thanh không cần thiết (`VirtualAudioDriver`).
   - Chỉ sử dụng gói tối thiểu `VirtualDisplayDriver-x64.Driver.Only.zip` (`189 KB`) gồm `MttVDD.inf`, `MttVDD.cat`, `MttVDD.dll` và tệp cấu hình văn bản `vdd_settings.xml`.

---

## 2. Kết quả Kiểm toán Bảo mật Đối với `MttVDD` `26.12.3`

Đối chiếu trực tiếp mã nguồn tại commit `baae153a41ab5f2fae47a29268456116ecc12599`:

| Hạng mục kiểm tra | Kết quả thực tế | Biện pháp kiểm soát trong WiredScreen |
|---|---|---|
| **Telemetry / Kết nối mạng** | Không có winsock/winhttp/telemetry trong `MttVDD/Driver.cpp` | Duy trì gói `Driver.Only` offline hoàn toàn |
| **Chữ ký số & Catalog** | Hợp lệ (`SignPath Foundation`, GlobalSign GCC R45 CA, Thumbprint `3CF8CF26D8BA266C3A483AB7D26D4A818E317D76`), `MttVDD.cat` khớp PE SHA-256 của `MttVDD.dll` & `MttVDD.inf` | Bắt buộc chạy `scripts/diagnostics/verify-vdd-package.ps1` và `VddPackageVerifier` trước mọi thao tác chuẩn bị |
| **Chứng nhận WHQL** | `NOT_WHQL_ATTESTED` (UMDF2 user-mode driver chạy trong `WUDFHost.exe`, không chạy ở Ring 0 kernel) | **Từ chối cài trên máy công ty (`REJECTED`)**; chỉ cho phép cài thủ công có điều kiện trên máy cá nhân ở nhà |
| **Named Pipe `MTTVirtualDisplayPipe`** | `Driver.cpp:2399` tạo pipe với SDDL `D:(A;;GA;;;WD)` (cho phép `Everyone` ghi lệnh `SETDISPLAYCOUNT`, `SETGPU`, `ReloadDriver` không kiểm tra quyền Admin) | **Vô hiệu hóa hoàn toàn Named Pipe trong `VirtualDisplayProvider.cs`** (`namedPipeControlApproved = false`); tắt `SendLogsThroughPipe` trong XML |
| **Watchdog IddCx (`Issue #531`)** | `AssignSwapChain` trong `26.12.3` khởi tạo D3D bên trong callback IddCx (bản sửa `e0fc5ef` nằm sau tag `26.12.3`) | Cấm chuyển sang chế độ chỉ màn hình ảo (*Second screen only*); bắt buộc lưu Snapshot 2 màn hình vật lý trước khi bật |
| **Giới hạn số lượng Mode (`99ff2c3`)** | Bản sửa giới hạn trần số mode nằm sau tag `26.12.3` | Giới hạn cứng `vdd_settings.xml` chỉ gồm 4 độ phân giải SDR @ 1 tần số quét `60 Hz` |

---

## 3. Quy tắc Lưu trữ Kho Mã nguồn (Git Hygiene)

- **Được phép commit vào Git**: `VERSION.lock.json`, `SHA256SUMS.txt`, `LICENSE`, tài liệu đánh giá bảo mật, mã nguồn C# của WiredScreen và script PowerShell chỉ đọc/khôi phục.
- **Cấm tuyệt đối commit vào Git**: Tệp `.zip`, `.dll`, `.sys`, `.cat`, `.exe` bên thứ ba, thư mục `.local/`, bản sao mã nguồn upstream và các tệp `*.display-snapshot.json` chứa cấu hình màn hình riêng của từng máy.
