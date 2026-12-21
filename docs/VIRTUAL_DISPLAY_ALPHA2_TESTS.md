# Task 14C.1 — Nghiệm thu alpha.2

Môi trường kiểm thử Windows 11, AMD Radeon, Galaxy Tab S9 FE và MttVDD INF 11.30.4.434. Dùng executable alpha.2 trong worktree experimental, một Host duy nhất trên loopback. Nguồn kiểm thử là cửa sổ đồ họa tổng hợp trên target đã liên kết.

## Nguyên nhân và thay đổi

- Startup alpha.1 đọc phương thức và binding đã lưu nhưng nhánh refresh bỏ qua discovery ảo khi Host bận, không hẹn lại. Discovery còn dùng chung khóa với lệnh thao tác topology. Nếu chưa có binding, một ứng viên hợp lệ cũng không được chọn để hiển thị.
- Alpha.2 chạy discovery nền ngay khi startup và khi chuyển phương thức; gộp lượt query đang chạy và công bố kết quả sau khi resolve binding. Khi chỉ có một ứng viên hợp lệ, UI tự chọn để xem, còn quyền quản lý cần xác nhận riêng.
- Alpha.1 gọi BeginMttSession chỉ khi AutoManageVirtual bật. Công tắc chỉ tồn tại trong bộ nhớ tiến trình và stop policy không có trường lưu. Khi thiếu policy, đường phát mặc định dùng RestorePreSession. Nếu target đã active trước phiên, chính sách này giữ target active.
- Alpha.2 lưu lựa chọn quản lý, policy, tần số ưu tiên và thông số active gần nhất dưới WiredScreen-Experimental. Tần số ưu tiên gồm giữ mode hiện có hoặc 60 Hz ở độ phân giải hiện tại. Lần đầu đồng ý tự quản lý đề xuất Tắt màn hình ảo, hiển thị chính sách trước khi xác nhận và tôn trọng lựa chọn đã lưu. Nếu thiếu proof hợp lệ, bước xác nhận thực hiện round trip có snapshot/rollback.
- Proof được đánh giá lại theo danh tính, phiên bản driver, phiên Windows và topology. Thay đổi riêng tần số được kiểm tra strict trước khi tái dùng proof. Mọi apply tiếp tục validate và đối chiếu topology. Công tắc hiển thị hướng xử lý nếu bị khóa. Các nút chẩn đoán chuyển vào Tùy chọn nâng cao.

## Ma trận

| Mã | Kết quả |
|---|---|
| T01–T04 | **LIVE PASS** — startup tự hiện target đã liên kết ở cả active và inactive, không bấm Làm mới. |
| T05–T07 | **LIVE PASS** — mở lại giữ phương thức màn hình ảo, Auto Manage bật và Tắt màn hình ảo đang được chọn. |
| T08–T10 | **LIVE PASS** — một lần bấm từ inactive bật đúng target; Android xác nhận hiển thị; Dừng đưa đúng target về InactiveConnected; phát lại thành công. |
| T11–T12 | **PENDING ALPHA.2** — chưa rút/cắm cáp vật lý trong lượt kiểm thử. Người dùng đã xác nhận reconnect trong Alpha.1. |
| T13 | **LIVE PASS** — thoát an toàn khi đang phát. Listener USB đã giải phóng, target về inactive và hai màn hình vật lý giữ nguyên. |
| T14 | **LIVE PASS** — mở khay Windows, chọn Dừng trình chiếu trong menu alpha.2, rồi xác nhận target trở về InactiveConnected. |
| T15–T16 | **LIVE PASS** — không tự phát lại trong cửa sổ quan sát sau Manual Stop. Hai đường vật lý giữ nguyên danh tính, vị trí, mode, rotation và Primary. |
| T17 | **PASS cho cô lập dữ liệu** — profile/binding production và RC2 giữ nguyên. Phương thức Dummy Plug giữ qua restart khi chọn trên UI, rồi trở lại phương thức ảo để bàn giao. Chưa có UGREEN vật lý trong lượt này. |
| T18 | **PASS do người dùng báo cáo trên Alpha.1** — Direct Touch sau reconnect; chưa lặp phần cứng trên Alpha.2. |
| T19 | **LIVE PASS** — 5/5 chu kỳ qua UI, log Android và CCD thật. |
| T20 | **LIVE PASS** — 5/5 lần mở lại, mỗi lần có PID mới và UI tự hiện đúng lựa chọn khi target inactive. |

Bài kiểm thử dùng đúng nút trên UI, kiểm tra log khung hình đầu tiên do Android báo, rồi đọc topology Windows. Bài thử đầu dùng cờ nhận diện ảo chung để phân loại màn hình vật lý nên báo lệch danh sách khi target inactive. Đối chiếu lại theo monitor path của target đã liên kết cho thấy hai path vật lý không đổi. Năm chu kỳ nghiệm thu dùng cách đối chiếu theo monitor path.

Tần số ưu tiên 60 Hz đã được chọn trên UI, áp dụng từ target inactive và kiểm chứng bằng CCD cùng khung hình Android. Sau thử nghiệm, trả lựa chọn ưu tiên về Giữ tần số hiện tại cho lần nghiệm thu tiếp theo.

Regression Windows Release 133/133. Android assembleDebug và 6/6 test Debug. Driver, XML, RC2 và Android Release giữ nguyên.
