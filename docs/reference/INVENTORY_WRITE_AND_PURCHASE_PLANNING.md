# An toàn giao dịch kho và kế hoạch nhập

## Giai đoạn 1

- POS, điều chỉnh kho và tạo phiếu nhập thủ công nhận khóa UUID do client giữ cho cùng một thao tác. Các client cũ có thể bỏ qua khóa trong giai đoạn chuyển tiếp.
- Bản ghi thao tác duy nhất theo cửa hàng, người thao tác, nghiệp vụ và khóa. Bản ghi lưu SHA-256 của yêu cầu và ID chứng từ kết quả trong cùng transaction với giao dịch. Gửi lại cùng nội dung đọc chứng từ hiện có. Một khóa có nội dung khác trả 409. Giữ bản ghi kể cả khi phiếu nháp bị xóa.
- Cùng một nhà cung cấp, hóa đơn và mã giao hàng chuẩn hóa chỉ được dùng cho một phiếu đang hiệu lực. Không có mã giao hàng tương ứng một lần nhận mặc định. Các lần giao bổ sung có mã riêng, kể cả khi phiếu cũ chưa có mã. Phiếu hủy hoặc xóa không chiếm mã.
- Manual và Excel dùng quy tắc sản phẩm, quy cách, lô, ngày nhận, NSX/HSD, giới hạn số lượng và tiền. Kiểm tra lại trước khi ghi tăng tồn kho. Khóa cửa hàng bảo vệ kiểm tra hóa đơn và tạo phiếu, khóa phiếu bảo vệ chuyển trạng thái.

## Kế hoạch và duyệt nhập hàng

- Nhân viên tạo bản nháp, gửi duyệt và sửa rồi gửi lại khi bị từ chối. Chủ cửa hàng duyệt hoặc từ chối kế hoạch đã gửi, hoặc duyệt trực tiếp kế hoạch do mình lập. Giữ mã API `COMMITTED` cho trạng thái Đã duyệt. Chỉ `ORDERED` và `PARTIALLY_RECEIVED` cho phép lập phiếu nhập liên kết cùng cửa hàng, cùng nhà cung cấp.
- Một kế hoạch có thể nhận nhiều đợt. Cộng số lượng đã xác nhận theo sản phẩm và đơn vị cơ sở. Hoàn thành khi mọi dòng đã nhận đủ. Chủ cửa hàng có thể kết thúc thiếu hàng kèm lý do sau khi xử lý các phiếu đang chờ duyệt.
- Khi xác nhận phiếu, kiểm tra số lượng còn lại lũy kế và so từng đơn giá trên cùng đơn vị cơ sở. Vượt số lượng, vượt giá, thiếu giá trong kế hoạch hoặc có sản phẩm ngoài kế hoạch đều cần chủ cửa hàng duyệt. Phần vượt đã được duyệt được tính vào lượng thực nhận. Sản phẩm ngoài kế hoạch được ghi kho và truy vết trên phiếu.
- Phiếu nhập đột xuất do chủ cửa hàng lập và tự xác nhận có thể ghi kho ngay. Phiếu đột xuất do nhân viên lập, hoặc phiếu cũ chưa xác minh được người lập, phải chờ duyệt. Quyền xác nhận trực tiếp là `GOODS_RECEIPTS.CONFIRM`.
- Ghi tồn, lô, giá vốn, biến động kho và nhật ký trong cùng giao dịch khi phiếu được xác nhận. Giao dịch giữ khóa cửa hàng rồi khóa phiếu. Yêu cầu lặp lại sau khi phiếu đã xác nhận trả kết quả hiện có. Lịch sử phê duyệt và thông báo dùng audit log và notification outbox.
- Phiếu đã lập trước khi kế hoạch nhận đủ vẫn có thể được duyệt ngoại lệ. Kế hoạch hủy hoặc kết thúc thiếu hàng dừng việc nhận hàng. Màn hình đề xuất trừ phần hàng đã đặt còn mở dự kiến đến trong thời gian cung ứng, dựa trên cùng snapshot PostgreSQL với tồn có thể bán và lịch sử bán.

## Thay đổi dữ liệu

- Migration `PurchaseReceivingApproval` bổ sung trạng thái kế hoạch và người lập phiếu nhập. Phiếu lịch sử giữ nguyên dữ liệu; cột người lập mới có thể rỗng. Ràng buộc mới cho phép ghi số thực nhận lớn hơn số đặt sau khi duyệt ngoại lệ.

- Migration `InventoryWriteSafetyAndPurchasePlans` thêm `inventory_write_operations`, `purchase_plans` và `purchase_plan_lines`. Phiếu nhập cũ có `purchase_plan_id` và `supplier_delivery_reference` rỗng. Migration không cập nhật phiếu cũ.
- Index duy nhất áp dụng cho khóa thao tác và mã giao hàng đã điền. Khi bỏ trống mã giao hàng, API kiểm tra trùng trong transaction dưới khóa cửa hàng. Nếu đã có phiếu lịch sử trùng số hóa đơn, xác nhận phiếu nháp có thể yêu cầu bổ sung mã giao tương ứng với chứng từ thực tế.
- Số chờ nhập từng dòng bằng số đã đặt trừ số đã nhận, cùng đơn vị cơ sở. Chỉ kế hoạch đang mở tham gia đề xuất. Khi hủy phần còn lại, số đã nhận và các biến động đã ghi sổ được giữ để đối chiếu.
