# Nghiệp vụ kho và báo cáo giai đoạn 3 và 4

## Các trường hợp ngoại lệ trước khi triển khai

- Dòng nhận thiếu giữ kế hoạch mở với phần chưa nhận. Ngày dự kiến đã qua giữ lượng đang chờ trên màn kế hoạch và loại khỏi lượng về kịp. Có thể cập nhật ngày dự kiến.
- Hủy kế hoạch loại phần còn lại khỏi đề xuất. Phiếu nháp đã liên kết không còn đủ điều kiện xác nhận. Lặp thao tác hủy trả trạng thái đã hủy.
- Yêu cầu tạo hoặc trả/đảo gửi lại với cùng khóa và nội dung trả chứng từ đã ghi. Khóa khác nội dung trả xung đột.
- Phiếu đã xác nhận có thể trả từng phần theo dòng ở giá vốn bình quân hiện tại. Đảo toàn phiếu dùng giá vốn đã ghi, chỉ áp dụng khi các lô chưa có biến động vật lý kế tiếp và chưa có phiếu trả từ chứng từ đó. Ghi dòng đảo riêng và giữ lịch sử nhập gốc. Tồn giữ chỗ được bảo toàn.
- Trả để hoàn tiền không tạo nghĩa vụ giao thêm và không giảm lượng nhận dùng tính tiến độ kế hoạch. Trả để giao bù giảm lượng nhận ròng, mở lại kế hoạch chưa hủy và tính phần còn phải giao; kế hoạch đã hủy vẫn đóng. Đảo phiếu nhập sai giảm lượng nhận ròng. Các thao tác cập nhật tồn, sổ kho và kế hoạch trong cùng transaction. Phiếu nhập gốc và từng dòng trả trong sổ kho giữ lịch sử lượng nhận và trả; reason code phân biệt `SUPPLIER_RETURN_REFUND`, `SUPPLIER_RETURN_REPLACEMENT`. `SUPPLIER_RETURN` cũ không có đủ dữ liệu xác định phương án và không được tự phân loại.

## Phạm vi ghi sổ và phân tích

- Lịch sử kho lọc theo ngày ghi sổ cho chứng từ đã ghi, dùng ngày phát sinh cho chứng từ nháp. Mã mới lấy từ sequence PostgreSQL dùng chung để tránh trùng khi hai giao dịch chạy đồng thời. Mã chứng từ lịch sử được giữ để đối chiếu.
- Kiểm kê giữ snapshot khi bắt đầu và khi thêm lô. Có thể bổ sung lô phát sinh. Lô mới khai báo được cách ly cho tới khi xử lý theo quy trình kho.

## API và PostgreSQL

| Luồng | API | Dữ liệu chính |
| --- | --- | --- |
| Trả và đảo phiếu | `POST /api/goods-receipts/{id}/supplier-returns`, `POST /api/goods-receipts/{id}/reverse` | `goods_receipts`, `stock_movements`, `stock_movement_items`, `inventory_lot_balances`, `purchase_plan_lines`, `inventory_write_operations` |
| Lô phát sinh và lịch sử đếm | `POST /api/stocktakes/{id}/items`, `GET /api/stocktakes/{id}/history` | `stocktakes`, `stocktake_items`, `inventory_lots`, `audit_logs` |
| Cảnh báo, thẻ kho và Excel | `GET /api/inventory/alerts?type=OVERSTOCK`, `GET /api/inventory/stock-card`, `GET /api/inventory/stock-summary/export` | Ngưỡng tối đa sản phẩm, sổ kho, tồn hiện tại |

- Migration `20261202155555_InventoryOperationsPhaseThree` thêm sequence mã biến động, chỉ mục ngày ghi sổ, ngưỡng tối đa và liên kết từ dòng biến động tới dòng nhận. Migration `20261203090000_InventoryForwardOnlySafety` chủ động từ chối Down tự động vì schema cũ không biểu diễn được `REVERSED` và có thể mất dữ liệu. Khi cần khôi phục, dùng bản sao lưu đã kiểm chứng theo quy trình vận hành hoặc triển khai bản sửa tương thích tiến; không đổi trạng thái nghiệp vụ để ép Down. Guard chỉ có hiệu lực sau khi migration này đã áp dụng, không thay thế sao lưu và diễn tập phục hồi.
- Trước nâng cấp, lưu bản backup nhất quán và thử khôi phục sang database riêng; ghi lại phiên bản ứng dụng, migration, số chứng từ và tổng tồn/giữ chỗ/giá vốn. Sau nâng cấp, đối chiếu lại các chỉ số và thử nhánh hoàn tiền/giao bù. Khi phát hiện lỗi, ưu tiên dừng ghi và sửa tiến trên bản sao, kiểm chứng rồi triển khai; khôi phục backup chỉ là khôi phục về thời điểm backup và phải đối soát, tái xử lý các giao dịch sau thời điểm đó từ nguồn chứng từ tin cậy. Bản ứng dụng cũ không nhận biết mã lý do trả mới, vì vậy không hạ riêng ứng dụng sau khi đã ghi các mã đó. Không tự động xóa, đổi trạng thái hoặc sửa migration history để quay lui.
- Cảnh báo hết hạn tính toàn bộ tồn đã hết hạn hoặc bị khóa/cách ly và áp dụng FEFO cho phần có thể bán.
- Trả nhà cung cấp ghi nhận nghiệp vụ kho. Hoàn tiền và công nợ nhà cung cấp không thuộc luồng này.
