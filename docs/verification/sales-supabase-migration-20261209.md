# Áp dụng migration Supabase — 09/12/2026

Đã thực hiện theo yêu cầu trực tiếp của người dùng: áp dụng migration lên Supabase và dừng ứng dụng để người dùng tự chạy.

- Trước: `20261209145235_DebtExtensionRequests`.
- Sau: `20261209145951_SalesFulfillmentCod`.
- Build Release đạt; EF database update hoàn thành thành công.
- Preflight: không có công nợ trùng theo lần giao.
- Đã kiểm tra hai bảng COD, hai cột bổ sung của phiếu giao, các ràng buộc COD và unique index công nợ theo lần giao.

Đối chiếu trước/sau cho kết quả giữ nguyên: 786 đơn, 126 phiếu giao, 735 thanh toán, 64 khoản công nợ; tồn thực 59.438, giữ hàng 88, dư nợ 26.876.000 và hạn mức đang giữ 0. Migration không tạo khoản thu hoặc đối soát COD lịch sử.

Bằng chứng cục bộ tại `D:/Capstone/output/sales-supabase-migration-20261209`:

- `supabase-before-sales-cod.dump`: bản sao lưu public schema và dữ liệu trước khi áp dụng.
- `before.json`, `after.json`: số lượng chứng từ và số dư trước/sau.
- `preflight-before.txt`, `schema.json`: kết quả kiểm tra dữ liệu và schema.
- `build.log`, `migrate.log`: kết quả build và áp dụng EF migration.

Đã dừng API, Management Vite và hai terminal chuyên chạy các lệnh này; đã dừng cả bốn container của `agrisage-sales-preview`, giữ nguyên volume dữ liệu. Các cổng 5173, 5174, 5206, 5273, 5274, 5306 và 55440 không còn lắng nghe sau khi dừng. Không tự khởi động lại ứng dụng.
