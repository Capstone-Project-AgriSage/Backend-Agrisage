# Kiểm tra code mới sau pull

Chỉ Local; không commit/push, không ghi Dev/Supabase/Production, không giao dịch tiền thật. Giữ nguyên 5 quyết định nghiệp vụ và baseline Golden chưa được phê duyệt.

| Repository | HEAD trước | HEAD sau | Cập nhật |
|---|---|---|---|
| Backend-Agrisage | `89c9139` | `2770726` | Fast-forward 3 commit |
| Management-Webs | `08fd17b` | `3ffe997` | Fast-forward 3 commit |
| Farmer-Web | `c81d58b` | `c81d58b` | Đã mới nhất |
| Farmer-Mobile | `bac5669` | `bac5669` | Đã mới nhất |

Sao lưu trước cập nhật: `.runlogs/pull-review/*-local-before.zip`, `*-before.patch`, `before.json`. Không stash/reset/commit. Hash của toàn bộ 685 file Local trước pull được xác minh giữ nguyên sau fast-forward (`pull-preservation-verified.json`). Các cập nhật upstream không trùng file Local.

## Phạm vi review

- Backend: `AuthChallengeService` yêu cầu email đã xác minh trước khi tạo yêu cầu reset; kiểm tra lại dưới user lock. Tài khoản không tìm thấy/email chưa xác minh đều không tạo challenge hoặc gửi thư. Luồng SMS, phản hồi ẩn danh và reset dùng một lần giữ nguyên. Upstream thêm test PostgreSQL cho email chưa xác minh, SMS và email đã xác minh.
- Management: `InvoiceEmailPanel` ẩn form gửi email cho hóa đơn khách lẻ; giữ tải/in PDF và lịch sử cũ khi có. Khách đăng ký vẫn có kiểm tra quyền, trạng thái gửi, request ID và lịch sử. Đây là giới hạn UI trong commit mới; không kết luận API cấm gửi cho khách lẻ vì upstream không đổi backend hóa đơn.
- Farmer Web/Mobile: không có commit mới; giữ cây audit Local hiện có.

## Bằng chứng sau pull

- Backend Build: đạt 0 lỗi, 6 cảnh báo hiện có (`backend-build.log`).
- Backend Unit: 1.432 đạt, 0 lỗi, 0 bỏ qua (`backend-unit.log`, `unit.trx`).
- Management Type Check/Build/Lint: đạt; còn cảnh báo lint/chunk hiện có (`management-*.log`).
- Integration chung PostgreSQL Local: đang chạy, chưa kết luận (`integration.log`, `integration.trx` khi hoàn tất).
- Regression chung hai Web (API-intercepted browser fixtures, không gửi email thật): đang chạy; runner ghi từng mã thoát, không loại test presentation có assertion không cho đổi API so với HEAD (`web-after-pull-results.tsv`).

Chưa kết luận nghiệm thu tổng thể. Các kết quả trước pull không được gọi là kết quả của HEAD mới. Bốn test ngoài môi trường Local và Golden chưa duyệt tiếp tục theo ma trận audit trước.

## Lỗi phát hiện khi review code mới

Menu danh sách hóa đơn vẫn hiện “Gửi email” cho khách lẻ dù panel mới đã ẩn form. Đã sửa: API danh sách trả thêm `customerType` từ snapshot đã phát hành, FE chỉ hiện action gửi email cho `REGISTERED`. Snapshot cũ thiếu trường trả null và không mở action gửi; in/tải PDF vẫn có. Không đổi quy tắc API gửi email, không thêm cột/migration, không tải PDF trong danh sách và không thêm truy vấn cho từng dòng. Bộ đếm/phân trang vẫn chạy trước khi đọc snapshot của trang.

Bổ sung assertion loại khách ở test PostgreSQL hóa đơn và test browser cho menu khách lẻ. Fixture bộ test tổng hợp được bổ sung `/api/debt-accounts/summary` theo contract, giữ assertion chặn API không hỗ trợ. Bỏ một dòng trắng cuối file test gây lỗi `git diff --check`, không đổi logic.

Sau sửa này đã build lại và khởi chạy lại toàn bộ Integration/Web: `integration-final.log/.trx`, `web-final-results.tsv`, `backend-build-final.log`, `backend-unit-final.log`, `management-*-final.log`. Lượt sau pull đầu dừng trước khi xong vì source được sửa thêm; không ghép kết quả lượt đó với lượt cuối để gọi là regression chung đạt.

## Kết quả cuối sau pull và sửa bổ sung

Nguồn tổng hợp: `.runlogs/pull-review/results.json`. Source/test/config được ghi hash tại `source-state.json` và giữ nguyên trong lượt regression cuối. Cả 4 repository trùng `origin/main` (0 ahead/0 behind); phần audit bổ sung vẫn là thay đổi Local chưa commit. `git diff --check` cả 4 repo đạt.

| Phạm vi | Môi trường | Trạng thái | Bằng chứng |
|---|---|---|---|
| Backend Build | Local Release, output riêng | Đạt: 0 lỗi, 6 cảnh báo hiện có | `backend-build-final.log` |
| Backend Unit | Local | Đạt: 1.432, 0 lỗi/skip | `backend-unit-final.log`, `unit-final.trx` |
| Backend Integration chung | Hai PostgreSQL loopback, fixture/schema riêng | Đạt: 2.090, 0 lỗi; 4 Bị chặn tách riêng; 17,1067 phút | `integration-final.log`, `integration-final.trx` |
| Reset email mới và snapshot loại khách hóa đơn | PostgreSQL Local | Đạt trong chính lượt chung trên | Các ca `AuthSecurityDatabaseTests`, `InvoiceDatabaseTests`, `InvoiceFilterDatabaseTests` |
| Management/POS Type Check, Build, Lint | Local | Đạt, còn cảnh báo hiện có | `management-*-final.log` |
| Farmer Web Type Check, Build, Lint | Local | Đạt, còn cảnh báo hiện có | `farmer-types.log`, `farmer-build.log`, `farmer-lint.log` |
| Regression hai Web (đủ 87 script) | Local Vite + browser/API fixtures | 86 Đạt, 1 Chưa đạt | `web-final-results.tsv`, từng log test |
| Hóa đơn: in/PDF, khách lẻ, email khách đăng ký, quyền đọc/gửi, retry | Browser/API fixtures, không gửi thư thật | Đạt cả bản sửa menu mới | `Management-Webs-test-counter-invoices.log` |
| Farmer Mobile Analyze | Local | Đạt, 0 issue | `mobile-analyze.log` |
| Farmer Mobile Unit đầy đủ | Local | Đạt: 1.051, 0 lỗi; 369 opt-in không tính đạt ở lượt này | `mobile-unit.jsonl`, `mobile-results.txt` |
| Farmer Mobile Live: 10 file | Backend mới, PostgreSQL Local; Storage loopback; payOS Simulated | Đạt: 127, 0 lỗi/skip | `live-results.tsv`, `live-*.jsonl` |
| Farmer Mobile Golden | Local, baseline chưa duyệt | Chưa đạt: 164 đạt, 78 lỗi so ảnh | `mobile-golden.jsonl` |
| Review 114 Before/After | Local | Hash cả 114 After trùng bộ đã review; baseline không đổi, chưa được duyệt | `results.json`, gallery audit trước |
| Android Build | Debug Local, main app, không kèm dart-define mật khẩu demo | Đạt | `mobile-build.log`, `mobile-build-results.txt`, SHA-256 trong `results.json` |
| Native UI E2E/đối soát nghiệp vụ trước pull | Local | Giữ bằng chứng cũ, chưa gọi là chạy lại toàn bộ UI trên HEAD mới | Audit continuation và `.runlogs/continue19/` |
| Storage provider thật (3 test) và đánh giá AI gán nhãn (1 test) | Môi trường ngoài điều kiện Local | Bị chặn, không thay bằng mock rồi tính đạt | Tên ca trong `results.json` |

Test `test-ui-presentation.mjs` thất bại ngay tại assertion cấm thay đổi các file API/hooks/utils so với HEAD. Cây audit được yêu cầu sửa API và không được commit, nên guard này không phù hợp phạm vi hiện tại. Giữ nguyên assertion và kết quả Chưa đạt; không sửa source nghiệp vụ hoặc vô hiệu assertion để ép xanh. Runner được đối chiếu đủ danh sách 87 script, không bỏ test và không ghép retry thành một lượt chung đạt.

369 test Mobile opt-in được tách khỏi số Unit: Live 127 và Golden 242 chạy riêng với trạng thái thực tế ở trên. Không coi 78 lỗi Golden là đã đạt. Người dùng đã quyết định “Chưa phê duyệt; giữ nguyên baseline”; không đề nghị lại và không cập nhật ảnh chuẩn.

Không kết luận nghiệm thu toàn hệ thống. Kiểm tra mới xác nhận code sau pull và bản sửa menu hóa đơn theo bằng chứng trên. Chưa chạy lại toàn bộ Native UI E2E/đối soát từng nghiệp vụ trên HEAD mới; không dùng kết quả cũ để lấp ô đó. Không cập nhật môi trường ngoài Local, không gửi email/SMS thật, không chuyển tiền thật, không commit/push, không sửa DOCX/Excel chính thức/SRS.
