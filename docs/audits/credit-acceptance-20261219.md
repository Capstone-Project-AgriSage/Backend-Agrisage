# AgriSage · Ma trận nghiệm thu công nợ ngày 19/12/2026

[Xem kết quả bổ sung, ma trận và các giới hạn mới nhất](credit-validation-20261219.md)

**Chưa ký nghiệm thu toàn bộ.** Phạm vi gồm Backend-Agrisage, Management-Webs (cả POS), Farmer-Web và Farmer-Mobile. Chỉ đánh giá mã chưa commit tại Local. Dữ liệu demo, ngày nghiệp vụ Việt Nam, tiền đồng. Không thay đổi môi trường dùng chung.

## Quy tắc giữ nguyên

1. Tính lãi trong hạn theo tháng từ mốc nhận và lịch miễn đã chốt. Lãi quá hạn theo ngày trên gốc, chặn mua chịu theo ngưỡng và ngoại lệ có quyền.
2. Một chuyến giao cho đơn CREDIT.
3. Trả hàng giảm gốc tối đa phần còn nợ, giữ lãi đã ghi.
4. Hạn mức còn lại trừ cả gốc, lãi đã ghi chưa thu và khoản giữ đang hoạt động.
5. Tạm dừng lãi kỳ khiếu nại theo cơ chế hiện hành. Chưa đổi cách xử lý thời gian xác minh.

SRS nằm ngoài tiêu chí theo xác nhận mới của người dùng. EX-8 và SRS trong Final Report FA26SE223 mô tả MVP không tự tính lãi và không tự chặn chỉ vì quá hạn. Đây là khác biệt lịch sử, không chặn Local. Không sửa tài liệu nguồn hay quy tắc để khớp bản cũ.

## Ma trận theo client

Đ = đạt đúng bước đã nêu, C = chưa đạt, N = chưa chạy hoặc chưa có bằng chứng E2E đầy đủ, — = ngoài vai trò bước đó. Đ¹ là bằng chứng kế thừa từ [audit và 18 bước](credit-handoff-e2e-20261219.md). Đ mới dựa trên thư mục D:/Capstone/.runlogs/accept19. Kết quả UI chức năng tách khỏi hồi quy pixel. N không suy ra client có hỗ trợ tính năng. API đạt không thay cho thao tác trên thiết bị.

| Bước | Management Web | POS | Farmer Web | Farmer Mobile | Backend, bằng chứng và giới hạn |
|---|---|---|---|---|---|
| Cấu hình, hạng và hạn mức | Đ¹ lưu, tải lại | Đ¹ chọn lịch | N xem điều khoản khi đặt | N đặt đơn | sale, journey, hạn mức 25 triệu |
| Mua chịu tại quầy | Đ¹ theo dõi | Đ¹ 3 kế hoạch | Đ¹ xem số dư | Đ¹ xem số dư | OD-0001…0003, 600.000 mỗi đơn |
| Trả góp | Đ¹ lịch | Đ¹ 2 kỳ | Đ¹ preview 2 kỳ | Đ¹ preview 400.000 | 300.000 + 100.000, integration.log kiểm 6 kỳ |
| Mua chịu trực tuyến từ giỏ | N xử lý | — | N | N | Chưa ký toàn trình tạo đơn từ hai client nông dân |
| Giao tận nhà CREDIT | Đ tài xế | Đ tạo, bàn giao | Đ xem dư | N theo dõi giao | dispatch.log, home-credit.log, dispatch.csv, credit.csv |
| COD của khách đang nợ | Đ tài xế | Đ tạo, bàn giao | Đ xem dư | N | home-cod.log, cod.csv. Thu thiếu kiểm riêng bằng retry.log |
| Thu bớt | Đ¹ sổ | Đ¹ 250.000 | Đ¹ dư 2.750.000 | N ghi thu bớt | cash972, không tính preview là thu |
| Tất toán | Đ¹ theo dõi | Đ¹ 5.412.050 | N thanh toán | Đ 3.600.000 mô phỏng | settled972, gốc 5.400.000 và lãi 12.050 |
| Quá hạn, chặn và ngoại lệ | Đ¹ xem | Đ¹ chặn, lý do | N | N | journey972 dịch thời gian trên bản sao, ngưỡng 7 ngày |
| Gia hạn, miễn lãi | Đ¹ giãn một tháng, miễn 1.000 | — | N xem lịch sau đổi | N | journey972, stress972 |
| Khiếu nại và khôi phục lãi | N | — | N | N | Có kiểm thử quy tắc riêng, thiếu vòng đời UI |
| Trả hàng và hoàn | Đ¹ duyệt, lấy, nhận, hoàn | N | Đ¹ tạo và gửi lại | N toàn trình | journey, proof972, returns972, refund972, Storage mô phỏng |
| Đổi hàng tại quầy | Đ tạo, kiểm, chọn lô, giao, thu và hoàn | — mở từ Management | Đ trạng thái trước và sau | N thiết bị, Đ test mô hình | plus, less, equal. Chưa chạy E2E đổi tại nhà |
| KPI, báo cáo, Excel | Đ hai workbook | Đ¹ KPI quầy | Đ số dư | Đ¹ số dư | verify.log, debt.png, revenue.png, số quầy khác số cửa hàng |
| Hồi quy hình ảnh | — | — | — | C | 78 test lệch 114 ảnh, xem danh sách từng ảnh |
| Storage thật, payOS sandbox | N | N | N | N | Không có bằng chứng dịch vụ thật |

## Tài liệu đối chiếu

Bản tham chiếu trong Downloads là FA26SE223_NguyenThiCamHuong_FinalReport.docx và Report5_Test_Report_FA26SE223_Aligned.xlsx. Chưa xác minh đây là bản Use Case và Test Case chính thức đang hiệu lực, chưa có mã phiên bản phê duyệt cho lịch mới. Không dùng trạng thái Passed cũ trong workbook làm bằng chứng chạy lần này.

| Use Case hoặc nội dung | Test Case tham chiếu | Đối chiếu |
|---|---|---|
| View Credit Limit, View Credit Reservations, Update Customer Credit | Counter Orders dòng 14 TC1903, Credit Controls dòng 12–16 TC2701–05 | Khách vãng lai không được mua chịu. Giữ trước giao và nhả khi hủy có kiểm API. Chưa chạy nguyên bộ theo đúng dữ liệu và vai trò workbook |
| View Debt Details, Collect Debt Payment, Pay Outstanding Debt | Debt Collection dòng 12–17 TC2801–06 | Có thu một phần và toàn bộ trên fixture khác. TC2802 dùng Sales Staff thu 50.000 trên 200.000. Chưa xác nhận nguyên ca, ca 0, âm và hủy bằng UI |
| Change Debt Due Date, Roll Over Debt to a Later Season | Debt Collection dòng 18–20 TC2807–09 | Không đồng nhất giãn tháng với chuyển vụ. TC2808 yêu cầu chặn Sales Staff khi chạm giới hạn. Chưa đủ bằng chứng cho quyền trước giới hạn theo phiên bản chính thức |
| Dispute Debt Entry | Chưa ghép được mã chính thức cho quy tắc dừng lãi | Thiếu bằng chứng lịch lãi xuyên suốt qua UI |
| Đổi hàng | Sales Exchanges dòng 17–20 TC4106–09 | TC4106 cũ yêu cầu trừ nợ trước. Xem khác biệt bên dưới. TC4107 và 4109 đã thử đúng chênh lệch +40.000 và −60.000 trên UI theo quy trình mới. TC4108 ngang giá đã đi qua UI và DB |

Không sửa tài liệu chính thức. Các khác biệt dưới đây được lưu để cập nhật sau khi nghiệm thu kỹ thuật.

## Đổi hàng và chênh lệch

- Giữ luồng tại quầy hiện hành. Hoàn tất đổi chỉ xác nhận việc nhận hàng cũ và giao hàng mới. Nhân viên thu riêng trên đơn thay thế hoặc hoàn riêng trên phiếu trả. Không tự tạo khoản thu, hoàn hay công nợ cho chênh lệch. Sau khi giao, khoản chưa thu vẫn là số phải trả của đơn thay thế. Chưa thu không đồng nghĩa với thất thoát, nhưng cần theo dõi đến khi tất toán.
- TC4106 và mô tả kiểm hàng trong Final Report ưu tiên giảm nợ trước. Luồng mới từ 07/12 ưu tiên bù hàng thay thế. Chỉ phần dư mới giảm gốc đơn cũ, không xóa lãi. Trên exchange19, OD-0001 CREDIT chưa trả 600.000 đổi sang 640.000, dư nợ khách vẫn 3.600.000 và phát sinh 40.000 cần thu riêng. Chủ động giữ trạng thái chờ này trên bản sao để đối chứng. Không tính là đã thu đủ. Không hồi tố đơn cũ.
- TC4107 và TC4109 diễn tả xác nhận tiền ngay khi hoàn tất, kèm mã tham chiếu. Kiểm thử hiện tại tách việc bàn giao và ghi tiền theo phạm vi mới. Không đánh dấu đạt nguyên văn tài liệu cũ. Đổi ngang giá TC4108 không phát sinh tiền mặt mới.
- Lỗi đã sửa ở cả bốn repo. Trước đây đơn thay thế COMPLETED có thể báo còn phải trả bằng 0 và giao diện vẫn dùng toàn bộ chênh lệch làm số cần thu hoặc hoàn. Backend trả counterOutstanding trên danh sách và chi tiết. Trước bàn giao hoặc ngoài luồng mới trả null. Sau bàn giao lấy trị tuyệt đối chênh lệch trừ khoản thực thu hoặc hoàn thành công cùng chứng từ. Loại EXCHANGE_CREDIT, không coi hoàn đang chờ là đã hoàn. Đơn gốc CREDIT không làm Mobile tự hiển thị khoản chênh lệch là nợ mới. Không mở thanh toán trực tuyến từ thẻ đổi tại quầy. Phân loại luồng mới hiện phụ thuộc bản ghi audit EXCHANGE_CHOOSE_REPLACEMENTS, cần giữ lịch sử đó khi phục hồi.
- E2E Chrome với API Local và PostgreSQL, đăng nhập chủ và nông dân. Xem cross-plus.log, cross-less.log, ảnh plus/less với hậu tố before/after và list/detail/farmer. Tạo, duyệt, nhận, kiểm tra, chọn hàng, chọn lô, bàn giao, kiểm trên hai Web, thu hoặc hoàn và đọc lại. Thử riêng 1 kg bị chặn vì quy cách nguyên bao 50 kg. Chạy lại script test-local-counter-exchange.mjs ở chế độ đọc sau thanh toán, check-plus.log và check-less.log đều về 0.
- race.log đạt 4/4 qua HTTP với PostgreSQL riêng. Thu nửa chênh lệch rồi cho hai yêu cầu tranh phần còn lại. Thử hai yêu cầu hoàn toàn bộ đồng thời. Mỗi cặp có đúng một thành công và một 422. Thử gửi tiếp bị từ chối. Lúc phiếu hoàn còn pending, số cần hoàn chưa giảm. Gửi lại hoàn tất đổi không nhân đôi số tiền. Lô bị chặn không ghi một phần, hàng bị từ chối không giao hàng mới. COD thu thiếu không chuyển sang công nợ hoặc làm đổi dư nợ cũ 350.000. Không suy rộng sang tải nhiều cửa hàng hay mọi kênh thanh toán.

## Đối soát

Nguồn tại D:/Capstone/.runlogs/accept19. Mỗi dòng là một bản sao hoặc mốc riêng, không cộng chéo. Mỗi thư mục có ledger.csv, debt và revenue dạng JSON, PNG, XLSX, verify.log. Riêng mốc COD dùng cod.csv và các tệp ngay thư mục gốc. Kỳ 01–19/12/2026. Đã so số dư sổ, phân bổ, hoàn, khoản giữ và 8 truy vấn phát hiện sai lệch với SQL. So KPI trên giao diện với API, so toàn bộ ô số trong hai workbook theo API. Kiểm lại bằng results.py. Không tính bù trừ hàng đổi như thu tiền mặt.

| Mốc | Giá trị giao | Hàng trả | Doanh thu thuần | Tiền thu | Hoàn thực | Thu ròng | Gốc cuối toàn cửa hàng | Ô Excel khớp |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| CREDIT rồi COD | 1.200.000 | 0 | 1.200.000 | 600.000 | 0 | 600.000 | 14.600.000 | 130 |
| plus | 1.840.000 | 600.000 | 1.240.000 | 640.000 | 0 | 640.000 | 14.600.000 | 130 |
| less | 1.740.000 | 600.000 | 1.140.000 | 600.000 | 60.000 | 540.000 | 14.600.000 | 130 |
| equal | 1.800.000 | 600.000 | 1.200.000 | 600.000 | 0 | 600.000 | 14.600.000 | 130 |
| settle sau Android | 1.200.000 | 0 | 1.200.000 | 4.200.000 | 0 | 4.200.000 | 11.000.000 | 124 |

- Trước giao CREDIT, khách nợ 3.000.000, giữ 600.000, khả dụng 16.400.000. Sau giao, nợ 3.600.000, giữ 0, khả dụng không đổi. COD 600.000 độc lập không làm phát sinh thêm nợ. Android kiểm preview 300.000 + 100.000, chuyển chế độ, chọn trả hết, xác nhận cổng thử, xem lại dư 0. Có đúng một khoản PAYOS mô phỏng 3.600.000, hạn mức khôi phục 20 triệu. Dư cửa hàng 11 triệu thuộc khách khác.
- Tệp *19-stock.csv. Sau hai lần giao, lô gốc 5.000 − 100 = 4.900. Đổi một bao nguyên vẹn tăng lô gốc lên 4.950, lô mới giảm từ 5.000 xuống 4.950. Số giữ bằng 0, khớp tổng movement theo lô. Giá vốn mỗi lô sau đổi 44.550.000. Khoản bù 600.000 cho plus và 540.000 cho less được ghi theo cặp phi tiền mặt. Không phát hiện thu hoặc hoàn trùng ở các mốc này.
- Chạy lại check-local-reports.py trên 9 bộ lịch sử sale972, cash972, journey972, stress972, settled972, refund972, discount972, high970final và low970final đều đạt. Bộ phụ ui972 thiếu ui972-summary.json, không tính đạt. Không dùng JSON của kịch bản khác thay vào.

## Regression và kiểm chứng vận hành

| Nhóm | Đạt | Chưa đạt | Chưa chạy | Bằng chứng |
|---|---:|---:|---:|---|
| Visual Flutter | 164 | 78 | 0 | visual5.jsonl, 114 ảnh lệch, không thay chuẩn |
| Chẩn đoán Mobile | 10 | 0 | 0 | diag.jsonl, API Local, ảnh ký mô phỏng, AI không khả dụng |
| Backend ngoài hệ thống Local | 0 | 0 | 4 | options.log, điều kiện từng ca trong tests.md |
| Tổng 256 | 174 | 78 | 4 | tests.md liệt kê từng ca |
| Backend unit | 1.432 | 0 | 0 | units-ok.log |
| Backend integration chọn lọc ban đầu | 81 | 1 | 0 | integration.log, ca COD lỗi fixture đã chạy lại đạt |
| Integration cuối nhóm đổi và COD | 4 | 0 | 0 | race.log, có trùng với nhóm trước |
| Flutter thông thường | 1.048 | 0 | 369 | mobile-full.jsonl. Gồm 242 visual và 127 live có cờ riêng |
| Flutter công nợ, trả và đổi | 321 | 0 | 0 | mobile.log, đã nằm trong lượt chung |
| Android API 37 | 1 | 0 | 0 | local_settle_test.dart, results.txt, fresh19-stock.csv |
| Lint, TypeScript và build hai Web | 6 | 0 | 0 | *-result.log, còn cảnh báo lint. Flutter analyze đạt |

Không cộng lại test trùng. 117 live còn lại đã có bằng chứng ở audit trước, chưa chạy lại trên cây cuối. Backend toàn bộ 3.520/3.524 thuộc audit trước, không dùng để ký bản sửa mới. Chẩn đoán thuộc regression ngoài công nợ. Sửa lỗi thử lại khi thiếu model hoặc policy để trả 503 đúng hợp đồng, không đổi trạng thái khi thử lại. Visual trả hàng nay chọn đúng lý do, địa chỉ, ảnh và kiểm lỗi 422. Chênh lệch ảnh còn ở công nợ 20, trả 24, đổi 12, thanh toán 6, xác thực 12, trang chủ 4. 70 ca cỡ chữ đạt. Không còn lỗi tìm widget hay overflow trong log cuối. Ví dụ ảnh 320_debt_overview_suspended thay khoảng cách đơn vị tiền và bỏ nhãn kỳ hạn 30 ngày. Không coi các ảnh khác là hợp lệ khi chưa duyệt.

Các lần không đạt được giữ riêng. Header và body khác khóa gây 409 khi dựng nợ cũ, đã dùng khóa do HTTP handler cấp. Một build test đụng khóa file, một lượt biên dịch giữa lúc bổ sung field cho list nhận null ở hai ca. Đã build ra thư mục riêng và kiểm tra lại cả danh sách lẫn chi tiết. Lượt unit chạy ngoài repo không tìm thấy cấu hình ở 11 ca Architecture, chạy đúng thư mục đạt đủ 1.432. Lượt Android đầu mất emulator, lượt hai còn phiên đăng nhập, lượt sạch thứ ba đạt. ex-choose.log timeout do chờ hộp thoại không có sau POST đã thành công, đã kiểm tra DB trước khi thao tác tiếp và sửa driver theo phản hồi HTTP. Ghi nhận hủy request khi điều hướng Chrome ở JwtBearerHandler, chưa thấy giao dịch tài chính lỗi tương ứng.

### Review, migration và phục hồi

- review.md kiểm kê thay đổi theo HEAD, gồm tệp mới, ảnh theo nhóm và kiểm tra khoảng trắng cả bốn repo. Đọc trọng điểm đường ghi sổ, quyền, điều khoản, báo cáo, rollback, chống gửi trùng và các nơi hiển thị tiền. Chưa có review độc lập từng dòng toàn bộ diff. Các thay đổi có sẵn ngoài công nợ chưa được phê duyệt. Ảnh lỗi và log không đưa vào Git.
- Xác minh route trái quyền, quyền chủ, cách ly cửa hàng, lãi chạy đồng thời và replay qua integration.log. Chỉ truy vấn công nợ đổi hàng từ ID đã lọc theo cửa hàng và chủ đơn. Ảnh trả hàng có rủi ro mồ côi sau tạo phiếu lỗi. Không coi khóa thao tác trong bộ nhớ là bảo đảm xuyên khởi động lại. Preview có thể thay đổi trước lúc ghi.
- PostgreSQL 17 trên loopback. EF Up từ trống thành công. pg_dump dạng custom của bản sao sale972, pg_restore sang recover19. So 103 bảng public, 1.425 dòng, trước và sau Down về ConfigurableCreditSchedule rồi Up PreserveInterestBreaks. Ba bản digest có SHA-256 04107B6F6B51BF2D734891583E6A1ED8670D61B90AF1FA79F67080C2FD5E0F09. Trên guard19 có tháng miễn, Down bị chặn P0001 và dữ liệu còn nguyên. Xem migrations.log, guard19-ConfigurableCreditSchedule.log và *.digest. Chưa xác minh khôi phục toàn cụm, sequence, quyền, file Storage hoặc dữ liệu đích.
- Không sửa DOCX, Excel chính thức. Các workbook đối soát do ứng dụng Local xuất riêng. Không cập nhật Dev, Supabase hoặc Production, không giao dịch tiền thật, commit hay push.

## Điều kiện còn thiếu và kết luận

**Local chưa ký toàn bộ.** Đạt giới hạn ở các dòng Đ. Còn 78 ca pixel, bốn ca ngoài môi trường, toàn bộ regression cuối, review đầy đủ, các ô N trong ma trận và bộ Use Case/Test Case hiện hành. SRS cũ không phải blocker. Chưa thử trên thiết bị thật, chưa ký đổi tại nhà và chuỗi mua chịu trực tuyến từ hai giỏ hàng.

**Dev chưa nghiệm thu.** Có cấu hình khóa Storage cục bộ nhưng ba ca thực ghi và xóa trên Supabase Dev nên không chạy. Cần môi trường thử được phép độc lập. Chưa có cấu hình payOS sandbox hợp lệ, không dùng khóa thật để thay thế. Thiếu ảnh gán nhãn và cấu hình chạy đánh giá AI ngoài công nợ. Chưa kiểm quyền, callback và lưu trữ thật ở môi trường đích.

**Production chưa sẵn sàng.** Còn thiếu bằng chứng Dev, tương thích client cũ, tải và cạnh tranh nhiều cửa hàng, cảnh báo vận hành, khôi phục dữ liệu và phân quyền môi trường đích. Không đề xuất triển khai.
