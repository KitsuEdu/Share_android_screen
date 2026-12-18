# Tích hợp Quản lý Phiên bản Cố định — Virtual Display Driver (`MttVDD`)

Thư mục này lưu trữ **metadata khóa phiên bản, bảng băm toàn vẹn, giấy phép và tài liệu kiểm tra bảo mật** cho trình điều khiển màn hình ảo bên thứ ba dùng ở **Level 5 (Extend Display)**.

## Nguyên tắc Bắt buộc

1. **Không chứa binary bên thứ ba trong Git**: Mọi tệp `.zip`, `.dll`, `.cat`, `.inf` giải nén và source snapshot C++ của bên thứ ba chỉ được đặt trong thư mục cục bộ không theo dõi Git:
   - `.local/vendor/virtual-display-driver/26.12.3/package/VirtualDisplayDriver-x64.Driver.Only.zip`
   - `.local/vendor/virtual-display-driver/26.12.3/extracted/`
   - `.local/vendor/virtual-display-driver/26.12.3/source/` (checkout cố định commit `baae153a41ab5f2fae47a29268456116ecc12599`, không cấu hình tự động kéo upstream)
   - `.local/vendor/virtual-display-driver/26.12.3/verification/`
2. **Version Pinning tuyệt đối**:
   - Phiên bản khóa: **`26.12.3`** (`DriverVer = 12/03/2026,26.12.3.103`).
   - Full Commit SHA: **`baae153a41ab5f2fae47a29268456116ecc12599`**.
   - Không tự động tải bản mới (`latest`), không tự động cập nhật, không tự động cài đặt.
3. **Phân tách Xác minh (Verification) và Phê duyệt (Approval)**:
   - Ngay cả khi `scripts/diagnostics/verify-vdd-package.ps1` xác nhận khớp SHA-256 + Authenticode + Catalog, trường `"installationApproved"` trong `VERSION.lock.json` mặc định giữ là **`false`** cho tới khi người dùng chủ động phê duyệt trên **PC cá nhân ở nhà**.
   - **Trên máy tính công ty (Environment A)**: Chính sách cố định là **`REJECTED`** — tuyệt đối không cài đặt hoặc kích hoạt driver.

## Danh mục Tệp trong Thư mục Này

- `VERSION.lock.json`: Tệp khóa phiên bản, commit SHA, SHA-256, chứng thư số, danh sách lỗi đã biết và điều kiện bắt buộc.
- `SHA256SUMS.txt`: Bảng đối chiếu SHA-256 của gói nén và từng tệp thành phần, phân biệt rõ hash tự tính với metadata từ nhà phát hành.
- `LICENSE`: Giấy phép MIT nguyên bản được kiểm chứng từ commit `baae153a41ab5f2fae47a29268456116ecc12599`.
- `SECURITY_REVIEW.md`: Báo cáo đối chiếu mã nguồn & kiểm chứng độc lập (Named Pipe DACL, Issue `#531`, commit `e0fc5ef`, commit `99ff2c3`, chữ ký SignPath).
- `INSTALLATION.md`: Quy trình cài đặt thủ công an toàn gói offline `Driver.Only` trên máy cá nhân ở nhà.
- `RECOVERY.md`: Quy trình sao lưu topology 2 màn hình vật lý và khôi phục khẩn cấp khi gặp lỗi màn hình ảo.
