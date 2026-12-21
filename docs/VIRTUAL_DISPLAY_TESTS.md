# Task 14C — Ma trận kiểm thử

Môi trường live: Windows 11 AMD, MttVDD 25.7.23 và Galaxy Tab S9 FE. Các trường hợp ngoài phạm vi môi trường được ghi riêng.

| Mã | Kịch bản | Kết quả |
|---|---|---|
| T01 | MttVDD active | **LIVE CCD PASSED** — PnP, CCD và DXGI trùng đúng một target |
| T02 | MttVDD inactive | **LIVE CCD PASSED** — inactive target còn available sau khi tắt |
| T03 | Liên kết | **LIVE CCD PASSED** — chọn và xác nhận target trên UI alpha |
| T04 | Không nhận nhầm màn hình vật lý | **LIVE CCD PASSED** — hai màn hình vật lý không xuất hiện trong danh sách target MttVDD |
| T05 | Primary | **AUTOMATED TEST PASSED** — từ chối |
| T06 | Ambiguous hoặc trùng EDID | **AUTOMATED TEST PASSED** — từ chối nhiều kết quả và target thay thế |
| T07 | Strict disable | **SDC_VALIDATE PASSED** — Win32 0 |
| T08 | Strict enable | **SDC_VALIDATE PASSED** — Win32 0 trên dữ liệu mô phỏng và trạng thái inactive thật |
| T09 | Dry run | **SDC_VALIDATE PASSED** — so sánh CCD trước/sau không đổi |
| T10 | Live disable | **LIVE CCD PASSED** |
| T11 | Live enable | **LIVE CCD PASSED** |
| T12 | Màn hình vật lý | **LIVE CCD PASSED** — mode, vị trí, rotation, primary khớp baseline |
| T13 | Capture sau khi bật lại | **LIVE STREAMING PASSED** — DXGI thu được khung hợp lệ từ target |
| T14 | Android nhận hình | **LIVE STREAMING PASSED** — Android báo render |
| T15 | Direct Touch | **LIVE STREAMING PASSED** — chạm giữa viewport Android tới tâm cửa sổ kiểm thử Windows (960, 540) |
| T16 | Cursor overlay | **PENDING USER VERIFICATION** — Host ghi nhận Independent Cursor 48 Hz. Chưa xác nhận hình overlay thực tế trên tablet trong Task 14C |
| T17 | One-click | **LIVE STREAMING PASSED** — một lệnh trình chiếu thiết lập USB, xác thực và phát |
| T18 | Auto presentation khi cắm USB | **PENDING USER VERIFICATION** — chưa bật trust trên thiết bị thật |
| T19 | USB Grace Period | **AUTOMATED TEST PASSED** cho timer dùng chung; **PENDING USER VERIFICATION** với rút/cắm cáp và lifecycle MttVDD thực tế |
| T20 | Manual Stop | **LIVE STREAMING PASSED** — dừng qua UI; các policy topology được test live riêng ở backend |
| T21 | App Exit | **LIVE STREAMING PASSED** — thoát sạch từ phiên đang phát, giải phóng transport, topology giữ nguyên theo RestorePreSession |
| T22 | Recovery sau lỗi | **LIVE CCD PASSED** cho lưu/đọc checksum và khôi phục thực tế sau thao tác CCD; **PENDING USER VERIFICATION** cho crash giữa phiên |
| T23 | TwinDesk xuất hiện lại | **PENDING USER VERIFICATION** — có chặn theo tiến trình, không mở lại TwinDesk vì có thể tác động driver |
| T24 | Driver biến mất ngoài dự kiến | **AUTOMATED TEST PASSED** cho binding mất/đổi target; **BLOCKED** cho mô phỏng bằng thay đổi driver thật |
| T25 | Máy không có MttVDD | **PENDING USER VERIFICATION** — cần máy không có driver, không gỡ driver đang chạy để kiểm tra |
| T26 | UGREEN | **LIVE CCD PASSED** cho việc giữ nguyên các path vật lý và dữ liệu production; **PENDING USER VERIFICATION** trên bộ UGREEN chuyên biệt |
| T27 | Settings production | **PASS** — hash settings/profile được so lại và khớp |
| T28 | 60 Hz và 244 Hz | **LIVE CCD PASSED**, **LIVE STREAMING PASSED** — xem số đo ngắn trong báo cáo nghiên cứu |
| T29 | Binding | **PASS** — lưu binding trong LocalAppData experimental và đọc lại khi mở alpha |
| T30 | Regression | **AUTOMATED TEST PASSED** — Windows 133/133; Android assembleDebug và 6/6 test Debug. Android Release không được build để thay bản đã ký |

RestorePreSession, DisableVirtualDisplay, KeepAlwaysActive đã chạy qua một vòng live CCD riêng. Các thao tác cần quyền người dùng và phải giữ nguyên máy được báo riêng, không suy ra từ dry run.
