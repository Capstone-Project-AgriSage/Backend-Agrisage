# An toàn giao dịch kho và kế hoạch nhập

## Giai đoạn 1

- POS, điều chỉnh kho và tạo phiếu nhập thủ công nhận khóa UUID do client giữ cho cùng một thao tác. Các client cũ có thể bỏ qua khóa trong giai đoạn chuyển tiếp.
- Bản ghi thao tác duy nhất theo cửa hàng, người thao tác, nghiệp vụ và khóa. Bản ghi lưu SHA-256 của yêu cầu và ID chứng từ kết quả trong cùng transaction với giao dịch. Gửi lại cùng nội dung đọc chứng từ hiện có. Một khóa có nội dung khác trả 409. Giữ bản ghi kể cả khi phiếu nháp bị xóa.
- Cùng một nhà cung cấp, hóa đơn và mã giao hàng chuẩn hóa chỉ được dùng cho một phiếu đang hiệu lực. Không có mã giao hàng tương ứng một lần nhận mặc định. Các lần giao bổ sung có mã riêng, kể cả khi phiếu cũ chưa có mã. Phiếu hủy hoặc xóa không chiếm mã.
- Manual và Excel dùng quy tắc sản phẩm, quy cách, lô, ngày nhận, NSX/HSD, giới hạn số lượng và tiền. Kiểm tra lại trước khi ghi tăng tồn kho. Khóa cửa hàng bảo vệ kiểm tra hóa đơn và tạo phiếu, khóa phiếu bảo vệ chuyển trạng thái.

## Giai đoạn 2

- Lưu kế hoạch và dòng kế hoạch theo quy cách mua, kèm số lượng quy đổi và ngày dự kiến nhận. Kế hoạch đi từ nháp sang đã đặt. Từng phiếu nhập liên kết cùng cửa hàng, cùng nhà cung cấp. Chỉ phiếu đã xác nhận được cộng vào lượng đã nhận. Dữ liệu đã nhận được đối chiếu theo dòng kế hoạch, hỗ trợ nhiều lô và nhiều đợt.
- Xác nhận phiếu giữ khóa cửa hàng và khóa phiếu trước khi kiểm tra tổng đã nhận và ghi sổ. Đặt hàng, dời ngày dự kiến, hủy và xác nhận nhận hàng dùng cùng thứ tự khóa. Từ chối nhận vượt mức đã đặt. Kế hoạch hoàn thành khi tất cả dòng đã nhận đủ. Phiếu nháp và việc đặt hàng không làm thay đổi tồn vật lý.
- Công thức đề xuất trừ tồn có thể bán và phần hàng đã đặt còn mở dự kiến đến trong thời gian cung ứng. Hàng quá hạn hoặc về muộn hiển thị riêng để người dùng quyết định.
- Tồn kho, lịch sử bán và số đang về được đọc từ cùng một snapshot PostgreSQL. Phiếu nhập xác nhận trong lúc chạy báo cáo không làm mất hoặc đếm hai lần lượng vừa nhận.

## Thay đổi dữ liệu

- Migration `InventoryWriteSafetyAndPurchasePlans` thêm `inventory_write_operations`, `purchase_plans` và `purchase_plan_lines`. Phiếu nhập cũ có `purchase_plan_id` và `supplier_delivery_reference` rỗng. Migration không cập nhật phiếu cũ.
- Index duy nhất áp dụng cho khóa thao tác và mã giao hàng đã điền. Khi bỏ trống mã giao hàng, API kiểm tra trùng trong transaction dưới khóa cửa hàng. Nếu đã có phiếu lịch sử trùng số hóa đơn, xác nhận phiếu nháp có thể yêu cầu bổ sung mã giao tương ứng với chứng từ thực tế.
- Số chờ nhập từng dòng bằng số đã đặt trừ số đã nhận, cùng đơn vị cơ sở. Chỉ kế hoạch đang mở tham gia đề xuất. Khi hủy phần còn lại, số đã nhận và các biến động đã ghi sổ được giữ để đối chiếu.
