# Tiếp tục audit tài chính Local — 15/12/2026

**Chưa nghiệm thu toàn bộ tài chính.** Đã điều tra từng dòng trong danh sách gốc, sửa thêm source và áp dụng write guard trên Local. Không có chứng từ mới để xác định lại giá nhập lịch sử; không làm tròn hoặc suy đoán số tiền của 20 mục tồn đọng. Các kết quả kiểm thử lỗi được giữ nguyên và ghi riêng bên dưới.

**Đã xảy ra sự cố vi phạm phạm vi Local-only:** helper kế thừa cấu hình Redis ngoài loopback từ User Secrets và các lượt test ban đầu truy cập/ghi cache ngoài Local, namespace Development. Đã dừng các tiến trình liên quan khi phát hiện, sửa source/launcher và chạy lại có guard. Không thao tác xóa/flush/rollback trên Redis ngoài Local. Không thể mô tả toàn lượt này là chỉ thực hiện trên Local. [cache-isolation-incident.json](D:/Capstone/output/currency-local-completion-20261215/cache-isolation-incident.json) lưu phạm vi biết được và giới hạn bằng chứng; số key/lần ghi và ảnh hưởng tới consumer khác chưa được đo.

Database: `agrisage-currency-audit-db`, PostgreSQL 17, host bind `127.0.0.1:55441`, bản chính `currency_current_local`. Các lệnh Database/migration/Storage/payOS đã thực hiện không cập nhật Dev/Supabase; sự cố cache ngoài Local được ghi riêng ở trên. Adapter payOS/SMS/AI/file trong E2E được mô phỏng; API, PostgreSQL và các client chạy thật.

Nguồn: [báo cáo trước](currency-local-followup-20261214.md), [manual-review gốc](D:/Capstone/output/currency-local-followup-20261214/manual-review.json). Chứng cứ lượt này ở [thư mục Local](D:/Capstone/output/currency-local-completion-20261215). Không dùng số test của lượt trước thay cho lượt này.

## Sửa source mới

| Mức | Nguyên nhân gốc | Sửa | Bằng chứng |
|---|---|---|---|
| P1 | Backend chấp nhận tiền tới 9.999.999.999.999.999 đ trong khi Web/Mobile chỉ hỗ trợ số nguyên chính xác tới 9.007.199.254.740.991 đ. | `CostRounding.MaxMoney` thống nhất giới hạn client cho giao dịch mới; giới hạn import/tổng phiếu/kế hoạch/gợi ý nhập dùng cùng hằng số. Invoice filter chỉ đọc giữ toàn miền lịch sử, thông báo kiểm tra nguyên đồng được sửa. | Unit biên dương/âm và ngay ngoài biên; PostgreSQL từ chối INSERT/UPDATE ngoài biên. |
| P1 | `AllocateReturnedCost` chỉ kiểm tra khoản mới không âm/không vượt tổng. Một phân bổ cũ thiếu hoặc thừa nhưng nhỏ hơn mục tiêu lũy kế có thể bị hấp thụ vào lần trả tiếp theo. | Kiểm tra chính xác tổng vốn đã phân bổ phải bằng phần nguồn tương ứng số lượng đã trả trước đó; thiếu/thừa một micro-đồng cũng dừng đối soát. Không sửa phần lịch sử để hợp thức hóa lần trả mới. | 5 regression thiếu/thừa/không có số lượng nhưng đã có vốn; các test trả nhiều lần trước vẫn chạy nguyên vẹn. |
| P2 | Timer debounce được tạo ngay khi mở popup bảng giá; người dùng chuyển trang trước 350ms có thể bị đưa lại trang 1. | Chỉ debounce khi nội dung tìm kiếm thực sự khác giá trị đang áp dụng. | Test browser gốc `test-price-list-groups.mjs` ban đầu timeout trang 2, chạy lại đạt sau sửa source; giữ nguyên assertions. |
| P1 | Cache catalog thiếu định danh server/Database/schema/role. Các bản copy có thể đọc nhầm DTO tham chiếu, ảnh hưởng việc chọn vật tư/quy cách; đã quan sát API trả E2E_LEAF_BLAST trong khi DB có LEAF_BLAST. Chưa có bằng chứng tiền thu bị tính sai do sự cố này. | Hash key gồm server/port/database/search path/session options/model schema/role, không gồm password. Bổ sung `Redis:Enabled` và `Redis:RequireLoopback`; launcher tắt Redis, yêu cầu loopback và kiểm tra startup, chặn outbound HTTP ngoài loopback trong các process test tiếp theo. | 28 cache tests đạt, trong đó 8 regression mới (có DTO giá để kiểm tra cách ly); API sau guard trả lại LEAF_BLAST từ DB; không mở Redis để thử lại. |

Migration mới: `20261215090000_ExactClientMoneyWriteSafety`. Chỉ thay hàm guard hiện có, bỏ qua tiền không thay đổi của bản ghi lịch sử; không UPDATE tiền, không đổi scale cột và không thay `numeric(20,6)` giá vốn. Đã thêm migration vào danh sách reviewed và có Integration test Up/Down/Up. Đây là giới hạn cho từng giá trị giao dịch; kiểm tra này không thay thế đối soát tổng báo cáo hoặc chứng từ ngoài hệ thống.

Các file chính: [CostRounding.cs](../../src/AgriSage.Domain/Common/CostRounding.cs), [migration](../../src/AgriSage.Infrastructure/Persistence/Migrations/20261215090000_ExactClientMoneyWriteSafety.cs), [Integration regression](../../tests/AgriSage.IntegrationTests/Infrastructure/Persistence/ExactClientMoneyWriteSafetyTests.cs), [popup bảng giá](D:/Capstone/Management-Webs/src/features/price-lists/PriceListItemsModal.tsx).

Cache: [CatalogReadCache.cs](../../src/AgriSage.Infrastructure/Caching/CatalogReadCache.cs), [RedisOptions.cs](../../src/AgriSage.Infrastructure/Caching/RedisOptions.cs), [CatalogCacheTests.cs](../../tests/AgriSage.IntegrationTests/Infrastructure/Caching/CatalogCacheTests.cs). Helper cũ đặt `Redis:ConnectionString`, trong khi code thực tế dùng `Redis:Url`/`REDIS_URL`. Tôi đã bỏ sót kiểm tra cấu hình hiệu lực khi dùng lại helper. KeyPrefix hiệu lực của môi trường Development là `agrisage:development:catalog:v1:`. Lượt chạy bị ảnh hưởng không dùng làm bằng chứng Local-only; không liên hệ hoặc thay đổi hệ thống ngoài Local để xử lý sự cố.

## Từng mục lịch sử

Danh sách gốc có **21 dòng: 20 tồn đọng và 1 trường hợp không có căn cứ sửa**. Không có P0 mới được chứng minh trong 20 mục này; phân loại dựa trên ảnh hưởng dữ liệu hiện có, không phải chấp thuận toàn hệ thống.

`Hxx` là thứ tự dòng trong JSON gốc. [history-investigation.json](D:/Capstone/output/currency-local-completion-20261215/history-investigation.json) lưu đầy đủ ID, dữ liệu phiếu/dòng, chuỗi ledger của mọi lô liên quan, số dư theo từng bước, lỗi chronology và kiểm tra hash upload. Script [review-history.py](../../scripts/currency/review-history.py) chỉ đọc Database Local trong transaction READ ONLY, dùng Decimal và không sinh số thay thế.

| Mục | Mức | Chứng từ | Kết quả và điều kiện còn thiếu |
|---|---|---|---|
| H01 | P1 | GR-20261203-0001 | Giá 15,50 đ có nguồn HD-NCC-01 nhưng chưa có hóa đơn gốc xác minh quy cách/tiền phải trả. Giữ nguyên. |
| H02 | P1 | GR-20261203-0002 | Giá 15,50 đ có mã NCC-001; chưa thể suy ra là 15 đ, 16 đ hay 15.500 đ. Giữ nguyên. |
| H03 | P1 | GR-20261205-0002 | 8 dòng giá lẻ; thiếu file/hóa đơn gốc để xác minh giá và tổng phải trả NCC. Giữ nguyên. |
| H04 | P1 | GR-20261205-0003 | 1 dòng giá lẻ 447683,45 đ; thiếu chứng từ gốc. Giữ nguyên. |
| H05 | P1 | GR-20261207-0005 | 1 dòng giá lẻ 103085,19 đ; thiếu chứng từ gốc. Giữ nguyên. |
| H06 | P1 | GR-20261207-0004 | Hash file upload kiểm tra lại khớp. 95 bao đạt và tổng cũ khớp nội bộ; file upload không xác minh tiền thực trả NCC. Giữ nguyên. |
| H07 | P1 | GR-20261207-0003 | Hash file upload kiểm tra lại khớp. Phiếu đã REVERSED; không viết lại phiếu/đảo phiếu từ việc làm tròn giá. Cần hóa đơn NCC. |
| H08 | P1 | Lô LUADT2608-01 | Ledger và tồn đều 0; chuỗi theo posted_at có 11 bước snapshot không khớp số dư cộng dồn. Cần xác minh thứ tự ghi sổ/chứng từ, không nhập thêm 12 đơn vị hoặc sửa snapshot cuối. |
| H09 | P2 | GR-20260803-0002 | Chênh 0,000016 đ khớp chính xác công thức nhân base cost đã làm tròn. Có lệch chronology ở lô liên quan; chưa replay/sửa lịch sử. |
| H10 | P2 | GR-20261205-0005 | Chênh 0,000016 đ khớp công thức trên. Chưa sửa lịch sử; cần replay đầy đủ ảnh hưởng xuất/hoàn/đảo và báo cáo. |
| H11 | P2 | GR-20260901-0002 | Chênh 0,000016 đ khớp công thức; có lệch chronology. Giữ nguyên để đối soát chuỗi. |
| H12 | P2 | GR-20261201-0002 | Chênh 0,000016 đ khớp công thức. Chưa có journal replay/rollback từng bút toán lịch sử. |
| H13 | P2 | GR-20260601-0002 | Chênh 0,000008 đ khớp công thức; có lệch chronology. Giữ nguyên. |
| H14 | P2 | GR-20261122-0002 | Chênh 0,000008 đ khớp công thức. Cần replay ảnh hưởng; không cộng chênh vào tồn hiện tại. |
| H15 | P2 | GR-20261210-0007 | Chênh 0,000092 đ khớp công thức. Cần replay ảnh hưởng; không tự sửa từng posting riêng. |
| H16 | P2 | GR-20261103-0002 | Chênh 0,000008 đ khớp công thức. Chưa sửa lịch sử. |
| H17 | P2 | GR-20260702-0002 | Chênh 0,000008 đ khớp công thức; có lệch chronology. Giữ nguyên. |
| H18 | P2 | GR-20261004-0002 | Chênh 0,001600 đ khớp công thức; là phần lớn tổng chênh. Không coi đây là khoản tiền cần thu/hoàn. Cần replay vốn. |
| H19 | P2 | GR-20261002-0002 | Chênh 0,000016 đ khớp công thức. Chưa sửa lịch sử. |
| H20 | P2 | GR-20261005-0001 | Chênh 0,000016 đ khớp công thức. Chưa sửa lịch sử. |
| H21 | P2 | HT-OD-20261027-0001 | Giữ nguyên kết luận: hai refund CASH gắn hai payment khác nhau; mã biên nhận chung không chứng minh giao dịch trùng. Không thuộc 20 mục cần đổi lịch sử. |

Tổng chênh 12 phiếu vẫn **0,001820 đ**. Từng phiếu khớp phép tính nguyên nhân gốc; điều đó chứng minh một sai số tính vốn nội bộ, không xác minh dòng tiền thực trả NCC. Bản điều tra mới cũng chỉ rõ chronology của một số lô liên quan, thay vì chỉ xét số dư cuối.

Riêng H08: SALE `SM-20260925-0005` có ngày posted 25/09 và after=0, nhưng các SALE có ngày sau đó tiếp tục ghi số dư dương đến 12 đơn vị/173.160 đ. Các movement được xuất có `stocktake_id=null`; **chưa có bằng chứng đây là lỗi kiểm kê**, và ngày posted/created_at/UUID không tự chứng minh thứ tự commit thực tế. Không lựa chọn một thứ tự giả định để sửa giá vốn.

## Backup, rollback và bảo toàn

- Backup trước migration: [before.dump](D:/Capstone/output/currency-local-completion-20261215/before.dump), SHA-256 `26fc4340702d14c15d0377198a24d80ef6bd083d79cd4fc0ccedc22d96a55247`.
- Phục hồi vào Database mới `currency_completion_restore_20261215`, không ghi đè bản chính. Up, kiểm tra write policy, Down, và dry-run transaction ROLLBACK đều thực hiện trên bản phục hồi.
- Sau Down và dry-run, digest **toàn bộ dòng của cả 103 bảng public** khớp trước sửa, kể cả các cột không phải numeric. [rollback-reconciliation.log](D:/Capstone/output/currency-local-completion-20261215/rollback-reconciliation.log), các `rehearsal-*-digests.json`, [Up](D:/Capstone/output/currency-local-completion-20261215/migration-up.sql), [Down](D:/Capstone/output/currency-local-completion-20261215/migration-down.sql).
- Sau apply trên `currency_current_local`, chỉ bảng `__EFMigrationsHistory` khác. Mọi bảng nghiệp vụ giữ nguyên toàn bộ hash/row count. [full-row-conservation.json](D:/Capstone/output/currency-local-completion-20261215/full-row-conservation.json), [numeric-conservation.log](D:/Capstone/output/currency-local-completion-20261215/numeric-conservation.log).
- Kiểm tra cuối sau khi tiếp tục lúc 19 giờ vẫn khớp toàn bộ dòng với trạng thái sau migration, không phát sinh đổi tiền trên bản chính. Backup cuối có tên UTC/GUID riêng và SHA-256 trong [final-backup.json](D:/Capstone/output/currency-local-completion-20261215/final-backup.json). [final-canonical-digests.json](D:/Capstone/output/currency-local-completion-20261215/final-canonical-digests.json), [final-numeric-conservation.log](D:/Capstone/output/currency-local-completion-20261215/final-numeric-conservation.log).
- COD `DL-20261210-0025` vẫn là bản sửa có xác nhận từ lượt trước. Replay hai lần xác minh đủ bốn journal entry và các giá trị hiện tại, không ghi thêm khoản thu/phân bổ. Giữ remitted=0 do thiếu xác nhận nộp tiền. Các `cod-repeat-*.log` được lưu.
- Các Database test/clone mới có tên `currency_completion_*_20261215`; E2E không ghi vào bản audit chính. Không xóa bản gốc hoặc chứng từ QA để tạo kết quả đối soát đẹp.

## Đối soát nghiệp vụ và client

Audit SQL hiện tại giữ nguyên nhóm ngoại lệ lịch sử; không phát hiện sai lệch mới theo các quy tắc đang có về tổng đơn/chi tiết, thu/phân bổ, hoàn vượt thu, COD/payment, công nợ/ledger, vốn/tồn có dấu, chiết khấu và tiền ngoài VND. [before-audit.json](D:/Capstone/output/currency-local-completion-20261215/before-audit.json), [after-audit.json](D:/Capstone/output/currency-local-completion-20261215/after-audit.json).

Snapshot audit: 49 hóa đơn, 15 cột JSON, 803 money leaves, 0 findings. Không sửa PDF/JSON đã phát hành. [snapshot-audit.json](D:/Capstone/output/currency-local-completion-20261215/snapshot-audit.json).

Số nguồn của bản audit chính không đổi sau migration, kỳ năm 2026 theo hợp đồng báo cáo hiện tại:

| Chỉ tiêu | Giá trị (đ) |
|---|---:|
| Giá trị giao hàng | 1.049.559.250 |
| Giá vốn báo cáo | 840.258.944 |
| GrossProfit theo API | 209.300.306 |
| Giá trị trả hàng | 7.252.000 |
| Doanh số thuần | 1.042.307.250 |
| Thu | 1.847.437.750 |
| Hoàn | 19.107.500 |
| Thu ròng | 1.828.330.250 |
| Công nợ | 28.011.500 |
| Tồn theo vốn nội bộ | 1819811007,287564 |

[canonical-report-source-totals.json](D:/Capstone/output/currency-local-completion-20261215/canonical-report-source-totals.json). `GrossProfit` vẫn là giao hàng trừ giá vốn trước trả hàng theo hợp đồng đang có; không diễn giải là lợi nhuận kế toán sau trả hàng/chi phí. Chưa có sổ phụ/cashbook/phiếu chi NCC để nghiệm thu tiền thực tế.

E2E mới dùng `currency_completion_e2e_20261215` và API `127.0.0.1:55229`:

- Management công nợ hiển thị số từ API; POS preview bằng tổng dòng, checkout thật và xuất kho. [real-browser-evidence.json](D:/Capstone/output/currency-local-completion-20261215/real-browser-evidence.json).
- Farmer Web checkout → thanh toán PAID mô phỏng → hủy; Management upload proof Local, hoàn đúng số tiền, gọi complete lại không làm tăng tổng hoàn. [farmer-web-full-evidence.json](D:/Capstone/output/currency-local-completion-20261215/farmer-web-full-evidence.json), [management-refund-evidence.json](D:/Capstone/output/currency-local-completion-20261215/management-refund-evidence.json).
- Farmer Mobile live Orders/Debt/Returns: 38 kết quả đạt, API/PostgreSQL thật. Các bài công nợ tài khoản mới và trả đơn chưa giao không thay thế E2E thành công với khoản nợ/hàng đã giao.
- Android: lượt cuối `--no-enable-impeller --enable-software-rendering` trên AVD QA riêng ở ổ D đạt luồng đăng ký/xác minh Local → giỏ/checkout → **bấm PAID mô phỏng và chờ thành công** → hủy. Log có trạng thái PAID và CANCELLED, không tính chỉ mở trang pending là thành công. Nhóm profile/AI được skip rõ ràng theo `E2E_CURRENCY_ONLY=true`. [android-currency-skia.log](D:/Capstone/output/currency-local-completion-20261215/android-currency-skia.log).

Đã bù trừ đủ **18 đơn QA** qua API nghiệp vụ: hai POS 45.000 đ trả/hoàn và 16 đơn Web/Mobile hủy/hoàn. Tổng thu và hoàn đều **765.000 đ**, ròng 0; nhập lại chính xác **66497,371844 đ** vốn của hai POS. Tất cả 561 số dư lô gốc (on-hand/reserved/cost) và 15 tài khoản nợ gốc khớp bản audit chính. Doanh số thuần, thu ròng, công nợ và tổng vốn tồn không đổi. Các cột trước trả hàng tăng đúng POS: giao +90.000 đ, vốn báo cáo +66.498 đ, GrossProfit +23.502 đ, trả +90.000 đ; không gọi GrossProfit đó là lợi nhuận sau trả hàng. [qa-conservation.json](D:/Capstone/output/currency-local-completion-20261215/qa-conservation.json), [client-qa-lifecycle-reconciliation.json](D:/Capstone/output/currency-local-completion-20261215/client-qa-lifecycle-reconciliation.json), [qa-pos-unwind](D:/Capstone/output/currency-local-completion-20261215/qa-pos-unwind-55229.json).

SQL độc lập trên clone sau bù trừ khớp API sales DAY/PRODUCT/STAFF/CUSTOMER_GROUP, từng tổng dòng bằng tổng báo cáo; thu/hoàn cũng khớp. [report-api-reconciliation.json](D:/Capstone/output/currency-local-completion-20261215/report-api-reconciliation.json), [log cuối](D:/Capstone/output/currency-local-completion-20261215/report-api-reconciliation-complete.log).

## Kiểm thử và giới hạn

| Nhóm | Kết quả lượt này | Bằng chứng |
|---|---|---|
| Backend build | Đạt sau sửa cache, 0 error; 6 warning có sẵn được giữ | `backend-build-final.log` |
| Unit Backend | 1.347 đạt, 0 lỗi/skip | `unit-final.trx`, `unit-final.log` |
| Integration toàn bộ cuối | 2.032 đạt, 0 lỗi, 22 skip trong 2.054; baseline test riêng, Redis tắt, scheduler của HTTP fixture tắt | `integration-minimal.xml`, `integration-minimal.log` |
| Integration trên copy lịch sử | 2.024 đạt, **8 lỗi**, 22 skip; giữ riêng, không đổi thành pass | `integration-guarded.xml`, `integration-guarded.log` |
| Cache/guard Redis | 28/28 đạt, 0 skip; không dùng Redis thật | `cache-guard.xml` |
| Packaging/concurrency opt-in cuối | 18/18 đạt trên clone/schema mới, có migration tiền mới; tổng Integration Local có 2.050 ca riêng biệt được thực thi | `packaging-final.xml` |
| Guard tiền/rollback riêng | 1/1 đạt; Up/Down/Up, biên dương/âm, giữ tiền cũ và vốn 6 chữ số | `money-boundary.xml` |
| Flutter mặc định | 1.024 đạt, 369 skip opt-in; không tính skip là đạt | `mobile-all-tests.log` |
| Flutter toàn nhóm live cuối | 124 đạt, 0 lỗi, 3 skip điều kiện dữ liệu/background; API thật qua proxy giãn tần suất, backend429=0 | `mobile-all-live-final.log`, `paced-api-guarded.log` |
| Flutter Returns kiểm chứng thêm | 10/10 đạt sau sửa khóa ảnh fixture; 422 thực sự do fulfillment source, không còn do URL ảnh | `mobile-live-returns-verified.log` |
| Flutter chẩn đoán với ảnh Local | 10/10 đạt, URL ảnh tải được từ file host loopback | `mobile-diagnosis-local-files.log` |
| Flutter screenshot opt-in | **166 đạt, 76 ca lỗi / 108 lần so ảnh khác**; không update golden | `mobile-visual.log`, `visual-review-queue.json`, `Farmer-Mobile/test/visual/failures/` |
| Android E2E tài chính sau guard | Đạt với Skia/software rendering (runner +2, ~1 skip profile/AI); API thật qua proxy loopback, đã PAID rồi hủy | `android-currency-guarded.log` |
| Management build/type/lint | Đạt; lint có warning | các `management-*-final.log` |
| Farmer Web build/lint | Đạt; lint có warning | `farmer-build.log`, `farmer-lint.log` |
| Browser tiền/nghiệp vụ | Currency, MoneyInput, POS chiết khấu/quy cách/COD, giá sản phẩm, hóa đơn, công nợ, hạn mức đạt; bảng giá sau sửa đạt; list-report 11 checks; return compensation/source đạt | các `management-*.log` |
| Farmer browser fixtures | MoneyInput đạt; giỏ 8 checks; trả 14 checks; đổi 10 checks | `farmer-cart-final.log`, `farmer-returns-configured.log`, `farmer-exchanges-configured.log` |

Các browser fixtures có intercepted API được phân biệt với E2E API thật. Không đổi assertions gốc để né lỗi; thêm regression cho code mới, cấu hình lại môi trường và sửa provider fixture theo đúng hợp đồng. [acceptance-summary.json](D:/Capstone/output/currency-local-completion-20261215/acceptance-summary.json) tổng hợp kết quả có máy đọc được. 22 skip Integration gồm 18 packaging đã chạy riêng và 4 nhóm Storage/model thật không đủ điều kiện Local; không tính 4 nhóm đó là đạt. Ba skip Mobile live là dữ liệu chưa có ca bán không giá và hai ca thông báo thật khi background worker tắt.

Lỗi cần giữ lại:

1. Screenshot 76 ca: ảnh công nợ đối chiếu trực tiếp cho thấy số tiền giữ nguyên, khác cách đặt khoảng trắng trước `đ`; các ảnh khác có khác biệt lớn, chưa review hết. Chưa được cập nhật baseline hoặc coi toàn bộ là chỉ khác font. Không có phê duyệt giao diện/ảnh chuẩn mới.
2. `Management-Webs/scripts/test-inventory-workflows.mjs`: timeout empty state ở lượt đầu. Bản debug chỉ thêm in UI khi lỗi và ba lượt chạy lại script gốc đều đạt. Chưa chứng minh được nguyên nhân timeout ban đầu; giữ log như kết quả không ổn định, không tuyên bố đã sửa nguồn lỗi kiểm kê.
3. `Management-Webs/scripts/test-exchanges.mjs`: timeout textbox `Tên sản phẩm thay thế` ngay lúc tạo IN_STORE. UI hiện nêu phải kiểm tra hàng cũ trước khi chọn hàng mới. Test này chưa được cập nhật/kiểm chứng theo toàn bộ hợp đồng hiện tại; vẫn là **không đạt** trong lượt này.
4. Một số lệnh đầu chưa cung cấp đúng biến môi trường Playwright/port riêng của script hoặc thiếu credential của container. Lỗi được lưu; các lượt cấu hình lại có hậu tố `configured`/`final`. Không cài thêm provider để chạy vào Dev. Credential QA Local được tạo riêng, lưu DPAPI ngoài Git, không đưa vào báo cáo.
5. Storage Supabase thật và công cụ đánh giá ảnh/model thật không đủ điều kiện trong phạm vi Local; không bật opt-in đụng môi trường ngoài. Nhóm notification cần dữ liệu do background worker sinh có giới hạn vì host test tắt background jobs để không tự đổi lịch sử clone.
6. Lượt Mobile live ban đầu: 44 đạt, 1 skip, 11 lỗi do rate limit/setup và widget plugin. Giữ `mobile-all-live.log`. Lượt có guard kế tiếp 123 đạt, 3 skip, 1 lỗi tải ảnh vì URL giả `storage.local` không resolve (`mobile-all-live-guarded.log`). Sau khi provider fixture phục vụ ảnh ở loopback, nhóm diagnosis 10/10 và **toàn bộ Mobile live 124 đạt, 0 lỗi, 3 skip**. Proxy chỉ giãn tần suất và chuyển tiếp response API thật; không tăng rate limit, bỏ assertion hay chuyển lỗi thành skip.
7. Android: hai lượt emulator native mất VM service; AVD riêng ở D trả exit `-1073741819` (Windows access violation). Một lượt khởi động lại còn bị từ chối vì thiếu dung lượng ổ C. AVD mới trên D cùng render phần mềm hoàn tất E2E; không xóa dữ liệu AVD của người dùng để lấy chỗ. Chưa xác minh renderer native ổn định.
8. `integration.log` chạy tuần tự chưa hoàn tất, không có kết quả đầy đủ. `integration-parallel.log` bị dừng khi phát hiện cache ngoài Local; không dùng làm bằng chứng nghiệm thu. Lượt `integration-guarded` hoàn tất trên copy lịch sử: **2.024 đạt, 8 lỗi, 22 skip**. Không đổi test để che kết quả lỗi.
9. Tám lỗi trên copy lịch sử: hub nhận event khác trước marker; checkout test dùng `Single` cho thông báo có nhiều người nhận hợp lệ; SMS fixture trùng SĐT cố định đã tồn tại; batch dọn phiên 100 bản ghi chưa tới bản ghi vừa tạo; số reminder 264 thay vì 5; audience có thành viên cửa hàng cũ; hai test seed tham chiếu gặp 55 disease thay vì baseline 5. Không xóa dữ liệu lịch sử để ép các con số đó. `RealtimeHttpTests` chạy riêng với scheduler tắt đạt 3/3. Baseline test cuối được clone từ `currency_acceptance_tests_v2` (1 user, 0 orders/notifications/debt entries), migrate guard mới, và chạy toàn bộ không đổi assertions: 2.032 đạt, 0 lỗi. Worker tests vẫn được thực thi bằng fixture/Enabled options riêng; tắt scheduler của HTTP fixture ngăn event nền không thuộc ca test.
10. Test Returns live trước khi sửa provider đã nhận 422 vì key `local-test` không đúng quy cách key ảnh do server sinh, dù test tổng hợp hiển thị pass. Đã đánh dấu giới hạn đó, sửa **provider fixture ngoài source sản phẩm** để trả key `yyyy/MM/<32 hex>.png`, và chạy nguyên nhóm lại 10/10. Log cuối xác minh lỗi: `The fulfillment source does not belong to this fulfilled order item.` Không dùng lỗi upload ảnh thay bằng chứng từ chối hàng chưa giao.

## Điều kiện nghiệm thu còn thiếu

1. Hóa đơn/phiếu giao nhận/chứng từ NCC cho H01–H07 và quyết định có căn cứ về giữ lịch sử hoặc chỉnh số tiền. Chưa có câu trả lời/chứng từ mới trong lượt này.
2. Thứ tự ghi sổ đã xác minh cho H08 và các lô có chronology lệch; kế hoạch replay cho H09–H20 phải bao gồm mọi xuất, hoàn, write-off, đảo, snapshot và ảnh hưởng báo cáo, có journal/rollback riêng. Lượt này **chưa sửa 20 mục lịch sử**.
3. Giải quyết hoặc review đầy đủ 76 ca screenshot lỗi (108 lần so ảnh), test đổi hàng Management và kết quả không ổn định kiểm kê. Ba ca Mobile còn skip thiếu dữ liệu/no-price hoặc thông báo nền thật; 4 Integration ngoài Local không được chạy. Android tài chính chỉ được xác nhận trên cấu hình software rendering đã ghi rõ.
4. E2E API thật thành công đủ các tổ hợp nhập nhiều lô/kiểm kê, cấp hạn mức và thu nợ, giao từng phần/COD, đổi/trả trên từng client. Các test Backend hoặc test UI intercept không thay thế những tổ hợp UI thật còn thiếu.
5. Xác nhận ý nghĩa lợi nhuận và đối chiếu chứng từ ngoài hệ thống nếu cần nghiệm thu kế toán thực tế. Không dùng tính nhất quán DB/API thay cho bằng chứng tiền mặt/ngân hàng.
6. Đánh giá sự cố Redis ngoài Local theo phạm vi nêu trên; không có bằng chứng hoàn tác/đối soát cache remote và không được cấp quyền thực hiện việc đó trong yêu cầu Local-only. Mọi kết luận về các consumer ngoài Local vẫn bỏ ngỏ.

Không commit hoặc triển khai. Kết quả hiện tại là sửa và kiểm chứng phần có đủ căn cứ, cùng danh sách blockers; **không phải biên bản nghiệm thu toàn bộ**.

Các test sinh/cập nhật screenshot trong `Management-Webs/artifacts/sales-fulfillment-cod/` và `Farmer-Mobile/test/visual/failures/`; đây là artifact kiểm thử, không có cập nhật golden tự động. Các file này vẫn ở Local để review.

Đã thu hồi 6 phiên đăng nhập QA do lượt chạy này tạo trên clone E2E, kiểm tra đúng UUID và user trước khi thu hồi; giữ nguyên bản ghi để truy vết (`owned-session-cleanup.json`). API, proxy và file host QA đã dừng; PostgreSQL Local trên `127.0.0.1:55441` và các backup/clone được giữ để review. Manifest SHA-256 của bằng chứng cấp thư mục nằm trong `evidence-manifest.json`; loại trừ credential, token và các thư mục runtime.
