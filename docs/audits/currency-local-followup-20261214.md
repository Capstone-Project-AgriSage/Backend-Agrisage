# Audit tiền tệ AgriSage trên Local — tiếp tục 14–15/12/2026

Trạng thái: đã sửa và kiểm chứng code bổ sung, đối soát Local và đóng các giao dịch QA phát sinh. **Chưa nghiệm thu toàn bộ lịch sử tài chính**: còn 20 mục cần chứng từ/đối soát trước khi được phép thay đổi, cùng các giới hạn kiểm thử nêu dưới đây. Không cập nhật Database, migration hoặc Storage trên Dev/Supabase.

## Phạm vi, nguồn dữ liệu và giới hạn

- Database đối soát chính: `currency_current_local`, PostgreSQL 17 trong container `agrisage-currency-audit-db`, cổng host `127.0.0.1:55441`. Đây là bản Local đang dùng của đợt audit; các bản lưu cũ được giữ làm chứng cứ.
- `currency_before_evidence_20261214` là bản phục hồi **mới** từ `before.dump`, phục vụ so sánh; không phục hồi đè hoặc reset Database hiện có.
- E2E mở rộng ghi vào `currency_client_e2e_20261214`. Unit/Integration dùng các Database/schema kiểm thử riêng. Realtime dùng Database riêng vì PostgreSQL NOTIFY có phạm vi Database, không phân cách theo schema.
- Kiểm kê 77 cột numeric, trong đó 50 trường tiền giao dịch; đồng thời kiểm tra 15 cột JSON. JSON hóa đơn, metadata thanh toán, snapshot kết vụ được kiểm tra tiền; audit log và provenance AI/kế hoạch được giữ nguyên làm chứng cứ.
- 49 hóa đơn JSON/PDF được đối soát nội bộ; 281 metadata thanh toán và 803 lá dữ liệu tiền trong snapshot được kiểm tra. Không có snapshot kết vụ trong bản dữ liệu này.
- Source đã có thay đổi từ trước. Các sửa trước của chiến dịch nằm trong [báo cáo ban đầu](D:/Capstone/Backend-Agrisage/docs/audits/currency-20261214.md); lượt này giữ các thay đổi đó và kiểm thử lại. Không commit hoặc triển khai.
- Đối soát với chứng từ đang lưu trong Database và hai file upload tìm được trên Local. Chưa có đầy đủ sổ phụ ngân hàng, phiếu chi NCC và chứng từ ngoài hệ thống để xác nhận mọi dòng tiền thực tế. Giá trị thực thu COD 1.200.000 đ có xác nhận trực tiếp của người dùng.

## Phát hiện và sửa bổ sung

| Phát hiện / nguyên nhân | Sửa và bằng chứng |
|---|---|
| Giá vốn trả hàng được tính bằng số lượng × đơn giá COGS đã làm tròn. Bán 18 đơn vị có tổng vốn 100 đ rồi trả 6 lần, mỗi lần 3 đơn vị, có thể nhận lại 100,000008 đ. | `ReturnSources` đọc `TotalCostSnapshot` gốc; phân bổ giá vốn lũy kế theo nguồn SALE/lô và nguồn giao hàng. `SalesReturnService` trừ phần đã phân bổ cho các lần trả đã chấp nhận, kể cả WRITE_OFF; RETURN_IN nhận đúng tổng vốn phân bổ 6 chữ số. Giữ snapshot đơn giá để truy vết. Hai Integration regression cho nhận tại quầy/giao hàng đều phục hồi đúng 100,000000 đ. |
| Mỗi nguồn giao hàng được làm tròn riêng có thể mất phần dư micro-đồng khi nhiều allocation cùng một SALE/lô. | Phân bổ lũy kế giữa các allocation trước khi suy ra snapshot đơn giá; lần cuối nhận phần dư. Unit kiểm tra 3/6/18 phần và trường hợp vượt khả năng nguồn hoặc giá vốn lịch sử không nhất quán. |
| Công cụ audit có thể lấy cấu hình Development/User Secrets khi thiếu override. | `AuditRunner` bắt buộc `CURRENCY_LOCAL_CONNECTION_STRING`, kiểm tra loopback trước khi mở kết nối, chỉ chạy SQL audit đã lưu. Đã kiểm tra từ chối host ngoài Local. Backup dùng tên UTC/GUID riêng; chạy lại không đè backup trước. |
| Repair COD chạy lại báo lỗi ngay dù dữ liệu đã đúng. | Replay khóa và kiểm tra cả bốn bản ghi so với journal; đúng trạng thái thì thành công và không ghi thêm. Khác journal thì dừng. Hai lượt replay và numeric digest khớp. |
| Rollback journal ORDER ghi thời điểm cũ dù rollback thực tế cập nhật thời điểm mới. | Journal lấy trạng thái/version/updated_at thực tế sau rollback. Đã commit rollback trên bản phục hồi riêng, chạy lại thành no-op; thử drift updated_at bị từ chối và transaction thử được rollback. |
| Fixture một số bài test không còn đáp ứng hợp đồng hiện tại. | Mobile live return bổ sung ảnh và địa chỉ hợp lệ để kiểm tra đúng lỗi hàng chưa giao/đơn không tồn tại; không nới điều kiện chấp nhận lỗi 400. Farmer Web kiểm tra nút trả hàng đã được ẩn khi bị chặn. Management fixture dùng `/api/customers/summary`, kiểm tra tổng giữ nguyên khi chuyển trang và hiển thị thiếu dữ liệu khi summary lỗi. |

Các file chính: [CostRounding.cs](D:/Capstone/Backend-Agrisage/src/AgriSage.Domain/Common/CostRounding.cs), [ReturnSources.cs](D:/Capstone/Backend-Agrisage/src/AgriSage.Application/Features/Returns/ReturnSources.cs), [SalesReturnService.cs](D:/Capstone/Backend-Agrisage/src/AgriSage.Application/Features/Returns/SalesReturnService.cs), [SalesReturn.cs](D:/Capstone/Backend-Agrisage/src/AgriSage.Domain/Features/Returns/Entities/SalesReturn.cs), [InventoryLotBalance.cs](D:/Capstone/Backend-Agrisage/src/AgriSage.Domain/Features/Inventory/Entities/InventoryLotBalance.cs).

Chính sách đang dùng: Backend `decimal`; tiền nhập giao dịch nguyên đồng, phép tính tiền làm tròn một lần AwayFromZero; giá vốn nội bộ `numeric(20,6)`. Các cột tiền lịch sử `numeric(18,2)`/`numeric(14,2)` được giữ để tránh cast làm tròn lịch sử; write guard chặn thay đổi số lẻ. Giá vốn tổng chính xác được truyền vào biến động kho, không nhân ngược snapshot đơn giá để xác định giá trị bút toán. Thiếu hoặc mâu thuẫn nguồn giá vốn phải dừng đối soát.

Các utility tiền dùng chung trên Management/POS, Farmer Web, Farmer Mobile và quy tắc Excel nguyên đồng từ lượt trước đã được kiểm tra lại. FE trình bày số tiền cuối do Backend xác định; nhập tiền có phân cách hàng nghìn, kiểm tra số lẻ/dấu/số không hữu hạn, xử lý `-0`. Dữ liệu giá vốn nội bộ được giữ nguyên khi tính, định dạng chỉ dùng lúc trình bày.

## COD đã được xác nhận

Phiếu `DL-20261210-0025`: payment/COD 1,20 đ → 1.200.000 đ; allocated và consumed cũng thành 1.200.000 đ; đơn đủ hàng chuyển COMPLETED. Căn cứ là xác nhận người dùng đã thu đủ. `remitted_amount=0` được giữ vì chưa có xác nhận đã nộp tiền. Không tạo khoản thu thứ hai, không tạo công nợ hoặc biến động kho mới.

Sửa này đã tồn tại ở đầu lượt tiếp tục. Lượt này chỉ kiểm tra và replay no-op, không ghi lại khoản sửa. Bốn audit record cũ được giữ; rollback chỉ commit trên Database rehearsal. [ repair-final-repeat.log ](D:/Capstone/output/currency-local-followup-20261214/repair-final-repeat.log), [ rollback-v2-commit.log ](D:/Capstone/output/currency-local-followup-20261214/rollback-v2-commit.log), [ rollback-v2-repeat.log ](D:/Capstone/output/currency-local-followup-20261214/rollback-v2-repeat.log), [ rollback-drift-refusal.log ](D:/Capstone/output/currency-local-followup-20261214/rollback-drift-refusal.log).

## Ngoại lệ lịch sử còn giữ nguyên

### Giá nhập cũ: 15 dòng trên 7 phiếu

13 thành tiền dòng và 5 tổng phiếu có phần lẻ; hai dòng giá 15,50 đ có tổng nguyên đồng. Không suy ra giá đúng bằng cách làm tròn, nhân nghìn hoặc lấy giá bán hiện tại.

| Phiếu | Trạng thái | Dòng giá lẻ | Ví dụ giá nhập gốc | Chứng cứ hiện có |
|---|---|---:|---|---|
| GR-20261203-0001 | CONFIRMED | 1 | 15.50 | HD-NCC-01 |
| GR-20261203-0002 | CONFIRMED | 1 | 15.50 | NCC-001 |
| GR-20261205-0002 | CONFIRMED | 8 | 103085.19, 136532.56, 152110.22… | Chưa có file gốc |
| GR-20261205-0003 | CONFIRMED | 1 | 447683.45 | Chưa có file gốc |
| GR-20261207-0005 | CONFIRMED | 1 | 103085.19 | Chưa có file gốc |
| GR-20261207-0004 | CONFIRMED | 2 | 103085.19 | Mau-100-bao-2-lo-95-dat-5-loi.xlsx |
| GR-20261207-0003 | REVERSED | 1 | 103085.19 | Don-dat-hang-KH-20261206-0004-Da-dien.xlsx |

Tìm được hai file upload Local, lưu SHA-256 và tọa độ ô trong [ original-upload-cells.json ](D:/Capstone/output/currency-local-followup-20261214/original-upload-cells.json). Phiếu GR-20261207-0003: 24 × 103085,19 = 2474044,56. Phiếu GR-20261207-0004: 60 nhận/2 lỗi và 40 nhận/3 lỗi, chỉ tính 58 + 37 = 95 bao đạt, tổng 9793093,05. Nội dung này khớp Database theo chính sách cũ. File mẫu/upload chưa xác minh số tiền trên hóa đơn thanh toán NCC; giữ nguyên và chờ chứng từ khi cần đổi chính sách lịch sử.

### Giá vốn nhập kho cũ: 12 phiếu

Tổng chênh chứng từ trừ STOCK_IN là **0,001820 đ**. Nguyên nhân phù hợp với việc nhân đơn giá cơ sở đã làm tròn. Sổ kho hiện tại vẫn khớp tổng ledger có dấu. Sửa một posting đơn lẻ có thể làm lệch các lần xuất/hoàn sau nó; cần xác minh chuỗi lô và lập đối soát/replay được duyệt, không cộng làm tròn vào tồn hiện tại.

| Phiếu | Tổng chứng từ | STOCK_IN gốc | Chênh (đ) |
|---|---:|---:|---:|
| GR-20260601-0002 | 68962100.00 | 68962099.999992 | 0.000008 |
| GR-20260702-0002 | 68188800.00 | 68188799.999992 | 0.000008 |
| GR-20260803-0002 | 76711400.00 | 76711399.999984 | 0.000016 |
| GR-20260901-0002 | 70488000.00 | 70487999.999984 | 0.000016 |
| GR-20261002-0002 | 73869800.00 | 73869799.999984 | 0.000016 |
| GR-20261004-0002 | 21500000.00 | 21499999.998400 | 0.001600 |
| GR-20261005-0001 | 8100000.00 | 8099999.999984 | 0.000016 |
| GR-20261103-0002 | 91754100.00 | 91754099.999992 | 0.000008 |
| GR-20261122-0002 | 30900000.00 | 30899999.999992 | 0.000008 |
| GR-20261201-0002 | 68860000.00 | 68859999.999984 | 0.000016 |
| GR-20261205-0005 | 154293000.00 | 154292999.999984 | 0.000016 |
| GR-20261210-0007 | 664825000.00 | 664824999.999908 | 0.000092 |

Khi đối soát nhập hàng chỉ lấy STOCK_IN gốc; trả NCC và đảo phiếu được kiểm tra riêng theo ledger có dấu. Ví dụ khoản 9.500.000 đ của GR-20261207-0001 có STOCK_IN và ADJUSTMENT_OUT trả NCC; cộng cả hai thành tiền nhập sẽ tạo cảnh báo trùng giả.

### Snapshot kho và mã tham chiếu hoàn tiền

- Lô `LUADT2608-01`, balance `01a23c64-247b-71e1-a240-ad94d4d33dd8`: số dư hiện tại và ledger cùng 0; snapshot mới nhất theo posted_at lại ghi 12 đơn vị / 173.160 đ. Cần chứng từ và thứ tự ghi sổ để xác minh backdate; không tự nhập thêm 12 đơn vị hoặc sửa snapshot.
- `HT-OD-20261027-0001` dùng cho hai refund CASH 30.000 đ và 2.000 đ, mỗi khoản gắn một payment riêng cùng số tiền. Đây là một mã tham chiếu dùng chung, chưa có căn cứ xóa như giao dịch trùng. [ split-refund-verification.json ](D:/Capstone/output/currency-local-followup-20261214/split-refund-verification.json).

Danh sách có **21 mục review: 20 mục cần xác minh, 1 mục giữ nguyên do khác payment gốc**. Đầy đủ ID, giá trị, nguồn và lý do tại [ manual-review.json ](D:/Capstone/output/currency-local-followup-20261214/manual-review.json); danh mục trường tại [ numeric-fields.csv ](D:/Capstone/output/currency-local-followup-20261214/numeric-fields.csv). Các dấu hiệu trên chưa được tự động coi là lỗi tiền phải sửa.

## Đối soát Database, API và các client

Các kiểm tra hiện không phát hiện sai lệch mới ở tổng/chi tiết đơn, quy đổi cơ sở, thanh toán phân bổ vượt mức, hoàn vượt số đã thu, COD so với payment, công nợ so với entries/transactions, tồn theo ledger có dấu, đảo phiếu trùng, nguồn trả giao hàng bị thiếu, tiền không hữu hạn hoặc tiền ngoài VND. Kiểm tra chênh giá bình quân khi giao một phần nhiều mức giá cũng không có trường hợp lệch trong bản dữ liệu này. Các kết luận này theo quy tắc truy vấn, không thay thế sổ phụ/kiểm kê vật lý.

- SQL độc lập cộng chứng từ và bút toán khớp `/api/reports/sales` ở DAY/PRODUCT/STAFF/CUSTOMER_GROUP; tổng dòng khớp tổng báo cáo. Báo cáo payments/refunds cũng khớp SQL. [ report-api-reconciliation.json ](D:/Capstone/output/currency-local-followup-20261214/report-api-reconciliation.json), [ report-reconciliation-final.log ](D:/Capstone/output/currency-local-followup-20261214/report-reconciliation-final.log).
- Snapshot: header hóa đơn khớp tổng dòng, unit price × quantity và conversion; 49 PDF cùng 15 cột JSON gốc không đổi so backup. [ snapshot-audit.json ](D:/Capstone/output/currency-local-followup-20261214/snapshot-audit.json).
- Management E2E thực: dư nợ hiển thị từ API; hoàn 45.000 đ bằng UI, upload proof vào test store Local, gọi hoàn lại bị 422 và tổng vẫn 45.000 đ. [ management-refund-evidence.json ](D:/Capstone/output/currency-local-followup-20261214/management-refund-evidence.json).
- POS E2E thực: preview 45.000 đ bằng tổng chi tiết, checkout thu tiền và xuất FEFO; sau đó trả/hoàn đúng hai đơn QA trên cả hai bản Local, giá vốn mỗi đơn 33248,685922 đ. [ qa-pos-unwind-55230.json ](D:/Capstone/output/currency-local-followup-20261214/qa-pos-unwind-55230.json).
- Farmer Web E2E thực: giỏ/checkout → PAID mô phỏng → hủy → hoàn; số tiền Backend và UI khớp. [ farmer-web-full-evidence.json ](D:/Capstone/output/currency-local-followup-20261214/farmer-web-full-evidence.json).
- Farmer Mobile Android E2E thực: đăng ký/xác minh SMS Local → giỏ → checkout → **bấm thanh toán mô phỏng và chờ thành công** → hủy. Không tính việc chỉ mở trang pending là đã thu tiền. [ mobile-paid-e2e.log ](D:/Capstone/output/currency-local-followup-20261214/mobile-paid-e2e.log).

API và PostgreSQL trong các lượt thực này chạy thật trên Local. payOS, SMS, AI và file storage dùng provider mô phỏng/test Local; không có chuyển tiền, gửi SMS hoặc upload Dev/Supabase thật. Các bài browser có intercepted API được ghi riêng ở mục kiểm thử.

## Bảo toàn dữ liệu và đóng giao dịch QA

Backup đầu lượt có 900 orders / 852 payments / 95 receipts / 15 debt_accounts / 561 lot balances. Lượt test ban đầu thêm bốn đơn: hai Mobile hủy khi chưa trả tiền và hai POS 45.000 đ. Hai POS đã được bù trừ qua **trả hàng và hoàn tiền nghiệp vụ**, giữ nguyên chứng từ bán; không xóa đơn hoặc ledger. Sau đó mở rộng test trên Database E2E riêng và đóng cả 11 đơn QA ở đó; thu/hoàn thêm 540.000 đ, thu ròng 0.

Sau bù trừ, **mọi dòng numeric gốc giữ nguyên so với bản phục hồi backup đầu lượt**; không có dòng gốc bị xóa. Các dòng tài chính mới đều truy được về bốn đơn QA và hai phiếu trả/hoàn tương ứng. Tồn, giữ chỗ và giá vốn của lô QA cũng khớp trước test. [ original-numeric-row-conservation.json ](D:/Capstone/output/currency-local-followup-20261214/original-numeric-row-conservation.json), [ client-invariant-check.json ](D:/Capstone/output/currency-local-followup-20261214/client-invariant-check.json).

Đối soát dưới đây dùng cùng chính sách báo cáo hiện tại cho bản backup và bản cuối, kỳ 01/01–31/12/2026, đơn vị đ:

| Chỉ tiêu | Backup đầu lượt | Cuối lượt | Chênh |
|---|---:|---:|---:|
| Giá trị giao hàng ghi nhận | 1.049.469.250 | 1.049.559.250 | 90.000 |
| Giá vốn báo cáo | 840.192.446 | 840.258.944 | 66.498 |
| GrossProfit theo hợp đồng API | 209.276.804 | 209.300.306 | 23.502 |
| Giá trị trả hàng | 7.162.000 | 7.252.000 | 90.000 |
| Doanh số thuần | 1.042.307.250 | 1.042.307.250 | 0 |
| Tiền thu | 1.847.347.750 | 1.847.437.750 | 90.000 |
| Tiền hoàn | 19.017.500 | 19.107.500 | 90.000 |
| Tiền thu ròng | 1.828.330.250 | 1.828.330.250 | 0 |
| Giá trị tồn kho nội bộ | 1819811007.287564 | 1819811007.287564 | 0,000000 |
| Công nợ | 28.011.500 | 28.011.500 | 0 |

`GrossProfit` hiện được hợp đồng API định nghĩa là giá trị giao hàng trừ giá vốn trước khoản trả hàng; giá trị trả và NetSales là cột riêng. Vì vậy phần QA làm tăng gross profit 23.502 đ cùng doanh số giao 90.000 đ và giá vốn báo cáo 66.498 đ, trong khi trả/hoàn đủ 90.000 đ, nhập lại đúng 66497,371844 đ vốn nội bộ. Doanh số thuần, thu ròng, tồn và công nợ không đổi. Không diễn giải cột này thành lợi nhuận kế toán sau mọi khoản trả/chi phí; đợt audit giữ định nghĩa nghiệp vụ đang có.

Nguồn số: [ before-report-source-totals.json ](D:/Capstone/output/currency-local-followup-20261214/before-report-source-totals.json), [ canonical-report-source-totals.json ](D:/Capstone/output/currency-local-followup-20261214/canonical-report-source-totals.json), [ client-qa-lifecycle-reconciliation.json ](D:/Capstone/output/currency-local-followup-20261214/client-qa-lifecycle-reconciliation.json), [ local-qa-documents.json ](D:/Capstone/output/currency-local-followup-20261214/local-qa-documents.json). So sánh hash toàn bảng trước/sau sẽ báo khác do append chứng từ QA; kiểm tra từng dòng gốc và liên kết QA ở trên giải thích khác biệt này, không dùng whitelist cả bảng để bỏ qua thay đổi không rõ nguồn.

## Backup, dry-run, rollback và chạy lại

[scripts/currency/README.md](D:/Capstone/Backend-Agrisage/scripts/currency/README.md) mô tả các lệnh Local. Các script chính: `audit.sql`, `legacy-exceptions.sql`, `audit-snapshots.py`, `reconcile-reports.sql`, `build-manual-review.py`, `verify-original-rows.py`, `repair-local-cod.sql`, `rollback-local-cod.sql`.

- `before.dump` được phục hồi vào Database chứng cứ mới và dùng đối soát từng dòng. Backup sau test có tên riêng UTC/GUID; manifest SHA-256 tại [ hash-manifest.json ](D:/Capstone/output/currency-local-followup-20261214/hash-manifest.json).
- Repair/rollback COD mặc định dry-run (`ROLLBACK`); chỉ `-v apply=true` mới commit sau mọi điều kiện. Repair hiện là no-op đã xác minh; rollback commit chỉ thử trên bản phục hồi riêng. Drift và journal thiếu/khác đều dừng.
- Rollback phục hồi số lẻ cũ là ngoại lệ có phạm vi, trigger được khôi phục trong cùng transaction. Không xóa journal. Sau rollback, repair cũ chủ động từ chối để tránh dùng lại một chu kỳ journal đã đóng.
- Migration whole-dong Up/Down và chính sách ghi được kiểm tra bởi Integration suite Local. Không đổi scale lịch sử sang 0, không reset Database, không xóa lịch sử.
- Ghép audit với backup khi đã dừng writer; giữ các snapshot trước/sau. Các bản test riêng, Local volume và dump được bảo toàn.

## Kết quả kiểm thử và các lượt không tính là đạt

| Nhóm | Kết quả cuối | Bằng chứng |
|---|---|---|
| Backend Unit | 1.337 đạt, 0 lỗi, 0 skip | [ unit-acceptance.trx ](D:/Capstone/output/currency-local-followup-20261214/unit-acceptance.trx) |
| Backend Integration đầy đủ | 2.023 đạt, 0 lỗi, 22 skip trong tổng 2.045 | [ integration-v2.xml ](D:/Capstone/output/currency-local-followup-20261214/integration-v2.xml) |
| 18 ca packaging bị skip trong suite chính | Chạy riêng schema Local, 18/18 đạt; tổng Integration Local thực thi là 2.041 | [ packaging-v2.xml ](D:/Capstone/output/currency-local-followup-20261214/packaging-v2.xml) |
| Realtime riêng và trong suite cuối | Database riêng; 5/5 lượt riêng đạt, suite cuối không lỗi | [ realtime-isolated.xml ](D:/Capstone/output/currency-local-followup-20261214/realtime-isolated.xml) |
| Flutter toàn bộ test mặc định | 1.024 đạt, 369 skip do nhóm live/screenshot opt-in | [ mobile-all-tests.log ](D:/Capstone/output/currency-local-followup-20261214/mobile-all-tests.log) |
| Flutter live tài chính | Orders/Debt/Returns với API Local, lượt cuối 38 kết quả đạt | [ mobile-live-finance-final.log ](D:/Capstone/output/currency-local-followup-20261214/mobile-live-finance-final.log) |
| Android tài chính | Luồng PAID mô phỏng/hủy đạt; profile/AI được chọn skip theo currency-only | [ mobile-paid-e2e.log ](D:/Capstone/output/currency-local-followup-20261214/mobile-paid-e2e.log) |
| Web build/type/lint | Hai web build/type đạt; lint có cảnh báo có sẵn | Log management/farmer build, tsc, lint trong thư mục chứng cứ |
| Management/POS browser regression | MoneyInput, bảng giá, giá sản phẩm, chiết khấu, quy cách, hóa đơn, công nợ, inventory; list-report 11 checks đạt | Các `management-test-*.log`, `management-list-reports-final.log` |
| Farmer Web browser regression | MoneyInput; trả hàng 14 checks; đổi hàng đạt; giỏ/tồn 8 checks đạt | `farmer-returns-final.log`, `farmer-test-exchanges.log`, `farmer-cart-final.log` |

Các browser regression ở dòng cuối có mock/intercept API để kiểm tra UI; được tách khỏi E2E API thật. Web không có lệnh npm test tổng hợp; các script tiền/nghiệp vụ liên quan đã được chạy và ghi kết quả riêng.

Bốn Integration bên ngoài chưa chạy theo giới hạn Local:
- `AgriSage.IntegrationTests.Tools.DiagnosisEvaluationTool.Run_labelled_photos_through_the_active_model`
- `AgriSage.IntegrationTests.Infrastructure.Storage.RealStorageTests.Upload_is_publicly_readable_and_delete_removes_it`
- `AgriSage.IntegrationTests.Infrastructure.Storage.RealStorageTests.Delivery_photo_goes_to_its_own_bucket_and_can_be_deleted`
- `AgriSage.IntegrationTests.Infrastructure.Storage.RealPrivateStorageTests.A_private_photo_is_only_readable_through_a_signature_and_delete_removes_it`

E2E API thật ở lượt này xác minh các luồng chính đã liệt kê. Các tổ hợp nhập/kiểm kê nhiều lô, cấp hạn mức và đổi/trả thành công qua UI trên từng client chưa có bộ E2E API thật đầy đủ trong bằng chứng này; phần Backend và browser fixture đã được chạy. Vì vậy chưa xác nhận yêu cầu nghiệm thu E2E toàn diện cho mọi nghiệp vụ/tổ hợp màn hình.

Các nhóm screenshot/những live Mobile khác đang opt-in chưa được tính là đã chạy. Không cập nhật golden tự động để tạo kết quả pass. Nhóm tài chính live đã chạy riêng; không đánh đồng 369 skip với đạt kiểm thử.

Giữ các log lỗi trung gian để truy vết: cấu hình mật khẩu PowerShell sai, giới hạn lock PostgreSQL khi chạy nhiều migration schema, NOTIFY nhận từ Database dùng chung, global AI/payOS mode làm lệch fixture, và fixture thiếu ảnh/địa chỉ hoặc summary contract. Sau sửa cấu hình/fixture, chạy lại có bằng chứng cuối nêu trên. Container kiểm thử Local dùng `max_locks_per_transaction=512`; không thay đổi cấu hình Dev/Supabase. Build helper có cảnh báo dependency có sẵn được lưu nguyên trong log.

## Điều kiện nghiệm thu còn lại

1. Xác minh bảy phiếu nhập cũ bằng hóa đơn/chứng từ đúng quy cách; chọn chính sách giữ lịch sử hoặc sửa có căn cứ. Không lấy việc hiển thị tròn trên FE làm bằng chứng dữ liệu đúng.
2. Đối soát 12 chênh giá vốn và chronology lô LUADT2608-01; nếu sửa, lập danh sách bút toán tác động, backup, dry-run, đối soát theo lô và rollback riêng trước khi apply Local.
3. Xác nhận ý nghĩa chỉ tiêu lợi nhuận/thu chi theo hợp đồng hiện tại và bổ sung chứng từ tiền NCC, sổ phụ/cashbook khi cần nghiệm thu kế toán thực tế. Các phép so sánh SQL/API ở đây chứng minh tính nhất quán trong hệ thống.
4. Khi cần nghiệm thu ngoài Local, lập kế hoạch riêng cho Storage/AI thật và các nhóm UI/live còn opt-in. Không có cập nhật hoặc chấp thuận rollout Dev/Supabase trong lượt này.
5. Mỗi sửa lịch sử tiếp theo phải giải thích được từng giá trị trước/sau, không phát sinh thu/hoàn trùng và bảo toàn ledger. Số lượng test pass chỉ là một phần bằng chứng.

Đã thu hồi đúng các session browser QA tự tạo, dừng API/Vite helper và emulator kiểm thử. PostgreSQL Local vẫn giữ tại 127.0.0.1:55441 để xem lại dữ liệu; container rollback đã dừng, volume/dump còn nguyên. Kiểm tra sau khi đóng session vẫn khớp toàn bộ numeric digest với backup cuối.
