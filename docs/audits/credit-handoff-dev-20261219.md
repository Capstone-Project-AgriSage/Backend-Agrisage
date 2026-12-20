# Kế hoạch chuyển Dev để review

Chưa triển khai. Chỉ sử dụng tài liệu này khi có phê duyệt môi trường và cửa sổ thay đổi.

## Chuẩn bị

- [ ] Chốt danh sách diff theo repository, phiên bản API và client tối thiểu. Loại log, ảnh QA, bản sao, thông tin đăng nhập và thay đổi ngoài phạm vi. Review riêng migration tiền tệ nếu môi trường chưa có.
- [ ] Xác minh đích kết nối, schema, múi giờ +07, lịch migration, chủ cửa hàng, quyền REPORTS.READ và các quyền thu, miễn, duyệt, trả hàng. Chặn LocalFixtures, seed demo, khóa giả và chế độ giả lập ngoài phạm vi được duyệt.
- [ ] Xác minh bucket chứng từ, khả năng đọc/xóa, giới hạn tải, chính sách truy cập URL và thời gian lưu. Chỉ dùng thông tin payOS dành cho môi trường được duyệt. Kiểm tra webhook, xác thực, gửi lại, tra soát và cảnh báo chênh.
- [ ] Chốt thời điểm ngừng ghi, dừng job lãi và nhắc nợ, kiểm kê webhook và phiếu đang chờ. Chụp backup có mã kiểm tra, thử phục hồi tách biệt. Lưu tổng và chi tiết theo cửa hàng, khách, khoản nợ, gốc, lãi, giữ chỗ, tồn, thu, hoàn và bút toán. Bảo vệ dữ liệu xuất.
- [ ] Rà nợ cũ không có kế hoạch, lịch có các khoảng miễn bị mất trước đây và giao dịch đảo. Script Local giả định một cửa hàng, trọn lịch sử, một chuyến, không có đảo sổ. Phải soát riêng dữ liệu khác phạm vi này.

## Thứ tự sau khi duyệt

1. Kiểm tra SQL sinh ra cho ZeroFreeMonths, ConfigurableCreditSchedule và PreserveInterestBreaks theo đúng lịch sử migration trên đích. Không chạy lại migration đã áp dụng. Kiểm tra mặc định, kiểu nullable và các khoản cũ. Không chạy tính bù lãi tự động.
2. Nâng Backend trước, kiểm tra trạng thái và quyền. Không để phiên bản thiếu hỗ trợ lịch miễn cùng ghi với phiên bản mới. So lại sổ trước khi bật ghi.
3. Nâng Management Web gồm POS. Nâng Farmer Web và phát hành Farmer Mobile theo phiên bản hỗ trợ. Cấu hình địa chỉ API của môi trường. Bản Android kiểm thử không được phát hành.
4. Thử từng vai trò với khách thử được cấp phép. Kiểm tra client trước nâng có thể đọc trường cũ, gửi yêu cầu trả không có operationKey, mở đơn CREDIT đã có kế hoạch. Client thiếu creditPlan không tạo được đơn CREDIT mới. Client mới gọi export trên API cũ sẽ không có endpoint. Không chỉ dựa vào kiểm tra DTO.
5. Khi tất cả bước đối soát đạt, khởi động một phiên job, kiểm tra chạy lặp cùng mốc. Mở ghi có giám sát rồi đối soát lại cuối ngày.

## Smoke test và ngưỡng dừng

- Kiểm chính sách, hạng riêng, đồng ý điều khoản, hạn mức khi giữ, nhả, nhận và hủy. Chạy ba kế hoạch. Đi qua ngưỡng chặn và ngoại lệ từng đơn.
- Thu một phần, giãn, miễn, tất toán và gửi trùng. Kiểm từng phân bổ gốc, lãi, dự báo, hạn mức và số phiếu. Đối chiếu ảnh, lịch sử duyệt, nhận, kiểm hàng và khoản hoàn với kho.
- Đối chiếu Dashboard, hai workbook, đơn bán, hoàn, thu, tuổi nợ và ngoài vụ tại cùng mốc. Theo dõi 403 ngoài dự kiến, 409 lặp, 5xx, thời gian truy vấn và bộ nhớ xuất file.
- Dừng ghi ngay nếu lệch dù 1 đ sau làm tròn, phát sinh phiếu hoặc lãi trùng, sai quyền, mất chứng từ, mất lịch miễn hoặc lệch tồn. Cô lập job, hàng đợi và webhook. Lưu ID và mốc sự cố, chụp trạng thái hiện tại.
- Lùi UI tương thích trước. Chỉ hạ API khi vẫn đọc đúng lịch và không làm trùng giao dịch. Không ép Down khi có exempt_month_starts khác rỗng. Nếu cần, phục hồi vào DB riêng, so sánh và xử lý từng giao dịch sau backup với người phụ trách. Chỉ đổi đích sau xác nhận số liệu và thử đăng nhập, thu, hoàn, xuất báo cáo. Đối chiếu webhook bị giữ trước khi cho chạy lại.
