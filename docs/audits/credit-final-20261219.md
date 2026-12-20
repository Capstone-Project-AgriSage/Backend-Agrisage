# Bàn giao công nợ AgriSage ngày 19/12/2026

> Xem [báo cáo nghiệm thu và ma trận cập nhật ngày 19/12](credit-acceptance-20261219.md). Nội dung dưới đây ghi lại lần chạy trước khi loại SRS khỏi tiêu chí và kiểm tra lại luồng đổi hàng tại quầy.

Tiếp nối [báo cáo ban đầu](credit-release-20261219.md). Phạm vi là cây làm việc chưa commit của bốn repository trên máy Local. Không triển khai, không kết nối Supabase, không chuyển tiền thật. Bằng chứng cục bộ ở D:/Capstone/.runlogs. Không đưa log, khóa, bản sao DB và ảnh thử vào Git.

| Mốc | Đánh giá |
|---|---|
| Local | Đạt các luồng đã có bằng chứng. Chưa ký toàn bộ UI. Còn đổi hàng chênh lệch trọn luồng, giao CREDIT tận nhà và kiểm tra ngoài phần xem trước trên Android. |
| Dev | Đã có [preflight, thứ tự triển khai, smoke test và rollback](credit-handoff-dev-20261219.md). Chưa đủ bằng chứng dịch vụ thật, tương thích phiên bản đang sử dụng và phê duyệt triển khai. |
| Production | Chưa đủ điều kiện. Chưa nghiệm thu Dev, kiểm thử tải, vận hành đa cửa hàng và phục hồi trên dữ liệu đích. |

Giữ lãi trong hạn theo tháng, quy tắc quá hạn hiện hành, một chuyến CREDIT, giữ lãi đã ghi khi trả, trừ cả lãi đã ghi và khoản giữ khỏi hạn mức, tạm dừng lãi kỳ khiếu nại theo cách cũ. Thời gian chờ xác minh có thể ảnh hưởng số lãi. [Phương án chờ duyệt](credit-proposals-20261219.md) tách riêng.

## Các lỗi và cách kiểm chứng

- Hai ca Mobile trả hàng dừng ở 503 trước khi đến kiểm tra nghiệp vụ do Backend Local thiếu cấu hình khóa Storage. Chưa có bằng chứng dịch vụ bên ngoài bị gián đoạn. Thêm cấu hình chỉ chạy khi bật LocalFixtures__ReturnStorage ở Local với scripts/debt/loopback-storage.py trên 127.0.0.1:55997. Dữ liệu ảnh chỉ tồn tại trong bộ nhớ. Không dùng khóa thật.
- Mobile chọn XFile, gửi với thời hạn gửi và nhận 90 giây. POST /api/files/return-evidence giới hạn tốc độ và quyền nông dân. Backend kiểm chữ ký JPEG, PNG, WebP và tối đa 5 MiB, ImageUploader ghi tên GUID vào delivery-proofs với thời hạn 30 giây. Ảnh giả và quá một byte đều 400, chủ cửa hàng gửi bị 403. Không thấy thay đổi sổ, tồn hay doanh thu ở lần lỗi (after970.csv và live970-970.csv). Hai ca nay đi qua tải ảnh, hàng chưa giao trả 422 và đơn không tồn tại đạt điều kiện gốc 404 hoặc 422 kèm tiếng Việt. Xem returns972.log.
- Farmer Web giữ ảnh đã gửi và khóa của lần tạo, chặn bấm lặp. Mobile bỏ kết quả tải lỗi và dùng lại kết quả thành công với cùng XFile, giữ khóa cho nội dung tương ứng. Backend kiểm cửa hàng, người thao tác và nội dung, khóa khi ghi, trả 409 nếu dùng lại khóa sai nội dung. Hai POST HTTP đồng thời trả 201 cùng ID, chỉ một phiếu. Client cũ thiếu operationKey, khởi động lại ứng dụng hoặc chọn ảnh mới có thể mất khả năng nhận diện lần thử trước. Trường requiresStaffPickup giúp Management ẩn thao tác đổi cách nhận hàng sẽ bị 422.
- Tải xong rồi tạo phiếu lỗi 400 vẫn đọc được ảnh 200. Nông dân xóa bị 403, chủ xóa ảnh chưa gắn bằng DELETE /api/files/delivery-proofs?key=… nhận 204, đọc lại 404. Ảnh đã gắn bị chặn xóa 422. Chưa có thu gom tự động. Khi mất phản hồi giữa chừng cần tra phiếu và khóa ảnh trước khi dọn thủ công. Xem proof972.log.
- Bổ sung báo cáo và Excel chuyên biệt từ Backend, kiểm quyền đọc, ngày và loại báo cáo. Mở rộng reconcile-local.sql và check-local-reports.py. Kiểm API và xuất file với chủ 200, nông dân 403, chưa đăng nhập 401, khoảng ngày ngược 400, loại lạ 404. Chưa đo tải file lớn.
- Sửa dữ liệu kiểm thử lịch không chia hết cho 3 sang 6 và 9, bổ sung tồn cho hàng chưa có giá, sửa URL trả về của mô phỏng payOS. Tách lần gửi lại tuần tự trong test dùng chung transaction Npgsql do không chạy được hai lệnh đồng thời. Kiểm đồng thời riêng bằng các request độc lập vào API thật. Giữ assertion nghiệp vụ.

## Regression cuối

| Nhóm | Đạt | Lỗi | Bỏ qua hoặc chưa chạy |
|---|---:|---:|---|
| Backend unit | 1.432 | 0 | 0 |
| Backend integration lần đầy đủ | 2.070 | 0 | 22 |
| Chạy riêng schema đóng gói | 19 | 0 | 18 ca bổ sung và 1 ca lặp |
| Backend integration sau loại trùng | 2.088 | 0 | 4 dịch vụ ngoài |
| Hai Web, gồm POS | 6 lệnh lint, TypeScript và build | 0 | Vẫn có cảnh báo |
| Chrome dữ liệu mô phỏng | 7 | 0 | Tách khỏi luồng API thật |
| Chrome với API thật | 6 | 0 | sale, cash, season, month, returned, journey |
| Flutter lượt chung | 1.047 | 0 | 369 gồm 127 live và 242 visual |
| Flutter live chạy riêng | 117 | 0 | 10 chẩn đoán |
| Widget và API trên máy phát triển | 1 | 0 | Không tính là Android |
| Android Emulator API 37 qua UI | 1 | 0 | Đến xem trước và đổi phân bổ |
| Flutter analyze và APK debug thông thường | 2 lệnh | 0 | Chưa build bản phát hành ký số |

Backend đạt 3.520/3.524 ca khác nhau. Flutter lượt chung và live đạt 1.164, còn 252 chưa chạy. Nhóm live gồm trả hàng 10, công nợ 11, hồ sơ 23, tồn liên ứng dụng 1, đơn 17, xác thực 24, danh mục 22, tư vấn 3, thông báo 6. Nhóm hồi quy trả hàng Mobile 88/88 đã kiểm riêng, không cộng lặp. Chưa cập nhật ảnh chuẩn. Android dùng tài khoản mẫu đã xác minh trên bản sao và font cache cục bộ. Đã đi qua đăng nhập, công nợ 3.600.000, xem trước 400.000 thành 300.000 và 100.000, chuyển thủ công xóa kết quả cũ. Không xác nhận trả tiền trên Android.

Log kiểm tra gồm full972, pack972, trx972, Management-Webs-972, Farmer-Web-972, stubs972, mobile974, an974, host972, android975, apk975, retunit970, returns972 và các nhóm live975–978. Cảnh báo EF trong mã thử và cảnh báo hooks Web cần xem khi review. Không dùng lần chạy gián đoạn trước đó để cộng số đạt.

## Đối soát và kiểm tra thay đổi

[Ma trận 18 bước](credit-handoff-e2e-20261219.md) ghi vai trò, mã đơn, phiếu, dư trước và sau, thứ tự chạy thực tế và 10 bộ số liệu. Các bản sao độc lập. Cùng kỳ kiểm sổ SQL, API, KPI và workbook. Hai file tải qua UI khớp bản API ở 112 ô số công nợ và 18 ô doanh thu (uixlsx972.log). Kiểm thêm ngày không phát sinh có gốc đầu và cuối 16.940.000. Trên journey thu 5.400.000 gốc và 12.050 lãi, hoàn 600.000, doanh thu thuần 1.800.000. Miễn 1.000 không ghi thu. Dự báo 15.000 trên sale không vào dư 15.800.000. Không gộp KPI quầy với thu nợ toàn cửa hàng. Script đối chiếu giả định một cửa hàng, trọn lịch sử, không đảo sổ.

[Danh sách tệp theo repository](credit-handoff-files-20261219.md) tách cả thay đổi có sẵn cần review riêng. Rà quyền, phạm vi cửa hàng, hợp đồng DTO, ghi sổ, phát lại, lịch miễn, job và dấu vết phiếu. Kiểm tra gửi lặp thu, miễn, giãn và thu hỗn hợp trong race972.log, mixed972.log. Kiểm tra job thông báo riêng khi bật xử lý nền. Chưa xác nhận hiệu năng ở tải thật, cô lập đa cửa hàng ở quy mô triển khai hoặc toàn bộ log dịch vụ ngoài. git diff --check đạt cả bốn repo. Quét mẫu chuỗi nhạy cảm phát hiện giá trị giả chỉ dành cho loopback trong StorageOptions.cs. Không stage tệp. Giữ nguyên các thay đổi khác và ảnh lỗi visual có sẵn. Cần review từng phần trước khi chọn tệp phát hành.

## Dịch vụ ngoài và migration

| Ca chưa chạy | Điều kiện và ảnh hưởng |
|---|---|
| RealStorageTests.Delivery_photo_goes_to_its_own_bucket_and_can_be_deleted | Bắt buộc xác minh bucket chứng từ trước khi duyệt luồng thật. |
| RealStorageTests.Upload_is_publicly_readable_and_delete_removes_it | Bucket danh mục, ngoài công nợ. |
| RealPrivateStorageTests.A_private_photo_is_only_readable_through_a_signature_and_delete_removes_it | Bucket riêng và ký URL cho chẩn đoán, ngoài công nợ. |
| DiagnosisEvaluationTool.Run_labelled_photos_through_the_active_model | AGRISAGE_AI_EVAL_DIR, ảnh gán nhãn, cấu hình mô hình và quyền chạy. Ngoài công nợ. |

Ba ca Storage cần AGRISAGE_STORAGE_TESTS=1, URL, khóa và quyền ghi, đọc, xóa ở bucket được phép. payOS Local có 63 integration và 5 unit trong tổng trên. Kiểm chữ ký sai 400, đăng ký 200, sai tiền hoặc sai đơn, retry còn chờ, callback lặp và tra soát khi mất callback. Thu song song 1.500.000 mô phỏng và 1.500.000 tiền mặt trên sổ thử, gửi lại không nhân đôi. Chưa kiểm sandbox bên ngoài.

Đã thử DB mới, bản sao lịch sử, Down về ConfigurableCreditSchedule và Up lại PreserveInterestBreaks, phục hồi post958.dump vào restore970 riêng. Đối chiếu agri958sale, hist970 và restore970 qua các CSV đuôi -972 cùng SHA-256 F28A1D90FEC173EE8681647F02D0CC24088C265D82E7D2983D298FE5033AD6AA. Dư 15.800.000, legacy_interest bằng 0. Kiểm thêm nâng sale972 trên bản Release cuối. Không thấy hồi tố. Không ép Down khi exempt_month_starts có dữ liệu. Chưa phục hồi toàn cụm. Xem mig970.log, down970.log và salemig972.log.

## Đồng bộ tài liệu

| Tài liệu | Nội dung cần đối chiếu | Tình trạng |
|---|---|---|
| SRS | Năm quyết định, gốc và lãi, doanh thu và dòng tiền, điều kiện giữ và nhả hạn mức | Chờ bản chính thức |
| Use Case | Vai trò 18 bước, ngoại lệ, giao, thu, trả, nhận bằng chứng và retry | Chờ bản chính thức |
| Test Case | Gắn mã ca với ma trận, thêm 503, ảnh mồ côi, trùng, quyền, Excel và rollback | Chờ bản chính thức |
| [Hướng dẫn sử dụng](../FE_GUIDE_FLOW_3.md) và [luồng API](../reference/api-flows/FLOW_3_CREDIT_DEBT.md) | Thao tác và hợp đồng trong repository | Đã cập nhật |

Chưa tiếp cận bộ tài liệu chính thức ngoài repository. Bàn giao để review, chưa có phê duyệt thay đổi nghiệp vụ hoặc triển khai.
