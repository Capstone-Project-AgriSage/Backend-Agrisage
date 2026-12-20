# Tiếp tục audit Local AgriSage · 19/12/2026

Chưa nghiệm thu toàn bộ. Bằng chứng mới ở `D:/Capstone/.runlogs/continue19`; không cộng kết quả kế thừa vào các lượt chạy mới. Phạm vi: Backend-Agrisage, Management-Webs (gồm POS), Farmer-Web, Farmer-Mobile. Không commit/push, triển khai, giao dịch tiền thật hoặc sửa DOCX, Excel chính thức, SRS.

## Năm quyết định giữ nguyên

1. Lãi trong hạn theo tháng từ mốc nhận và lịch miễn đã chốt; quá hạn theo ngày trên gốc; chặn theo ngưỡng và ngoại lệ có quyền.
2. Một chuyến giao cho đơn CREDIT.
3. Trả hàng giảm tối đa gốc còn nợ, giữ lãi đã ghi.
4. Khả dụng trừ gốc, lãi đã ghi chưa thu và khoản giữ đang hoạt động.
5. Giữ cơ chế tạm dừng lãi kỳ khiếu nại hiện hành và cách xử lý thời gian xác minh.

## Regression chung: nguyên nhân và sửa

Lượt cũ `accept19/resume.trx`: 2.062 đạt, 27 lỗi, 4 chưa chạy. Các lỗi có cùng nhóm nguyên nhân thiếu fixture, không phải bằng chứng sai công thức lãi:

| Nhóm | Số lỗi | Nguyên nhân | Sửa |
|---|---:|---|---|
| DynamicPermissionDatabaseTests | 5 | `ActiveStore.GetIdAsync` đọc cửa hàng không tồn tại trong schema reference-only | Tạo cửa hàng trong transaction rollback của chính ca thử nếu chưa có |
| DelegatedCustomerPermissionDatabaseTests | 3 | Cùng phụ thuộc cửa hàng demo từ lượt khác | Cùng helper rollback; không seed cửa hàng dùng chung |
| CustomersDatabaseTests, ca lỗi sau SaveChanges | 1 | Đọc Admin có sẵn bằng FirstAsync, trong khi ca cần transaction do use case sở hữu | Schema Local riêng có reference seed, Admin, owner, staff; kiểm tra rollback trên kết nối khác |
| LotPackagingDatabaseTests | 18 | Đọc owner/staff/member trong schema riêng nhưng runner cũ chỉ tạo reference rows | Fixture theo lớp tự tạo schema, migrate, seed reference và tài khoản tối thiểu; hủy schema khi kết thúc |

Không vô hiệu assertion, không tắt cạnh tranh trong các test race, không sửa nghiệp vụ. Các ca reference seed tiếp tục chạy trên schema không có dữ liệu demo. Không chữa bằng cách seed một cửa hàng toàn cục làm sai ca kiểm tra schema trống.

**Lượt chung thứ nhất đã đạt 2.089/2.089 ca đủ điều kiện, 0 lỗi, 4 chưa chạy**, trong 22,48 phút: `integration-round1.log`, `integration-round1.trx`. Đủ 27 tên lỗi cũ nằm trong chính lượt này. Không ghép kết quả retry. Lượt đầu trước đó dừng do cấu hình database realtime cũ không tồn tại được lưu riêng ở `integration-environment-failed.log`, không tính đạt.

**Lượt chung xác nhận thứ hai cũng đạt 2.089, 0 lỗi, 4 chưa chạy**, 19,2192 phút: `integration-full.log`, `integration-full.trx`. Unit Backend cuối: 1.432/1.432, 0 bỏ qua (`unit-final.log`, `unit-final.trx`).

## Các sửa bổ sung ở client

- Management/POS: tải hết các trang khoản nợ khi mở chế độ chọn khoản để thu tiền; không bỏ khoản thứ 101. Khi preview đang chờ, lỗi, phân bổ thừa/thiếu hoặc số tiền đã đổi, khóa xác nhận, cho thử lại. Chặn gửi trùng cùng thời điểm và đóng popup trong lúc đang ghi.
- Farmer Mobile: áp dụng kiểm tra preview cho trả nhiều khoản được chọn; so khớp từng ID/số tiền, không chỉ tổng. Có trạng thái chờ, thử lại khi lỗi hoặc lệch, đổi số tiền vô hiệu kết quả cũ.
- Tồn kho Management: hiển thị riêng tồn chưa giữ khi nó khác lượng đủ điều kiện bán. Không gọi toàn bộ lượng chưa giữ là bán được.
- Mobile: giữ số tiền và ký hiệu đồng cùng dòng trong danh sách thanh toán trên màn hẹp.

`mobile-debt-after.log`: 84 test màn công nợ đạt, gồm ca mới chờ/lỗi/thiếu dòng/thử lại/đổi số tiền. `management-workspace-after.log`: bộ workspace đạt, gồm chặn preview và khoản thứ 101; ca này không ghi tiền.

## Golden

Đã review 114 cặp Before/After, lưu ghi chú từng ảnh và SHA-256 ở `golden-review/review.json`, gallery ở `golden-review/index.html`. Chưa cập nhật baseline nào.

Fixture đã được sửa trước khi đề nghị duyệt: tổng nợ 2.350.000 + 1.200.000 + 950.000 = 4.500.000; hạn chi tiết khớp danh sách; đổi hàng 780.000 − 300.000 giảm gốc − 430.000 hàng mới = 50.000 hoàn; thuốc dùng chai 100 ml/hộp 10 chai thay vì bao lúa; CREDIT ở danh sách dùng PREPARING thay vì giao một phần. Ảnh đính kèm dùng asset gạo Local đã precache, không phải chứng từ thực. Ảnh ca lỗi server đã cuộn để thấy toàn bộ thông báo.

Trạng thái Golden vẫn **Chưa đạt** khi so với baseline cũ; cập nhật baseline **Bị chặn** chờ người dùng duyệt cụ thể. Không coi review kỹ thuật là phê duyệt thiết kế.

Người dùng đã trả lời rõ: **“Chưa phê duyệt; giữ nguyên baseline”**. Không cập nhật baseline và không diễn giải các ảnh được review là đã nghiệm thu.

## Hiệu năng đã đo

Database `continue19_perf` là bản Local riêng, thêm 1.000 khách và 1.000 khoản nợ/sổ phát sinh tương ứng; không chèn vào database E2E. Kiểm tra tổng sổ với số dư tài khoản: 0 lệch (`perf-seed.log`). Không dùng dữ liệu sinh tải làm chứng cứ nghiệp vụ người dùng thật.

- Năm endpoint: danh sách khoản nợ trang 1/trang 100, tài khoản nợ, dashboard, financial statement; 1/5/10 request đồng thời, 3 lần mỗi worker: 240 request đo tải, đều 200. `performance.json`, `performance.log`.
- p95 cao nhất khoảng 359 ms; max khoảng 368 ms. Có warm-up riêng. Không suy rộng thành SLA hoặc nghiệm thu Production trên máy Local.
- Từ 10 lên 100 dòng: khoản nợ vẫn 13 query, tài khoản nợ vẫn 10 query. Financial statement của 1.004 khách dùng 29 query. `query-counts.json`, SQL thực thi trong `query-api.log`. Không phát hiện N+1 trên hai endpoint đã so sánh; chưa khẳng định toàn hệ thống.
- Có EXPLAIN ANALYZE/BUFFERS cho phân trang sâu, lưu trong `perf-seed.log`. Không thêm index chỉ để giảm chi phí trên fixture nhỏ.

## Đối soát mới

Sau đơn mua chịu tại quầy đầu tiên trên `continue19_e2e`: tổng dư cửa hàng 14.600.000, khách demo thường 3.600.000. Sổ SQL, API, financial statement, các giá trị số workbook thử khớp (`e2e-sale-verify.log`). Workbook là bản xuất thử, không phải Excel chính thức. Các KPI thật và tải Excel từ UI có ảnh trong `kpi-sale/`; kỳ UI 01–19/12, snapshot API kiểm tra 01–31/12, không có phát sinh tương lai trong fixture này. Không coi khác kỳ là cùng một snapshot.

Tiếp tục POS cuối vụ rồi cuối tháng: khách lần lượt 4.200.000 và 4.800.000, tồn 4.900 rồi 4.850 đơn vị cơ sở; từng bước đều chạy snapshot API/Excel và SQL rồi kiểm tra khớp (`e2e-season-verify.log`, `e2e-month-verify.log`). Thu tiền mặt trên DB riêng `continue19_cash`: khách 3.000.000 → 2.750.000, bộ đối soát cùng bước đạt (`e2e-cash-verify.log`).

Android E2E đọc/preview đạt (`android-debt-ui-final.log`, `android-debt-running.png`): đăng nhập, 3.600.000 dư nợ, 400.000 phân bổ 300.000 + 100.000, đổi chế độ xóa preview cũ, chưa gửi thanh toán. Nguyên nhân hai lượt thất bại trước là fixture `phone_verified=false`; ứng dụng chuyển đúng sang OTP và SMS Local chưa cấu hình (503). Chỉ chuẩn hóa tài khoản demo trong DB disposable, không bỏ guard ứng dụng. Test cũng xóa SharedPreferences và secure token trước khi mở app. Các lượt build bị PowerShell 5 dừng vì cảnh báo stderr hoặc emulator chưa khởi động không tính đạt.

Mobile Live cuối: 127/127 đạt trong cả 10 file, mỗi file mở API Local thật và PostgreSQL riêng của audit (`live-*.jsonl`, kết quả cuối từng tên trong `live-results.tsv`). Local Storage loopback và payOS Simulated được ghi rõ, không coi là provider thật. Lượt Mobile Unit đầy đủ đầu có một lỗi assertion bố cục sau sửa ngắt dòng tiền; test được sửa để vẫn kiểm tra cả phương thức, đúng số tiền trong cùng nhóm và `softWrap=false`. Lượt đầy đủ kế tiếp đang chạy, chưa kết luận đạt.

Mobile Unit hoàn chỉnh sau đó **1.051 đạt, 0 lỗi, 369 opt-in** (`mobile-unit-final3.jsonl`, 77 giây). Một lượt giữa bị thiếu ổ C và kẹt nạp file cuối được giữ riêng, không tính đạt. 369 opt-in gồm các suite Live/Golden chạy riêng, không được cộng vào số đạt của Unit. Flutter analyze cuối đang có kết quả 0 lỗi (`flutter-analyze-final.log`); test lifecycle mới thêm sau đó cần analyze/chạy tiếp.

Android thanh toán toàn bộ 3.600.000 bằng **payOS Simulated** đạt (`android-settle-final.log`, `android-settle-results.txt`). Account khách về 0, tiền thực thu thử 3.600.000, đối soát trước/sau đạt (`settle-before-verify.log`, `settle-after-verify.log`). Android tạo đơn giao tận nơi cuối vụ 600.000 đạt (`android-online-final.log`); đối soát lúc chờ xác nhận đạt (`native-order-pending-verify.log`).

Đã chạy lại đơn Android mới và luồng Management xác nhận/giữ hàng → phân công/giao → tài xế nhận hàng, tải ảnh lên loopback → giao đủ → Farmer Web đọc dư nợ 600.000: **đạt trọn lượt** (`android-online-repeat.log`, `native-delivery-full-repeat.log`). Đối soát từng chặng: `native-delivery-{confirmed,dispatched,completed}-verify.log`. Staff driver là fixture riêng trên DB `continue19_settle`, đổi role trước lần đăng nhập đầu, không đổi tiền/sổ.

Hai lỗi harness ở lượt delivery đầu được giữ: checker đã giả định giá vốn doanh thu luôn bằng xuất kho, và runner dùng nhầm `COMPLETED` (đơn hàng) cho `DELIVERED` (chuyến giao). Checker nay đối chiếu giá vốn ghi nhận với SQL độc lập dựa trên lượng đã giao, đồng thời đối chiếu xuất kho với SQL phiếu xuất; phần đã xuất chưa ghi nhận được in riêng. Không ép doanh thu ghi sớm để khớp kho. `native-delivery-dispatched-verify2.log` xác nhận chênh tạm thời 450.000; `native-delivery-completed-verify.log` xác nhận hết chênh sau giao. Giữ assertion cả hai đại lượng. Lượt đầu được nối để điều tra, không gọi lượt nối là toàn bộ E2E đạt; bằng chứng đạt toàn luồng là lượt đơn mới ở trên.

Để tạo lượt đơn mới, đã thu 600.000 Local qua API thật; giao dịch đã commit, nhưng helper lỗi `Response.ok` sau POST. Giữ log lỗi, xác minh receipt `PM-20261219-0002` PAID và account 0 bằng SQL (`repeat-order-cash-receipt.json`); không retry POST sau lỗi. Sau đó sửa helper dùng thuộc tính `ok`, không hàm. Không gọi helper lỗi là test đạt.

Build output riêng có lỗi quét C# sinh ra trong output cũ. `Directory.Build.props` nay loại `**/bin/**`, `**/obj/**` khỏi source glob; không loại thư mục test. Build isolated mới đạt 0 lỗi, 6 cảnh báo (`backend-build-isolated-final3.log`); Unit cùng output đạt 1.432 (`unit-final3.log`). Lượt Integration cuối theo output mới đang chạy (`integration-final3.log`), hai lượt chung đạt trước được lưu riêng `integration-round1`, `integration-round2`. Các thử build bị lock DLL của API hoặc dùng CLI exclude không đúng được lưu và không tính đạt.

Farmer Web cũng có lỗi bỏ khoản thứ 101: đã sửa tải đủ trang. Cả hai Web so khớp preview theo từng ID/số tiền, từ chối dòng trùng và tổng vượt dư nợ. Bổ sung test browser không ghi tiền. Farmer Web sửa lời nhắc quá hạn theo ngưỡng/chấp thuận ngoại lệ đã thống nhất; chặn đồng thời hai lần gửi thanh toán trong cùng thời điểm.

## Bốn test ngoài điều kiện Local

Ba test real Supabase Storage cần upload/read/delete vào bucket được phép; cấu hình hiện có hướng tới môi trường không được phép ghi theo yêu cầu. Không bật để lấy kết quả xanh, không thay bằng loopback rồi gọi là Storage thật. Test đánh giá AI thiếu bộ ảnh gán nhãn `AGRISAGE_AI_EVAL_DIR` và điều kiện provider/database đánh giá được xác minh. Giữ **Bị chặn**, runner ghi NotExecuted/Skipped; không phải Đạt. Loopback Storage và payOS Simulated chỉ kiểm tra chức năng Local, không thay nghiệm thu provider thật.

## Các phần đang kiểm tra

Vòng Integration thứ hai sau sửa fixture cuối, regression Web đầy đủ, Mobile Live, Android E2E và các nghiệp vụ còn thiếu tiếp tục được ghi riêng. Chưa kết luận tất cả build/lint/E2E/Live đạt. Một test presentation cũ có assertion cấm mọi thay đổi API/utils so với HEAD; giữ kết quả lỗi minh bạch vì cây làm việc này được yêu cầu sửa API và không được commit. Không xóa assertion đó để ép xanh.
