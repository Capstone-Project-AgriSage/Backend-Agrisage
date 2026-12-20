# Chốt phạm vi nghiệm thu Local — 20/12/2026

Chỉ sửa test/tài liệu Local. Source nghiệp vụ cả bốn repository không đổi.
Giữ Smoke → Targeted (mặc định) → Full; không thay hạ tầng chọn test trong lượt
này, không chạy Full, không commit/push/deploy/migration hoặc ghi từ xa.

## Kết quả mới

| Phạm vi | Trạng thái | Bằng chứng |
| --- | --- | --- |
| Native giãn trả góp | PASS 1/1 | Dùng lại đơn Native INSTALLMENTS đã tạo trước; Owner xác nhận, phân công, driver giao thật trên Local. Owner giãn 1 tháng, không thu lãi tháng giãn. Native đọc lịch mới: 20/02, 20/03, 20/04/2027; mỗi kỳ gốc 200.000đ, tổng lãi dự kiến 6.000đ, tổng lịch 606.000đ. |
| Native đổi tại nhà | PASS 2/2 stage | Native gửi yêu cầu đổi nguyên bao, chọn ảnh QA qua Android gallery thật. Owner duyệt/giao cho driver; driver chọn người kiểm tra qua video và ảnh giao nhận. Native kiểm tra Hoàn tất, đúng giá trị hàng cũ/mới và mở đơn thay thế Hoàn thành. |
| Farmer Web đối chiếu | PASS 2 màn | Màn đơn trả góp thấy hạn mới; panel đổi hàng trong đơn gốc hiển thị đã cộng công nợ 40.000đ. Không dùng route `/exchanges/:id` vì Web hiển thị đổi hàng trong đơn. |
| SQL/API tài chính và kho | PASS | Giãn lịch không đổi đơn/kho/báo cáo tài chính. Đổi 600.000đ → 640.000đ: giữ nguyên đơn và nợ cũ 600.000đ, thêm đúng 1 debt entry/ledger CREDIT_SALE 40.000đ; sổ và dư nợ khách cùng 1.240.000đ. Payment/refund EXCHANGE_CREDIT cùng 600.000đ, allocation được tiêu thụ đủ; tiền mặt thu/hoàn mới = 0. SALE -1 đơn vị giá vốn 400.000đ, RETURN_IN +50 đơn vị giá vốn gốc 450.000đ; đúng 2 movement, không ghi trùng. |
| Analyze hai target Dart | PASS | `No issues found!` |

Ba stage Native mới mất **341,70s** tổng wrapper (80,54 + 133,15 + 128,01s), gồm
build/cài APK và thao tác chọn ảnh. Không có phép đo trước tương đương cho hai
luồng mới nên không tuyên bố tăng tốc cùng bộ. Tiếp tục dùng số đo tối ưu trước:
Web 88 script/ít nhất 855,6s → Targeted 15/182,812s; Mobile 1.051/78,570s →
Targeted checkout 26/9,718s. Các cặp này khác phạm vi, không phải benchmark cùng bộ.

Các lỗi điều phối ban đầu được giữ trong log: storage fixture Local chưa chạy,
phiếu nhập chưa submit, nút/route Web sai và giả định lãi từng kỳ không phù hợp.
Đã tiếp tục đúng chứng từ đang có, không tạo lại giao dịch đã hoàn tất. Tổng lãi
của lịch cũ được bảo toàn; không yêu cầu phân bổ lãi từng kỳ giữ nguyên sau giãn.
Không sửa code nghiệp vụ để làm các kiểm tra này PASS.

## Bằng chứng được kế thừa

Hash 206 file anchor đã đối chiếu; các delta cũ package/checkout/overdue có bằng
chứng riêng. Hash toàn bộ 11 file trong manifest kiểm tra gần nhất vẫn khớp.
Hai target Native trong lượt này được kiểm tra riêng. Không chạy lại 1.432 Unit,
2.090 Integration Backend, 88 script Web, Mobile Unit/Golden hoặc các Native
stage đã nghiệm thu không bị ảnh hưởng. CI Farmer Web Local và bộ chọn phạm vi
giữ kết quả PASS trước đó (32 Python, 6 Node); workflow trên GitHub **NOT RUN**
trong lượt Local này.

## Chưa chốt

- **FAIL, kế thừa:** 78 Golden assertions; 114 ảnh tương ứng 57 trạng thái vẫn
  **BLOCKED** chờ duyệt. Người dùng xác nhận chưa duyệt và yêu cầu giữ baseline.
  Đã kiểm tra lại hash 114 cặp ảnh và toàn bộ 258 baseline; không sửa ảnh hay
  quyết định trong `Farmer-Mobile/testing/GOLDEN_APPROVALS.md` / JSON.
- **BLOCKED, tạm hoãn:** 3 test Storage thật cần upload/delete Supabase; AI thiếu
  trọng số Local và bộ đánh giá có nhãn đã cấu hình. Fixture ảnh loopback ở lượt
  này không thay thế bằng chứng dịch vụ Storage thật.
- **BLOCKED, ngoài phạm vi Local:** Dev/server/backup/image digest và migration
  từ xa chưa xác minh do AWS hết phiên; không đăng nhập hoặc thao tác từ xa.
- **NOT RUN:** Full Regression, miễn lãi dương chuyên biệt trên Native và các
  biến thể đổi hàng ngoài ca CREDIT đắt hơn tại nhà. Không dùng ca này để ký toàn
  bộ biến thể (đổi rẻ hơn, từ chối tại cửa, thanh toán/hoàn tiền thật). Native chỉ
  tạo đổi tại nhà theo nghiệp vụ hiện hành; không thêm luồng tạo đổi tại quầy.

Hai luồng được yêu cầu đã có bằng chứng xuyên client trong phạm vi trên. Chưa
thể ký nghiệm thu UI tổng thể khi 57 trạng thái Golden chưa được duyệt.

## Hồ sơ và file cần push

Chi tiết run: `D:/Capstone/.runlogs/accept-local20/` — `native-results.tsv`,
`reschedule-result.json`, `exchange-reconciliation.json`, SQL trước/sau,
`verify-exchange-web-final.log`, `review.json` và log lỗi điều phối gốc.
Danh sách chính xác: [push-candidates-20261220.md](push-candidates-20261220.md).
Không stage file; giữ nguyên các ảnh/log QA đang có trên máy.
