# AgriSage — kết quả audit Local, 20/12/2026

**Chưa đủ bằng chứng nghiệm thu toàn bộ.** Regression cuối sau bản vá đã hoàn tất; còn78test Golden chưa đạt, baseline chưa được phê duyệt,4test Storage/AI bị chặn và các chuỗi UI chuyên biệt chưa chạy được ghi rõ trong ma trận. Không chuyển những ô đó thành Đạt từ kết quả API/client khác.

Mốc kết quả hiện hành là [local-accept20-security](D:/Capstone/.runlogs/local-accept20-security), không phải các lượt trước bản vá. [Ma trận theo nghiệp vụ/client/môi trường](D:/Capstone/.runlogs/local-accept20-security/ACCEPTANCE-MATRIX.md), [kết quả máy đọc và tên test](D:/Capstone/.runlogs/local-accept20-security/results.json), [gallery114cặp](D:/Capstone/.runlogs/local-accept20-security/golden-review/index.html).

| Bộ kiểm tra cuối | Kết quả thực tế | Bằng chứng trong local-accept20-security |
|---|---|---|
| Backend Unit | Đạt1.432/1.432,0skip | unit-accept-final.trx |
| Integration chung | Đạt2.090,0lỗi,4test ngoài môi trường Bị chặn;13,7273phút | integration-accept-final.trx/.log |
| Đối chiếu27lỗi cũ | Đủ27tên đều Passed ngay trong lượt chung trên | integration-original27-coverage.json |
| Web toàn bộ | Đạt88/88script, gồm negative tests của scope guard | web-serial-final-results.tsv |
| Native Android | Đạt cả7target,10lượt/stage,11testWidgets; Backend/PG thật | native-completed.txt, android-results.tsv, android-*.log |
| Mobile Unit | Đạt1.051;369opt-in được chạy riêng đủ369 | mobile-unit-final.jsonl, results.json |
| Mobile Live | Đạt127/127,10file,0lỗi/skip | live-results.tsv, live-*test.jsonl |
| Golden | Chưa đạt:164đạt/78lỗi;114pixelmismatch,24thông báo tổng hợp khớp từng test,0exception gốc khác | mobile-golden-final.jsonl, golden-failure-classification.json |
| Baseline |258ảnh giữ nguyên hash sau lượt cuối; chưa được duyệt | results.json mục baseline |
| Build/lint/types Web | Đạt đủ6kiểm tra | web-checks-accept-final.tsv |
| Mobile analyze/APK |0issue, buildDebugLocal đạt; không tìm thấy QAcredential đã biết trong các biểu diễn đã kiểm | mobile-final-results.tsv, mobile-apk-known-credential-check.json |
| Diff/source/HEAD |4repo diff-check đạt;206file source/config/test giữ hash; fetch cuối0ahead/0behind | final-source-verify.log, heads-final.json, *diff-check-exit.txt |

Các sửa chính gồm isolation cho27test cũ; guard Web mặc định soHEAD được giữ, thêm mốc chức năng bất biến kèm SHA cho audit hỗn hợp và các ca negative; Native xóa trạng thái giữa hai luồng độc lập và đọc OTP bằng Admin Local trong khi đường ẩn danh vẫn404; tách Admin setup catalog/Owner thao tác nhập hàng; nhãn KPI **Thu ròng** dùng netReceivedAmount với footer gross/refund đúng như báo cáo; vá dependency có cảnh báo ở hai Web và Backend. Chi tiết phiên bản, nguồn maintainer và runtime tối thiểu tại [báo cáo dependency](dependency-security-20261220.md). Không thay năm quyết định nghiệp vụ.

E2E thật sau vá đã chạy lại POS ba lịch trả/thu tiền mặt; mua CREDIT Native→xác nhận/điều phối/tài xế giao→FarmerWeb; gia hạn/khiếu nại/giữ nguyên; trả đơn đã trả đủ→lấy hàng/nhận/kiểm tra/nhập kho/hoàn600.000có chứng từHTTPS và giữ khoản nợ khác600.000; quá hạn/ngoại lệ Owner/giãn ba kỳ/thu đủ5.600.000; đổi600.000→640.000thu40.000 và600.000→540.000hoàn60.000; nhập/đảo/trả NCC/kiểm kê/bán chéo client; hóa đơn issue/replay/PDF/menu email/phân quyền. Có38log kiểm chứng snapshot, APIJSON/SQLCSV/Excel xuất tạm và ảnh chụp. Các loại UI chưa có chuỗi thiết bị riêng được nêu trong ma trận, không ký thay bằng test khác.

Đo tải cuối trên1.004khách Local:240yêu cầu đọc đều200,62yêu cầu thu tiền đều201 tạo61phiếu, giảm đúng610.000; request đồng thời cùng khóa trả cùng id. P95 cao nhất trong các nhóm đọc219,98ms, ghi508,53ms; tối đa10đồng thời. Khoản nợ10/100dòng đều13truy vấn, tài khoản10/100dòng đều10; financial-statement1.004khách dùng29. Hai màn danh sách thực1.004tài khoản/1.006khoản nợ chuyển trang/tìm kiếm/số tiền khớp API. Đây là phạm vi đo hữu hạn, không phải SLA Production hay chứng nhận toàn bộ endpoint không N+1. `performance-summary.json`, `query-counts.json`, `performance-explain-deep-page.json` lưu số liệu.

Đã review114cặp Before/After qua19sheet và kiểm lại hash với kết quả Golden mới. Ảnh mới có cùng byte với bộ đã review nên kế thừa nhận xét; không suy ra phê duyệt thiết kế. [verification.json](D:/Capstone/.runlogs/local-accept20-security/golden-review/verification.json) ghi rõ nguồn review.78assertion soảnh vẫn lỗi đúng thực tế, không sửa baseline để cho qua.

Ba test Storage thật yêu cầu upload/delete trên Supabase Dev, trái phạm vi được phép; test AI evaluation cần dataset có nhãn/model/provider thực được phép. Tất cả bốn được ghi **Bị chặn**, không gọi fixture loopback hay PNG/icon QA là kết quả provider/AI thật. payOS/SMS trong E2E là chế độ mô phỏng nhà cung cấp, còn HTTP/PG/sổ cái là Local thật.

Lượt đầu trước đó có một500ở ca Diagnosis; không có exception gốc nên nguyên nhân **chưa được chứng minh**. Ca này đã đạt trong cả lượt chung trước vá và lượt chung sau vá hiện hành. Không quy kết OOM/database/Redis từ suy đoán; TRX lỗi cũ được giữ, test host nay ghi exception/SQLstate an toàn nếu tái diễn. Các lỗi harness/quota429 và lượt dừng chưa hoàn tất được lưu riêng, không ghép retry để thành lượt chung đạt.

SDK10.0.405/runtime10.0.16 được đặt riêng trong `D:/Capstone/.tools`, không thay cài đặt toàn máy. API yêu cầu runtime tối thiểu10.0.16 và đã xác minh host cũ từ chối. Runner dùng `local-accept20-security/use-sdk.ps1`. npm/NuGet audit sau vá không còn package bị cảnh báo; kiểm tra163dependency hosted của Pub hoàn tất0lỗi lookup/0phiên bản bị ảnh hưởng. Các scan này không chứng minh không còn mọi loại lỗ hổng.

Không commit/push, triển khai Dev/Supabase/Production hoặc giao dịch tiền thật. Không sửa DOCX, Excel chính thức hay SRS; các workbook bằng chứng là file xuất mới của test Local.

## Nhật ký trước khi khóa kết quả — chỉ để truy vết

Chưa kết luận nghiệm thu. Thư mục bằng chứng: `D:/Capstone/.runlogs/local-accept20`.
Mốc source của bốn repository nằm trong `heads.json`. Fetch xác nhận không có
commit mới hơn trên origin/main tại đầu lượt này. Các thay đổi Local được giữ lại.
Năm quyết định trong `credit-acceptance-20261219.md` tiếp tục áp dụng nguyên vẹn.

## Guard Web

Đã kiểm tra lịch sử: guard được đưa vào bài kiểm tra dành cho thay đổi chỉ liên
quan trình bày, cấm thay đổi các module chức năng so với HEAD. Lượt audit hiện
tại bao gồm thay đổi API/utils đã có regression riêng, nên dùng mốc chức năng
được đóng băng trước lượt này thay cho HEAD đối với chính những file được ghi hash.
Mặc định guard vẫn so với HEAD; không có tùy chọn bỏ kiểm tra. Hash manifest,
HEAD, file thêm/xóa/sửa và các file ngoài manifest đều được kiểm tra.

Mốc `.runlogs/pull-review/source-state.json`, SHA-256
`a129612263ae9bcaa6f282279dcc1f4ce3d37546f6c33d0cce07e992a336c99f`,
được ghi trước lần sửa guard, kèm kết quả regression trong `pull-review/results.json`.
Mốc này không phải Golden baseline và không thay thế phê duyệt nghiệp vụ.
Negative tests của guard đạt. Toàn bộ 21 nhóm browser assertion của presentation
đạt, giữ nguyên kiểm tra sidebar, thứ tự menu và phân quyền so với HEAD.

## Golden

Đã review lại đủ 114 cặp Before/After, đối chiếu hash với ảnh lỗi đang có.
Contact sheet cũ tạo trước khi sửa fixture được phát hiện đã cũ; 19 sheet mới tại
`local-accept20/golden-review` được dựng từ ảnh riêng có hash khớp và đã xem đủ.
Các sửa dữ liệu đã hiện đúng: tổng nợ 4.500.000, hạn trả từng khoản, quy cách chai
thuốc, phép đối trừ 780.000−300.000−430.000=50.000, CREDIT giữ một chuyến,
ảnh fixture hiển thị đầy đủ và lỗi server còn đọc được sau cuộn.

Người dùng chưa phê duyệt baseline. Không sửa baseline, không dùng tùy chọn update.
Golden vẫn Chưa đạt/Bị chặn phê duyệt; không chuyển 78 test lỗi thành Đạt bằng
nhận xét thủ công. Kết quả chạy lại cuối cùng sẽ được bổ sung.

## Môi trường và giới hạn bằng chứng

Backend chạy với environment `Local`, HTTP loopback; PostgreSQL Docker thật tại
127.0.0.1:55948. Các DB mới có tiền tố `local_accept20_`, tách khỏi dữ liệu lần trước.
Native là emulator Android thật, gọi 10.0.2.2; không thay repository hay HTTP response
trong các ca công nợ, thanh toán, đặt hàng, gia hạn và trả hàng chuyên biệt.
payOS/SMS dùng chế độ mô phỏng được backend hỗ trợ, không gửi ra nhà cung cấp.
File storage dùng server loopback hỗ trợ giao thức HTTP; không chứng minh Supabase thật.
Ca app_flow tổng quát có picker PNG 1×1 được khai báo sẵn, phải phân biệt với ca
trả hàng dùng Android photo picker thực tế.

Ba test Storage opt-in ghi rõ sử dụng Supabase Dev và có upload/delete. Người dùng
cấm cập nhật Supabase/Dev nên không được bật các test đó trên cấu hình bên ngoài.
Test đánh giá AI cần ảnh có nhãn theo crop/disease và nhà cung cấp/model thật;
không có bộ đánh giá được cung cấp trong lượt này. Cả bốn là Bị chặn, không phải Đạt.
Không đưa loopback storage hoặc đường lỗi AI vào kết quả của bốn test này.

## Kết quả đang tích lũy

| Phạm vi | Trạng thái | Bằng chứng |
|---|---|---|
| Backend Release build | Đạt, 0 lỗi | backend-build.log |
| Backend Unit | Đạt 1.432, không skip | backend-unit.log, unit-final.trx |
| Integration đầy đủ cùng lượt | Đạt 2.090, 0 lỗi; 4 test ngoài môi trường Bị chặn, 14,657 phút. Lượt đầu 2.089 đạt/1 lỗi được giữ nguyên | integration-diagnostics-full.trx/.log; integration-first-full.trx |
| Toàn bộ script Web | Đạt 88/88 | web-final-results.tsv |
| Native đối chiếu POS/quote hai DB | Đạt | android-credit.log |
| Native xem trước phân bổ | Đạt sau chuẩn hóa fixture | android-debt.log; giữ android-debt-fixture-failure.log |
| Native trả hết nợ 3,6 triệu | Đạt, số dư về 0 | android-settle.log, settle-before/after-verify.log |
| Native checkout 600.000 mua chịu | Đạt | android-online.log |
| Management xác nhận/bàn giao, tài xế giao, Farmer Web nợ 600.000 | Đạt trọn lượt | native-delivery.log, ba snapshot/verify theo mốc |
| Native xin gia hạn → Management phê duyệt | Đạt hai bước đầu, chưa gán Đạt cả vòng đời | android-lifecycle-request.log, debt-lifecycle-approve.log và snapshot/verify |
| POS ba cách mua chịu và thu tiền mặt | Đạt cả 4 kịch bản trên DB mới | pos-results.tsv; pos-before/after-*-verify.log |
| Nhập hàng, đảo/trả, kiểm kê, thẻ kho, xuất Excel, trả NCC | Đạt cả lượt sau sửa đúng tài khoản harness | inventory-real-round2.log |
| Xuyên Management → POS → Farmer Web về sản phẩm/tồn kho | Đạt: tồn 2, giữ 0, chờ nhập 9 | inventory-cross-app.log, inventory-fixture.json |
| Hai Web Type Check/Build/Lint | Đạt exit 0, còn warning được lưu nguyên văn | Management-Webs-checks.tsv, Farmer-Web-checks.tsv và log từng lệnh |
| Mobile Analyze | Đạt, 0 issue | mobile-analyze.log |
| Native trả hàng, nhập lại, hoàn tiền | Chưa chạy đủ lượt mới | chưa gán Đạt từ bằng chứng lần trước |
| Hiệu năng tải đọc/ghi trên source hiện tại | Chưa chạy | DB local_accept20_perf đã chuẩn bị |
| Golden baseline | Bị chặn: chưa phê duyệt | review.json và chỉ thị người dùng |

Các ma trận chi tiết theo nghiệp vụ/client và kết quả regression cuối cùng sẽ
được hoàn thiện sau các bước còn lại. Không commit, push hay sửa tài liệu chính thức.

## Lỗi Integration đang truy nguyên

Lượt đầy đủ đầu tiên kết thúc 20,8627 phút với lỗi HTTP500 tại POST `/api/diseases`
trong `DiagnosisToAdvisoryEndToEndTests.A_crop_model_answers_its_crop_and_the_general_model_every_other_crop`.
TRX đầy đủ được giữ trong `integration-first-full.trx`; không ghép lượt chạy lẻ
để báo thành công. Chưa đủ bằng chứng quy lỗi cho thiếu RAM hoặc timeout.
Test host đã bổ sung ghi loại exception, stack và PostgreSQL SQLState vào output
của test; giữ logger/handler thật và không đưa SQL values, kết nối hay payload vào log.

Trong lúc chuẩn bị chạy lại, phát hiện User Secrets có Redis URL bên ngoài. Runner
Local hiện đặt tường minh `Redis__Enabled=false`, `Redis__RequireLoopback=true`;
không dùng cache ngoài. Kiểm tra TCP tiến trình khi rà cấu hình chỉ thấy loopback
55948/55949. Lượt chưa xong trước khi bổ sung guard này đã dừng, không được tính Đạt.
Lượt đầy đủ mới dùng cùng assertion và toàn bộ test, ghi bằng chứng riêng trong
`integration-diagnostics-full.log` và TRX cùng tên.

## Sửa harness nhập hàng

Lỗi đầu là không thấy nút “Lưu và duyệt” khi đăng nhập Admin. Source xác nhận UI
chỉ cho Store Owner thực hiện bước này. Harness nay dùng Admin cho chuẩn bị danh
mục, sau đó đăng nhập Store Owner thật và assert role trước luồng vận hành.
Không đổi quyền hay hiển thị nút để ép test đạt. Lượt mới chạy lại toàn bộ kịch bản
với mã sản phẩm riêng; lần lỗi ban đầu vẫn có trong `inventory-results.tsv`.

## Bổ sung lúc 01:24 — chưa phải kết luận nghiệm thu

- Native đã đạt các bước gia hạn → duyệt → khiếu nại → giữ nguyên → xác nhận trên Mobile; gốc 600.000 và vụ gốc không đổi. Các chặng Management có đối soát SQL/API/Excel.
- Đổi trả Native bằng Android photo picker thật: hai yêu cầu độc lập. Lượt đầu dừng tại hoàn tiền vì script thiếu chứng từ BANK_TRANSFER, sau đó gặp đúng lỗi HTTPS khi fixture trả HTTP. Không sửa validator. Đã chạy HTTPS proxy loopback bằng chứng thư localhost vốn có và đã được máy tin cậy; không cài chứng thư hay bỏ qua xác minh TLS. Phần chạy tiếp được ghi riêng, không tính là cả luồng đạt.
- Lượt mới từ đơn FULL_PAYMENT/PICKUP 600.000 Local đã chạy trọn: Native yêu cầu → Management duyệt/phân công → tài xế lấy hàng có ảnh → nhận/kiểm tra/nhập lại kho → tạo và hoàn tất khoản hoàn 600.000 có chứng từ → Farmer Web và Native xác nhận hoàn tất; khoản nợ khác vẫn 600.000. `native-return-management-round2.log`, `android-return-completed.log`, `native-return-*-verify.log`. Ảnh thư viện và ảnh đã tải lên có cùng toàn bộ pixel 192×192 dù byte khác do mã hóa lại; `native-return-photo-pixels.json`. Ảnh là tài sản mẫu cây lúa QA, không phải chứng cứ giao dịch thật. HTTPS localhost chỉ dùng cho phần Web; khả năng hiển thị URL localhost có chứng thư trên Android chưa được chứng minh bởi các assertion này.
- `invoices-real.log`: Đạt khách lẻ và khách đăng ký; phát hành lặp giữ snapshot/id, list metadata, PDF API/UI cùng SHA, menu email đúng phạm vi, Farmer 403. Không gửi email. `pos-after-inventory-final-verify.log` đạt sau nhập/trả NCC/bán chéo client.
- Sửa nhãn KPI từ Tiền thực thu thành Thu ròng cho số netReceivedAmount, kèm footer Thực thu/Hoàn; không đổi phép tính. `kpi-current.log` đạt toàn bộ số hiển thị trên hai bảng đối soát, tải Excel thật, so cùng snapshot API và SQL độc lập. Hiện gross received 4.200.000, refunded 1.200.000, net 3.000.000.
- Build/types/lint Management sau sửa KPI đều exit 0. Full Web cuối chạy đồng thời Native đã chủ động dừng do RAM còn ~270 MB (`web-accept-final-ABORTED.txt`), không tính lượt dở đó là regression chung đạt; sẽ chạy lại toàn bộ tuần tự.
- Source 199 file thay đổi/untracked và bốn HEAD đã đóng băng tại `final-source.json`; thay đổi phát sinh sau mốc phải được phát hiện và kiểm tra lại.

## Nghiệp vụ bổ sung và đo tải (đã chạy)

`overdue-current-round2.log` đạt trên fixture có khoản quá hạn thật do seeder tạo, không lùi ngày bằng SQL: khách 0900000002 nợ gốc 5.000.000, Owner phải ghi ngoại lệ mới được chọn lịch; bán 600.000 thành ba kỳ; giãn cả ba kỳ thêm một tháng không tính tháng giãn, giữ nguyên gốc/hạn gốc; yêu cầu miễn 1.000 khi không có lãi bị từ chối 422; thu tiền mặt Local 5.600.000, Farmer Web về 0. Đây là kiểm tra từ chối miễn gốc, không phải ca miễn lãi dương. Mỗi chặng có `overdue-*-verify.log`. Các lần lỗi locator của script trước đó được giữ trong `overdue-round1`, không ghép thành lượt đạt.

Hai luồng đổi tại cửa hàng trên DB riêng và đơn trả đủ 600.000 mới đã chạy trọn: `exchange-plus-current.log` đổi sang 640.000, còn thu 40.000 rồi thu tiền mặt về 0; `exchange-less-current.log` đổi sang 540.000, chờ hoàn 60.000 rồi hoàn về 0. Số còn thu/hoàn được xác nhận trên Management lẫn Farmer Web; snapshot SQL/API/Excel ở before/completed/settled. Không dùng kết quả này thay cho Native UI đổi tại nhà.

`perf-run-round2.ps1` đạt trên DB tổng hợp 1.004 khách: 240 yêu cầu đọc đều 200; 62 HTTP thu tiền Local đều 201, gồm một cặp đồng thời cùng khóa trả cùng id, tổng 61 phiếu giảm đúng 610.000 (1.014.600.000 → 1.013.990.000). Dư nợ từng khách cũng được kiểm tra qua đủ mọi trang, SQL/API/Excel trước–sau khớp. Lượt trước giữ nguyên tại `perf-round1`: giao dịch đã đúng nhưng script chỉ đọc trang đầu sau khi khách đã đổi vị trí theo dư nợ; đã sửa chính script và chạy lại toàn bộ trên DB mới.

P95 cao nhất trong 15 nhóm đọc đo được khoảng 237,09 ms; ba nhóm ghi khoảng 495,98 ms; tải đồng thời tối đa 10. Mẫu nhỏ, một cửa hàng Local, không suy ra SLA Production. `query-counts.json`: khoản nợ 10/100 dòng đều 13 truy vấn; tài khoản 10/100 dòng đều 10; financial-statement 1.004 khách dùng 29. Đây là bằng chứng hữu hạn cho các endpoint đã đo, không chứng nhận mọi truy vấn không N+1. Index hiện hành được ghi trong `perf-schema-debt.txt`, plan SQL trang sâu tại `performance-explain-deep-page.json`.

`performance-ui.log` đạt trên hai màn hình thực với 1.004 tài khoản/1.006 khoản nợ: trang đầu/trang hai đủ 10 dòng, không trùng id, tìm kiếm một khách và số dư từng dòng/tổng khớp API. Các lỗi observer của harness ban đầu (Page/Search viết hoa, dòng tổng trùng số tiền, bắt nhầm API widget khiếu nại) được ghi riêng; không sửa sản phẩm để ép qua.

Native tổng quát đã đạt cả hai test trong `android-app-flow.log` (teardown được log riêng); 34 ảnh mới tại `native-appflow-shots`. `appflow-before/after-verify.log` đối soát đạt. Source manifest 199 file được xác nhận giữ nguyên sau toàn bộ Native. Hiện đã tắt emulator và các API E2E; regression cuối chạy tuần tự từ `regression-serial.ps1`, chưa hoàn tất tại thời điểm ghi mục này.
