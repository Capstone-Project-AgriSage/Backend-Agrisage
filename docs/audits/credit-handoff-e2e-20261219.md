# Ma trận nghiệm thu Local ngày 19/12/2026

Chrome chạy bản dist của hai Web với API Release, PostgreSQL Local. Các vai trò đăng nhập qua màn hình của mình. Dữ liệu mô phỏng, không phải khách thật. Tạo phiên bán mới, thu bớt và kịch bản quá hạn trên các bản sao độc lập. Không nối số dư giữa các bản sao. Không gửi tiền. Tất cả số tiền tính bằng đồng. Mã OD, DE, PM, RT, RF bên dưới đều có phần giữa là 20261219.

| Bước | Client và vai trò | Mong đợi và kết quả quan sát |
|---|---|---|
| 1. Chính sách | Management, chủ | Lưu ngày chốt 15, lịch 3/6/9, giới hạn 2 lần, thêm 3 tháng, tối đa 12 tháng. Lưu 200 và tải lại đúng. |
| 2. Hạng | Management, chủ | Tạo Local972 với lãi tháng 1,1%, có trong danh sách chọn cùng các hạng mặc định. |
| 3. Hạn mức | Management, chủ | Đổi hạng Demo Thường sang Local972 và hạn mức 20 lên 25 triệu. Sau giãn, miễn, còn 20.187.950 khả dụng đúng bằng 25 triệu trừ 4.812.050. |
| 4. Lập đơn | POS, chủ | Khách đăng ký, một bao 50 kg giá 600.000. OD-0001 đến 0003, mỗi đơn một lần bàn giao. |
| 5. Kế hoạch | POS | OD-0001 trả góp 2 kỳ 300.000, OD-0002 cuối vụ, OD-0003 cuối tháng. |
| 6. Đồng ý | POS | Trước khi chọn, ô đồng ý chưa đánh dấu. Đọc lịch, chọn và đồng ý. Lỗi thiếu kế hoạch được kiểm riêng qua API. |
| 7. Xác nhận | POS | Chọn xác nhận bán chịu và kiểm tra lô. Không tạo hai đơn khi bàn giao. |
| 8. Giao hàng | POS | Xác nhận bán chịu và bàn giao tại quầy, nhận thông báo hoàn tất. Chưa thử giao tận nhà cho đơn CREDIT qua UI. |
| 9. Ghi nợ | Farmer Web và Android, nông dân | Web thấy 3.000.000 → 3.600.000 → 4.200.000 → 4.800.000. Android xác nhận mốc 3.600.000 sau đơn đầu. Sổ bán mới có DE-0001 đến 0004. |
| 10. Trả bớt | POS và Farmer Web | Trên bản cash, thu gốc 250.000, lãi 0, khách từ 3 triệu còn 2.750.000. Android nhập 400.000, thấy 300.000 + 100.000 và chuyển thủ công. Chỉ POS ghi phiếu. |
| 11. Quá hạn | Management, POS | Dịch mốc thời gian 70 ngày bằng SQL trên bản sao journey972 để kích hoạt trường hợp trễ. Không đợi thời gian thật. Quá hạn 39 ngày trước giãn, còn 9 ngày sau giãn, vượt ngưỡng 7 ngày. |
| 12. Chặn | POS, chủ | Trước lý do ngoại lệ, không có phương thức trả để chọn. Người không có quyền được kiểm tra riêng ở Backend. |
| 13. Ngoại lệ | POS, chủ | Nhập lý do, chọn lịch, đồng ý và bàn giao OD-0004. Dư khách lên 5.412.050. |
| 14. Gia hạn | Management, chủ | Giãn lịch trả góp một tháng không tính lãi phần thêm. DE-0001 đổi hạn từ 10/11 sang 10/12. Các bước 14 và 15 được thực hiện trước 12 và 13 trên bản thử này. |
| 15. Miễn | Management, chủ | Lãi trong hạn 6.000, quá hạn 7.050. Miễn 1.000, còn 12.050. Chưa ghi thu tiền ở bước này. |
| 16. Trả | Farmer Web, chủ, nhân viên lấy hàng | Sau bước 17, gửi ảnh, tạo RT-0001 cho OD-0004. Hai POST đồng thời trả 201 cùng ID 01a28bf0-d714-72ed-84ad-eb742d559bde. Duyệt, ẩn chức năng chuyển sang tự mang, phân công, chụp bằng chứng mẫu, lấy, nhận, kiểm hàng bán lại, nhập kho và hoàn 600.000. Không trừ gốc đã thu. Đổi hàng chênh lệch kiểm qua API và dữ liệu, chưa xác nhận toàn bộ nút đổi trên UI. |
| 17. Tất toán | POS, chủ | Thu 5.400.000 gốc + 12.050 lãi. Dư khách 0, khả dụng 25 triệu. Cửa hàng còn 11 triệu của khách khác. |
| 18. Đối soát | Management, chủ, Farmer Web | Bản stress trả hàng còn 9.550 tiền lãi. Web tự động và chọn hai kỳ cùng ra 0 gốc, 9.550 lãi. Đọc KPI gốc cuối và tiền thực thu trên UI, tải hai Excel. Đối chiếu 112 ô số công nợ và 18 ô doanh thu, tất cả khớp bản API cùng kỳ. |

## Bằng chứng ngoài Git

Trong D:/Capstone/.runlogs/local-credit có các thư mục sale, season, month, cash, journey và returned. Xem các ảnh blocked, override, paid, requested, assigned, pickup, refunded và hai workbook. Android có and974-3.png. Log journey-972.log, race972.log, mixed972.log, partialrefund972.log, uixlsx972.log và các file kết thúc bằng -check.log lưu kết quả. Không đưa các file thử vào Git.

Chạy scripts/test-local-credit.mjs từ Management-Webs với module Playwright, Chrome và mật khẩu demo trong môi trường. API phải chỉ nghe trên loopback. Các ca sale, season, month dùng cổng 50950 theo thứ tự. Ca cash dùng 50951 trên bản demo chưa có đơn. Ca returned dùng 50952 sau ca stress, trước khi thu nốt. Ca journey dùng 50954 trên bản ba phương thức, hạn kỳ đầu trễ 39 ngày, ngưỡng 7 ngày, nhân viên demo có vai trò giao hàng, chưa có phiếu trả, lịch và mốc ngày như trên. Không chạy trên DB dùng chung. Script lặp đúng POST của Farmer Web qua hai request HTTP để kiểm tra đồng thời, không giả phản hồi.

## Sổ và báo cáo

Cùng kỳ 01–19/12/2026, múi giờ Việt Nam. Mỗi hàng là một lần kiểm tra hoặc một bản dữ liệu riêng. Tên cột đầu trùng tiền tố trong .runlogs. Số dư có lãi đã ghi, không có lãi dự kiến.

| Bản | Dư cuối | Lãi dự kiến | Thực thu | Hoàn | Doanh thu thuần |
|---|---:|---:|---:|---:|---:|
| hist972 | 15.800.000 | 15.000 | 0 | 0 | 1.800.000 |
| sale972 | 15.800.000 | 15.000 | 0 | 0 | 1.800.000 |
| cash972 | 13.750.000 | 0 | 250.000 | 0 | 0 |
| journey972 | 11.000.000 | 0 | 5.412.050 | 600.000 | 1.800.000 |
| stress972 | 14.009.550 | 0 | 2.000 | 0 | 0 |
| settled972 | 11.000.000 | 0 | 3.011.550 | 0 | 0 |
| refund972 | 15.800.000 | 15.000 | 2.700.000 | 2.700.000 | 1.800.000 |
| discount972 | 16.940.000 | 15.000 | 2.700.000 | 2.700.000 | 2.940.000 |
| high970final | 16.400.000 | 20.000 | 0 | 0 | 2.400.000 |
| low970final | 15.200.000 | 11.000 | 0 | 0 | 1.200.000 |

- Bản stress có DE-0001 và DE-0002. Gửi lại từng thao tác thu 2.000, miễn 1.500 và giãn một tháng. Các lần trả cùng ID. Trả hàng 600.000 còn 13.050 − 1.500 − 2.000 = 9.550 lãi. Thu nốt rồi trả 3 triệu chia đều tiền mặt và payOS giả lập. Gửi lại không nhân đôi.
- Bản refund dùng OD-0004 đến 0006 và DE-0005 đến 0009. Mỗi đơn hai bao, thu trước 900.000. Mỗi lượt đầu giảm 300.000 gốc, hoàn 300.000. Mỗi lượt sau hoàn 600.000. RT-0001 đến 0006 đều hoàn tất.
- Bản discount thêm OD-0007 giảm 5% cho hai bao, giảm 60.000. Giá trị giao 6.540.000, trả 3.600.000, giá vốn xuất 4.950.000, lãi gộp trước trả 1.590.000. Ngày 20/12 không có phát sinh, gốc đầu và cuối cùng 16.940.000.
- High và low là dữ liệu đã thực hiện đổi cả ba kế hoạch qua API Local, mỗi lần chênh ±200.000. Đã đọc lại bằng API báo cáo cuối. Không tính thành E2E đổi hàng qua giao diện.
- Bảng dùng doanh thu giao hàng và dòng tiền toàn cửa hàng. POS có KPI riêng cho đơn tại quầy đã thanh toán. Ví dụ 3 triệu thu nợ cũ ghi tay nằm ngoài tiền thu gắn với đơn quầy. Không cộng hai KPI.
- Chạy reconcile-local.sql bằng psql --csv -q -v ON_ERROR_STOP=1. Lấy JSON và ba workbook cùng mốc, sau đó chạy python scripts/debt/check-local-reports.py PREFIX PREFIX.csv. Script dành cho fixture một cửa hàng, trọn lịch sử, giao một chuyến, không có đảo sổ. Dùng khoảng thời gian khác cần thay số kiểm soát SQL cho cùng mốc.
