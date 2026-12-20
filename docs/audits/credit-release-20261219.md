# Nghiệm thu công nợ AgriSage ngày 19/12/2026

**Local đạt các luồng tài chính đã kiểm chứng, chưa nghiệm thu trọn bộ. Chưa đề nghị triển khai Dev. Chưa đủ điều kiện vận hành thực tế.**

Đợt này tiếp nối [audit 18/12](credit-20261218.md). Chỉ dùng localhost, PostgreSQL 17 Docker và emulator. Dữ liệu demo và bản sao QA độc lập. Không cập nhật Dev, Supabase hoặc Production. Chưa commit hoặc push. Xem [tệp thay đổi](credit-files-20261219.md) và [đối soát bảy kịch bản](credit-evidence-20261219.csv).

## Nghiệp vụ và lỗi

Giữ lãi trong hạn theo tháng, quá hạn tính trên gốc theo ngày theo quy tắc hiện có. Mỗi đơn CREDIT giao một chuyến. Trả hàng giữ lãi đã ghi. Hạn mức khả dụng bằng hạn mức trừ dư nợ đã ghi gồm lãi và phần giữ chưa tiêu thụ. Kỳ đang khiếu nại tạm dừng lãi. Nguy cơ kéo dài xác minh làm giảm lãi cần thu vẫn tồn tại.

| Mức trước sửa | Phát hiện | Xử lý và bằng chứng |
|---|---|---|
| P0 | Gia hạn có tính lãi sau đợt miễn có thể tính lại tháng đã miễn | Lưu ngày bắt đầu tháng miễn đã kết thúc, giữ trần miễn cuối lịch. Ba lần miễn, tính, miễn trên gốc 2 triệu cho lãi 30.000 đ. Chạy job hai lần mỗi hạn và tất toán khớp preview |
| P1 | Nhiều kỳ cùng đơn có thể tính trùng tiền tiết kiệm, phân bổ thủ công thiếu preview tổng | Dùng chung DebtRepaymentPosting.Split và PreviewPayment. Tính lãi dự kiến một lần mỗi đơn sau khi áp toàn bộ giảm gốc. Đã thử tự động, chọn kỳ, lãi cần ghi bù và thanh toán thực |
| P1 | Script loại phiếu thu đã hoàn khỏi đối soát, báo sai lệch 2,7 triệu | Tách thu, hoàn, dòng tiền ròng. Đối chiếu từng phân bổ, khoản nợ, hạn mức giữ, lãi và giao dịch lặp |
| P2 | Mobile có timer còn chờ khi đóng màn và ẩn sai tiết kiệm khi chỉ một khoản sinh lãi | Hủy timer theo vòng đời màn hình, ẩn kết quả cũ khi đổi tiền. 82 test màn hình đạt, gồm test mới |
| P2 | Dữ liệu giả lập Web thiếu allowedMonths. Test Mobile cũ bỏ creditPlan nên dừng ở 400 trước kiểm tra hạn mức | Bổ sung chính sách đúng contract, kiểm tra riêng 400 khi thiếu và 422 khi đã đồng ý nhưng chưa có hạn mức. Giữ assertion về giỏ hàng và thông báo |

Không phát hiện P0 còn tái hiện trong các kịch bản đã chạy. Preview chưa có khóa phiên bản xuyên suốt đến lúc thu. Giao dịch khác có thể đổi dư nợ giữa hai thao tác. Backend kiểm tra lại lúc ghi sổ.

## Bằng chứng tài chính

Bộ lọc báo cáo kỳ từ 01 đến 19/12/2026 theo ngày Việt Nam. Dashboard, tuổi nợ và hạn mức lấy tại cùng thời điểm trên mỗi fixture đứng yên. Mỗi dòng CSV là một trạng thái độc lập. Không cộng các dòng. Cột gốc là gốc còn nợ, lãi đã ghi là lãi trong hạn. Cột lãi giảm trong các ca này chỉ phát sinh từ miễn lãi.

- Ba đơn POS mỗi đơn 600.000 đ. Hai kỳ 300.000 đ hạn 19/01 và 19/02/2027, mùa vụ 18/03/2027, cuối tháng 31/01/2027 vì ngày 19 vượt ngày chốt 15. Tổng nợ 15.800.000, quá hạn 7.000.000, theo vụ 14.600.000. Phần ngoài vụ 1.200.000 thuộc trả góp và cuối tháng. Giá vốn xuất 1.350.000, doanh thu thuần 1.800.000, kho còn 4.850 kg.
- Tạo hạng mới, cấp 5 triệu cho khách chưa có hạn mức. Sau đặt đổi 1,1% và 0 tháng miễn sang 0,5% và 2 tháng. Đơn cũ giao xong vẫn có ba kỳ 200.000 theo 1,1%, quá hạn 1,4% và miễn 0. Trả trước cả đơn tiết kiệm 13.200. Gửi lại chỉ có phiếu PM-20261219-0005. Hạn mức về 5 triệu. Bốn hạng demo báo giá lần lượt 1%, 0,8%, 0,5% và 0%.
- Khách nợ quá hạn 5 triệu bị chặn 422 OVERDUE_DEBT. Chủ cửa hàng ghi lý do cho riêng đơn OD-20261219-0001 trên bản cash. Xác nhận giữ 600.000, khả dụng từ 15 triệu xuống 14,4 triệu. Hủy sau xác nhận trả đủ phần giữ, không sinh dư nợ mới.
- Trên bản sao riêng dịch ngày nhận và hạn hai kỳ lùi 70 ngày để tạo quá hạn. Gửi song song thu 2.000, miễn 1.500, giãn một tháng rồi lặp cùng khóa. Hai phân bổ, một miễn và mỗi kỳ dịch một lần. Trả toàn bộ hàng hoàn kho 50 kg và trừ gốc 600.000. Lãi 6.000 + 7.050 − 1.500 − 2.000 = 9.550 thuộc đơn ngoài vụ. Thu nốt đúng 9.550. Thu đồng thời tiền mặt và payOS mô phỏng mỗi bên 1,5 triệu rồi lặp cả hai. Nợ khách bằng 0, khả dụng 20 triệu. Sổ cửa hàng còn 11 triệu của khách khác. Miễn lãi không vào thu nợ.
- Ba phương thức, mỗi đơn hai bao 1,2 triệu. Thu 900.000 mỗi đơn rồi trả một bao, giảm gốc 300.000 và hoàn 300.000. Trả bao còn lại sau tất toán hoàn 600.000. Sáu hoàn tiền COMPLETED. Đối chiếu 2,7 triệu thu, 2,7 triệu hoàn, ròng 0. Dashboard thu nợ là tổng trước hoàn. Doanh thu thuần 600.000 còn từ đơn trước. Giá vốn xuất 3.150.000 và nhập lại 2.700.000. GrossProfit hiện bằng giá trị giao trừ giá vốn xuất trước trả, không dùng như lãi ròng.
- Đổi 600.000 sang 800.000 và 400.000 trên hai bản sao, mỗi bản đủ ba phương thức. Gọi hoàn tất hai lần. Tăng 200.000 mỗi đơn hoặc giảm 200.000 mỗi đơn. Dư nợ 16,4 triệu hoặc 15,2 triệu. Doanh thu thuần 2,4 triệu hoặc 1,2 triệu. Không tính EXCHANGE_CREDIT là thu tiền. Đã bổ sung dòng nhập đầu kỳ cho sản phẩm QA thiếu chứng từ trước khi tạo hai bản sao. Tồn 5.000 kg hàng gốc và 4.700 kg hàng thay thế, giá trị 87,3 triệu khớp Excel.
- SQL không có lệch sổ, lệch lãi, phân bổ trùng hay giữ âm trong các ảnh chụp đã kiểm. Script check-local-reports.py đọc JSON API và ô số của Excel nhập–xuất–tồn. Không tìm thấy chức năng xuất Excel riêng cho báo cáo công nợ hoặc doanh thu. Chưa xác nhận được những file này. Không tính dự báo lãi vào số đã ghi.

## Regression trên mã ứng dụng cuối

| Nhóm | Kết quả | Log trong D:/Capstone/.runlogs |
|---|---|---|
| Backend Release | 1.432 unit đạt. Integration 2.069 đạt, 22 bỏ qua trong 2.091. Chạy riêng đúng 18 ca bao bì đạt, còn 4 chưa chạy. Không lỗi trong các lượt này | full960.log, pack960.log |
| 9 lỗi và 27 bỏ qua cũ | TRX xác nhận DebtPolicyDatabaseTests 10, InitialCreateMigrationTests 13, ApiStartupTests 7 và RealtimePostgresTests 5 đều đạt. Đây là nhóm con. 5 realtime + 18 bao bì đã xử lý | TRX 00_11_08 trong IntegrationTests/TestResults |
| Management, POS và Farmer Web | tsc, Vite build, lint đều exit 0, còn cảnh báo. Bảy script Chrome dùng fixture đạt | Management-Webs-964.log, Farmer-Web-964.log, stubs964.log |
| Flutter | 1.046 test đạt, 369 bỏ qua theo cấu hình mặc định gồm 127 live và 242 ảnh. Analyze sạch, APK debug đạt, còn cảnh báo plugin Kotlin | mobile964.log, an964.log, apk964.log |
| Mobile API và Android | Host với hai API thật đạt sau phục hồi đúng trạng thái trước đơn mùa vụ. Emulator API 37 đạt 1 bài trên ứng dụng kiểm thử | replay964.log, android962.log |
| Flutter live riêng | Công nợ 11/11, đơn hàng 17/17, hồ sơ 23/23. Tư vấn và catalog 23 đạt, 2 bỏ qua vì thiếu quy cách, sản phẩm chưa có giá. Thông báo 4 đạt, 2 cần tiến trình nền. Trả hàng 8 đạt, **2 lỗi 503** khi tải ảnh | debt-live963.log, order964.log, profile-live963.log, catalog964.log, notifications-live963.log, returns-live963.log |

Lượt live ghép ban đầu có lỗi 429 và thiếu dữ liệu. Tách lượt theo giới hạn, bổ sung dữ liệu QA rồi chạy lại. Không cộng số lượt. Nhóm auth đã chạy trong live962.log. Chưa chạy chẩn đoán AI thật, inventory cross-app cần fixture riêng và bộ ảnh opt-in cần font cùng baseline. Không cập nhật golden để làm test đạt. Hai lỗi ảnh trả hàng xảy ra trước kiểm tra đơn chưa giao hoặc không tồn tại. Đây là phần chặn nghiệm thu luồng nông dân tự trả hàng có ảnh. Không hạ yêu cầu 404/422.

Bốn ca Backend còn lại và ảnh hưởng phát hành

- RealStorageTests.Upload_is_publicly_readable_and_delete_removes_it và Delivery_photo_goes_to_its_own_bucket_and_can_be_deleted cần AGRISAGE_STORAGE_TESTS=1, Storage:SecretKey, bucket và môi trường được phép. Chưa xác minh tải, đọc, xóa và tách bucket ảnh giao hàng.
- RealPrivateStorageTests.A_private_photo_is_only_readable_through_a_signature_and_delete_removes_it cần kho riêng có cấu hình chữ ký. Chưa xác nhận bảo mật truy cập ảnh thực.
- DiagnosisEvaluationTool.Run_labelled_photos_through_the_active_model cần AGRISAGE_AI_EVAL_DIR, ảnh đã gán nhãn và mô hình thật. Giới hạn thuộc chẩn đoán, không thay đổi kết quả tính nợ.

## E2E và giới hạn giao diện

| Client | Đã kiểm tra với API Local | Phần chưa nghiệm thu |
|---|---|---|
| Management Web | Chính sách, lưu và tải lại, dashboard trước giao và sau trả. Fixture kiểm quyền, xung đột, tab, popup và báo cáo | Cấp hạn mức, miễn, giãn, duyệt ngoại lệ và đổi trả chủ yếu qua API. Chưa kiểm từng nút hoặc mọi độ rộng |
| POS | Chrome bán và bàn giao tại quầy cả ba cách trả, bắt buộc đồng ý điều khoản, thu 250.000, kiểm số dư | Giao tận nơi và mọi hạng trên UI chưa đủ |
| Farmer Web | Đăng nhập, xem số dư mỗi đơn, tự động và thủ công cùng cho 9.550 lãi, 0 gốc sau trả hàng | Không chuyển sang payOS thật, chưa chạy đủ checkout đến đổi trả qua UI |
| Farmer Mobile | Emulator Android API 37 chạy integration_test/local_credit_test.dart, đăng nhập Local và kiểm hai sổ, preview, báo giá và widget chọn lịch | Đây là test tích hợp có widget trên thiết bị. Chưa đi từ màn khởi động qua mọi thao tác, chưa xác minh tải ảnh thật |

Ảnh trong Management-Webs/artifacts/local-credit. Các thao tác thu, miễn, gia hạn, retry, đổi trả, tạo hạng, cấp hạn mức và đối soát có bằng chứng bổ sung ở tầng API hoặc PostgreSQL. Không suy ra 18 bước đã đạt trên mọi giao diện. Webhook trùng có test tích hợp. Cổng thật chưa được gọi. Chưa chạy hết tích Descartes của các trạng thái, đặc biệt miễn trước và sau trên cùng chuỗi gia hạn, phản hồi mất mạng lúc thanh toán, giãn ngay ngày cuối tháng sau nhiều lần đổi lịch.

## Migration, sao lưu và phục hồi

- Sao lưu hai cụm trước thao tác vào %TEMP%/pre959.sql và %TEMP%/test959.sql. Không đưa bản sao hoặc thông tin đăng nhập vào Git. Tạo mới new959, nâng bản sao hist959 của agri958sale và phục hồi bản lưu đại diện post958.dump vào restore959. Không thử phục hồi toàn bộ cụm từ pg_dumpall.
- Hạ hist959 về ConfigurableCreditSchedule, nâng lại PreserveInterestBreaks. CSV trước, sau và bản phục hồi cùng SHA-256 83242A682562E32E5ABAAF1FE8EF67AA2A316BAF46867A478180AA70116C8BDC. Bốn khoản cũ 14 triệu không gắn kế hoạch, không lãi hồi tố. Tổng cả ba đơn 15,8 triệu. Chưa có mẫu lịch sử thực từ hệ thống vận hành.
- Bản guard964 cố ý tạo hai dòng có lịch miễn. Down trả P0001, giữ cả hai. Khi đã có lịch miễn phải dùng phiên bản tương thích hoặc khôi phục bản sao đúng mốc và xử lý các giao dịch sau mốc. Migration không tự tái tạo tháng miễn nếu dữ liệu đã mất từ trước.
- Đã dừng API, emulator, hai container và dọn 14 database riêng của lượt này. Giữ nguyên database có trước. Xem mig959.log, down960.log, guard964.log và cleanup964.log. Các tệp bằng chứng Local có thể chứa dữ liệu QA, chỉ chia sẻ bản tổng hợp.
- Tái kiểm tra từ thư mục D:/Capstone bằng lệnh dưới đây sau khi đã lưu JSON từng API, Excel và CSV SQL cùng mốc. Fixture phải có đúng một cửa hàng, kỳ bao hết giao dịch phát sinh và không có dịch chuyển kho khác làm sai phép đối chiếu giá vốn.

```powershell
python Backend-Agrisage/scripts/debt/check-local-reports.py .runlogs/refund50950 .runlogs/refunds964.csv
```

## Hồ sơ chính thức cần cập nhật

Chưa truy cập được bản gốc SRS, Use Case, Test Case ngoài repo. Các dòng dưới là nội dung cần chuyển vào tài liệu, chưa xác nhận đồng bộ.

| SRS | Use Case và luồng ngoại lệ | Test Case cần đưa vào |
|---|---|---|
| Điều khoản và hạng | Chủ cửa hàng đặt lãi, tháng miễn, giới hạn lịch. Người mua chọn kế hoạch và đồng ý. Khóa snapshot lúc đặt | Thiếu kế hoạch 400, chưa cấp hạn mức 422, đổi 1,1% sang 0,5%, giao theo mức cũ, kiểm version và điều khoản hết hiệu lực |
| Khóa mua và hạn mức | Chặn theo ngưỡng quá hạn. Ngoại lệ có lý do theo đơn. Giữ khi xác nhận, chuyển thành nợ khi nhận và nhả khi hủy | Xác nhận 600.000 rồi hủy. Kiểm số dư trước, sau và đồng thời. Không kế thừa ngoại lệ |
| Giãn và thu nợ | Chủ cửa hàng giãn phần chưa trả. Kiểm số lần, tổng tháng thêm, tổng thời hạn đã chốt. Thu lãi thường, lãi quá hạn rồi gốc | Miễn, tính, miễn. So tổng 30.000. Thử biên giới hạn, ngày 29/02, cuối tháng, làm tròn đồng và chạy job lặp |
| Preview và trả bớt | Nhân viên hoặc nông dân chọn nhiều khoản. Mỗi ID ứng một số tiền. Backend tính chung phần dự kiến theo đơn | Trùng ID, sai khách, tổng sai, vượt dư nợ, trả sớm, đúng hạn, quá hạn, thay tiền khi đang tải và retry đồng thời |
| Đổi trả | Trừ tối đa gốc còn nợ. Giữ lãi đã ghi. Xử lý hoàn tiền hoặc nợ thêm và ghi nhận nhập lại | Mỗi phương thức thử hai bao, hai lần trả, trả sau tất toán, đổi ±200.000, gửi lại, kiểm sổ, phiếu, kho và doanh thu |
| Báo cáo | Chọn cùng kỳ và đối chiếu báo cáo thời điểm. Tách ngoài vụ, lãi chưa phát sinh, miễn, thu và hoàn | So bảy dòng CSV với Dashboard, thu nợ, tuổi nợ, mùa vụ, bán hàng, tiền hoàn và Excel nhập–xuất–tồn |

## Quyết định còn mở và điều kiện phát hành

1. Giảng viên có duyệt lãi theo ngày cho đơn mới và cách chuyển tiếp không? Ví dụ minh họa 1 triệu, 1% mỗi tháng, không miễn, trả sau 10 ngày. Một tháng bắt đầu tính 10.000 đ, phương án 30 ngày tính 3.333 đ. Không đổi công thức.
2. Có cho giao nhiều chuyến, chốt lãi theo từng lần nhận và tính lại lãi khi trả hàng không? Cần xác định xử lý lãi đã thu và hoàn chênh lệch.
3. Có loại lãi đã ghi khỏi hạn mức, giới hạn thời gian dừng lãi khi khiếu nại và tính bù khi bác đơn không?
4. Có cho chọn nhiều vụ, yêu cầu xác nhận lại nếu vụ đóng trước giao, và cần thêm Excel chuyên biệt công nợ hay doanh thu không?
5. Bộ phận có thẩm quyền cần xác minh mức lãi, lãi quá hạn, lưu bằng chứng đồng ý, quyền riêng tư ảnh và chứng từ hoàn tiền. Báo cáo không đưa ra kết luận pháp lý.

Các đề xuất này chưa duyệt và không tính là lỗi. Trước Dev cần xử lý luồng ảnh trả hàng, kiểm lại các bước UI còn thiếu, duyệt migration và kịch bản khôi phục. Trước vận hành còn cần kiểm thử kho ảnh và thanh toán được cấp phép, bảo mật, tải đồng thời, sao lưu phục hồi trên dữ liệu đại diện và xác nhận chính sách cùng pháp lý.
