# Báo cáo bán hàng, giao hàng và COD — 09/12/2026

Đã triển khai thay đổi trong 5 repository: Backend-Agrisage, Management-Webs, Farmer-Web, Farmer-Mobile và Delivery-Mobile. Kết quả dưới đây phân biệt kiểm thử HTTP với PostgreSQL thật, kiểm thử trình duyệt dùng API giả lập và phần chưa kiểm chứng trên môi trường vận hành.

## 1. Năm luồng chính

| Luồng | Hành vi đã triển khai | Kiểm chứng thực tế |
|---|---|---|
| Trả đủ, nhận tại quầy | Popup tiền mặt/payOS tại POS; kiểm tra tồn trước thu; bàn giao thực tế mới xuất kho và hoàn tất; in hóa đơn và soạn đơn mới | HTTP + PostgreSQL: tiền mặt, replay không thu/xuất kho lại. Trình duyệt: thu tiền, bàn giao, in hóa đơn |
| Mua chịu, nhận tại quầy | Kiểm tra điều kiện tín dụng hiện hành; giữ hạn mức khi xác nhận; chuyển sang công nợ chính thức khi bàn giao | HTTP + PostgreSQL: công nợ và xuất kho một lần. Trình duyệt: chọn khách quen, mua chịu và bàn giao |
| Thanh toán trước, giao tận nơi | Chờ backend xác minh payOS hoặc nhận tiền mặt; tự xác nhận, giữ hàng và chuẩn bị; chuyển thẳng sang phân công | HTTP + PostgreSQL: tiền mặt, payOS mô phỏng đã xác minh, phục hồi khi thiếu tồn. Trình duyệt: chờ xác minh rồi mới chuyển sang chuẩn bị |
| COD, giao tận nơi | Xác nhận và giữ hàng khi chưa thu tiền; thu theo hàng thực giao; tiền mặt tài xế giữ tách khỏi tiền đã về cửa hàng; đủ hàng và tiền mới hoàn tất | HTTP + PostgreSQL: tiền mặt, chuyển khoản đã xác minh, nhiều chuyến, thiếu tiền, đối soát và replay. Trình duyệt: tạo, phân công, đối soát |
| Mua chịu, giao tận nơi | Giữ hàng và hạn mức khi xác nhận; xuất kho lúc bàn giao tài xế; ghi công nợ theo lượng thực giao; công nợ chưa đến hạn không cản hoàn tất giao hàng | HTTP + PostgreSQL: giao đủ, giao nhiều lần và hủy sau nhận hàng trả về. Trình duyệt: tạo đơn và mở chuẩn bị |

payOS trong kiểm thử HTTP dùng chức năng mô phỏng của test host; chưa thực hiện giao dịch ngân hàng thật.

## 2. Màn hình đã sửa

- **Management Web / POS:** giữ khách lẻ/khách quen, giá và quy cách; bổ sung thời điểm trả trước/COD; nút chính thay đổi theo năm luồng; lưu đơn chờ; popup thanh toán ngay tại POS. Đóng popup có đơn đang chờ thanh toán giữ lại mã đơn để xử lý tiếp.
- **Chuẩn bị & phân công:** dùng chung tại POS và quản lý đơn; người nhận, điện thoại, địa chỉ, quy cách, lượng đã giao/đã lập phiếu/còn lập phiếu, FEFO, đổi lô hợp lệ, tiền cần thu, tài xế, lịch và ghi chú. Tạo phiếu và phân công trong một yêu cầu. Hủy đơn nằm trong menu phụ, có lý do và xác nhận ngay trong vùng nội dung.
- **Chi tiết phiếu giao:** hiển thị COD, chỉnh tài xế/lô/lịch trước xuất kho; một nút chính “Xuất kho & bàn giao”, kể cả phiếu nháp cũ chưa có tài xế. Dùng bộ chọn lịch chung, chặn lịch sửa thiếu giờ/quá khứ; lịch cũ giữ nguyên không cản xử lý. Các ô sửa nằm trong nội dung cuộn. Menu phụ có nhận hàng chưa giao trả về, hủy và xử lý chuyến.
- **Quản lý đơn:** thanh tiến trình giao hàng còn bốn bước, không xuống dòng; bỏ nút bắt đầu chuẩn bị, sẵn sàng giao và hoàn tất thủ công; giữ đường xử lý đơn cũ đang chờ xác nhận và ngoại lệ COD thiếu tiền.
- **Thanh toán / Đối soát COD:** tổng hợp theo tài xế, tiền đã thu, về cửa hàng trực tiếp, đang giữ, đã bàn giao; nhận tiền một phần hoặc nhiều khoản cùng lúc, ghi chú ca/bàn giao và lịch sử người xác nhận.
- **Web tài xế và Delivery Mobile:** thông tin thanh toán/COD, số tiền mặt thực thu, liên kết payOS theo phiếu giao và tải lại kết quả hệ thống; nút xác nhận phù hợp; giữ bằng chứng, giao một phần và thất bại.
- **Farmer Web và Farmer Mobile:** nhận biết COD và trạng thái đang giao; hiển thị trạng thái đơn từ API. Không thêm lựa chọn COD vào checkout của nông dân trong thay đổi này.
- **Hóa đơn:** dùng hóa đơn đã lưu, mở/in lại từ POS và lịch sử; lỗi in hoặc lưu hóa đơn không bán/thu tiền lần hai.

Ảnh kiểm tra giao diện ở [thư mục bằng chứng](../../../Management-Webs/artifacts/sales-fulfillment-cod/), gồm POS và phân công ở 1440px/390px, mua chịu, chờ xác minh payOS, thanh bốn bước và đối soát COD. Bộ kiểm tra dùng font biểu tượng đã cài để không phụ thuộc truy cập Google Fonts.

## 3. API và hợp đồng

Hợp đồng chi tiết: [SALES_FULFILLMENT.md](../reference/api-flows/SALES_FULFILLMENT.md).

| API | Thay đổi |
|---|---|
| `POST /api/counter-sales/checkout` | Tạo và xử lý POS trong transaction; `operationKey`, `collectCash`, `handOver`, `defer`; dùng các bước nghiệp vụ hiện có |
| `POST /api/counter-sales/{id}/finish` | Tiếp tục đúng đơn đã có, chỉ thu phần còn thiếu nếu được yêu cầu/quyền cho phép; không thu lại sau payOS |
| `POST /api/deliveries` | Thêm `assignedToUserId`, `operationKey`, lô tùy chọn theo dòng; tạo, phân bổ và phân công nguyên tử |
| `GET /api/deliveries/drivers` | Danh sách tài xế trong cửa hàng theo quyền phân công; không phụ thuộc quyền quản trị nhân viên |
| `PUT /api/deliveries/{id}/schedule` | Sửa lịch/ghi chú trước bàn giao |
| `POST /api/deliveries/{id}/receive-remainder` | Xác nhận đã kiểm nhận toàn bộ hàng chưa giao trả về; lý do bắt buộc; nhập kho thực tế một lần |
| `POST /api/deliveries/{id}/cod-payment` | Backend xác định đơn và số tiền; kiểm tra tài xế sở hữu chuyến đang giao; tạo liên kết payOS |
| Hoàn thành lần giao | Thêm `codCashCollected`; kiểm tra lượng thực giao, số còn phải thu và không thu vượt |
| `GET /api/payments/cod`, `/history`, `/summary` | Khoản tài xế đã thu, lịch sử bàn giao và tổng hợp tài xế; yêu cầu quyền đọc thanh toán |
| `POST /api/payments/cod/remit` | Nhận tiền mặt thực tế theo nhiều khoản/một phần; quyền thu tiền, operation key và replay |

Phản hồi phiếu giao bổ sung `issueStockMovementId`, `stockReturnedAt`, thông tin thanh toán và trạng thái đối soát. `SettlementType` thêm `COD`, `OrderStatus` thêm `OUT_FOR_DELIVERY`; giữ các giá trị và route cũ để tương thích.

## 4. Quy tắc kho, tài chính và ngoại lệ

1. **Kho:** xác nhận giữ hàng; bàn giao tài xế mới tạo biến động xuất kho, giữ nguyên giá vốn và quy cách; bắt đầu/hoàn thành lần giao không xuất lần hai. Lô hết hạn/không bán được và lượng không đủ theo trạng thái bao nguyên/hàng lẻ bị từ chối.
2. **Doanh thu:** xuất kho bàn giao chưa ghi doanh thu giao hàng. Báo cáo ghi nhận lượng giao thành công tại thời điểm hoàn thành lần giao và giá vốn của lần xuất gốc; dữ liệu cũ dùng cách ghi nhận lịch sử.
3. **Mua chịu:** giữ và chuyển hạn mức qua logic tín dụng hiện có; ghi nợ theo phần thực giao, giải phóng phần hủy. Nhiều lần giao trên cùng lần xuất có khóa chống trùng theo lần giao.
4. **COD:** không tạo công nợ khách hoặc giữ hạn mức. Tiền mặt thu là thanh toán khách một lần và đồng thời tạo sổ tiền tài xế giữ. Đối soát chỉ chuyển trạng thái giữ tiền, không tạo thêm thanh toán, công nợ hay doanh thu.
5. **Nhiều chuyến:** không lập vượt lượng còn lại. Tiền mặt gắn với đúng chuyến đã thu kể cả khi chuyến sau giao xong trước. Tiền trực tiếp về cửa hàng được phân bổ theo thứ tự phiếu ổn định; tổng thu không vượt phần phải trả.
6. **Giao thiếu/thất bại:** giữ đơn mở; hàng đã bàn giao vẫn ngoài kho. Giao lại dùng lần xuất gốc; nhận hàng trả về phải xác nhận kiểm nhận thực tế. Lô trả về hết hạn/bị khóa được nhập kho nhưng không tự giữ lại để bán.
7. **Hủy:** trước xuất giải phóng hàng/hạn mức; sau xuất yêu cầu nhận hàng trả về trước. Hủy một phần điều chỉnh phần phải thanh toán; hoàn tiền dùng nghiệp vụ hoàn tiền hiện có. Không tự cộng tồn chỉ vì hủy.
8. **Thiếu COD:** không hoàn tất hoặc chuyển sang mua chịu. Tạo sự cố giao hàng, nhân viên có quyền thu tiền xử lý số còn thiếu; thanh toán bổ sung chỉ hoàn tất khi đủ tiền và đủ hàng.
9. **Đã trả tiền nhưng thiếu hàng để xác nhận:** giao dịch payOS đã xác minh được commit trước; xác nhận ở transaction tiếp theo. Lỗi giữ hàng tạo dấu vết cần xử lý; worker có thể thử lại; không thu lại tiền. Chỉ tự phục hồi các đơn POS mới có marker `POS_CHECKOUT`.
10. **Chống trùng và phân quyền:** khóa cửa hàng/đơn/phiếu/lô theo bước, transaction bao nghiệp vụ, operation key và các ràng buộc duy nhất; driver chỉ thao tác chuyến thuộc phạm vi; nhận đối soát cần quyền thu tiền. Không tin giá trị tổng tiền hoặc kết quả ngân hàng từ trình duyệt.

## 5. Migration và dữ liệu lịch sử

Migration [20261209145951_SalesFulfillmentCod](../../src/AgriSage.Infrastructure/Persistence/Migrations/20261209145951_SalesFulfillmentCod.cs):

- Thêm `cod_collections`, `cod_remittances`: tiền tài xế thu và lịch sử bàn giao; FK, kiểm tra số tiền và unique theo payment/lần giao.
- Thêm hai cột nullable ở `deliveries`: liên kết lần xuất và thời điểm nhận hàng trả về.
- Mở rộng ràng buộc trạng thái/settlement; COD chỉ giao tận nơi, không cho mua chịu khách lẻ.
- Tách unique debt theo lần giao và nguồn xuất không thuộc lần giao.
- Model hiện tại có **100 bảng**; snapshot và kiểm thử danh sách bảng đã cập nhật.
- Không backfill lần xuất cho phiếu đã xuất phát trước phiên bản này. Các phiếu cũ không có marker tiếp tục cách xuất khi hoàn thành cũ, tránh xuất hai lần.
- `Down` chặn khi có lịch sử COD/lần xuất mới, tránh xóa lịch sử tài chính.

Migration đã chạy trên các schema PostgreSQL kiểm thử riêng và bản Docker sao chép dữ liệu; kiểm tra model/snapshot và kiểm thử migration đạt. Sau yêu cầu bổ sung của người dùng, **đã sao lưu, chạy preflight và áp dụng lên Supabase**, đối chiếu số dư/chứng từ giữ nguyên; xem [biên bản áp dụng](sales-supabase-migration-20261209.md). Script [sales-fulfillment-cod-preflight.sql](sales-fulfillment-cod-preflight.sql) chỉ đọc, dùng để kiểm tra trùng nợ theo lần giao, trạng thái cũ và chụp số tồn/nợ/hạn mức.

## 6. Kết quả kiểm thử

| Bộ kiểm tra | Kết quả thực tế |
|---|---|
| Backend unit | **1261 đạt**, 0 lỗi |
| Backend integration mặc định | **1352 đạt**, **631 bỏ qua**, 0 lỗi; các bài cần môi trường riêng vẫn bỏ qua |
| HTTP/JWT + PostgreSQL riêng và hồi quy tài chính | **37/37 đạt**, không bỏ qua; gồm 18 kịch bản HTTP sales/fulfillment, migration review và bộ credit/idempotency hiện có |
| Management Web | `tsc -b`, build, lint đạt; lint còn warning, build còn cảnh báo kích thước bundle |
| Trình duyệt POS/COD | Năm luồng, chờ backend xác minh payOS, in hóa đơn, hủy, phân công nguyên tử, thanh bốn bước, phiếu nháp cũ chưa có tài xế, chặn lịch sửa sai và bàn giao, đối soát; desktop 1440px và điện thoại 390px ở luồng COD; đạt |
| Trình duyệt hồi quy hóa đơn | Lưu/tải PDF, in lại không ghi lại đơn, lỗi in, snapshot, lịch sử, email mô phỏng, phân quyền chỉ đọc, mobile và bộ lọc; đạt |
| Trình duyệt hồi quy tiến trình | 10 nhóm kiểm tra: bốn pha, đơn chờ/đã trả/mua chịu, chuẩn bị tích hợp, lịch không hợp lệ, khung giờ, toàn bộ đã lập phiếu, pickup, hủy và mobile; đạt |
| Farmer Web | `tsc -b`, build, lint đạt; còn warning hiện có |
| Delivery Mobile | `flutter analyze` không có vấn đề; **224 kiểm thử đạt** |
| Farmer Mobile | `flutter analyze` không có vấn đề; **928 đạt**, **369 bỏ qua** theo cấu hình bộ test |
| Diff | `git diff --check` trên cả 5 repository đạt |

Không cộng các bộ backend thành một con số duy nhất vì có bài trùng giữa lần chạy mặc định và lần chạy PostgreSQL.

Bằng chứng:

- [Backend mặc định](../../../output/sales-all-offline-tests.log)
- [37 kiểm thử PostgreSQL](../../../output/sales-cod-final-e2e.log)
- [Trình duyệt POS/COD](../../../output/sales-management-browser.log)
- [Hóa đơn](../../../output/sales-invoice-browser.log), [tiến trình đơn](../../../output/sales-order-steps-browser.log)
- [Management build](../../../output/sales-management-build.log), [lint](../../../output/sales-management-lint.log)
- [Farmer Web build](../../../output/sales-farmer-web-build.log), [lint](../../../output/sales-farmer-web-lint.log)
- [Delivery Mobile](../../../Delivery-Mobile/sales-cod-tests.log), [Farmer Mobile](../../../output/sales-farmer-mobile-final.log)

Các kiểm thử HTTP dùng database PostgreSQL 16 tạm ở loopback, mỗi bài tạo/xóa schema riêng. Không dùng database chung làm phương án dự phòng. Build backend đặt riêng trong `bin/sales-verification` để giữ nguyên tiến trình API đang chạy của người dùng.

## 7. Phạm vi chưa được xác nhận vận hành

- Chưa có một lần E2E online nối đồng thời backend thật, Management, Farmer Web/Mobile và thiết bị tài xế thật. Kiểm thử giao diện dùng API fixture; kiểm thử backend dùng HTTP/database thật. Đồng bộ realtime qua mạng thật, camera/GPS, push và máy in vật lý chưa được xác nhận trong lần này.
- Chưa kiểm chứng payOS/ngân hàng thật, callback production hoặc email thật. Kết quả mô phỏng không thay cho các kiểm tra này.
- Các bài bị bỏ qua không được tính là đạt. Script `test-inventory-cross-app-real-api.mjs` đã cập nhật thao tác POS và kiểm tra cú pháp, chưa chạy lại vì cần fixture/môi trường riêng của bộ nhập kho.
- Nhận hàng chưa giao trả về hiện yêu cầu kiểm nhận **toàn bộ phần chưa giao**. Chưa có API nhận về từng phần hoặc bàn giao trực tiếp giữa hai tài xế ngoài đường; đổi tài xế sau xuất phát đi qua nhận trả thực tế và lập phiếu mới.
- Đối soát hỗ trợ chọn nhiều khoản theo tài xế và ghi chú ca; chưa có thực thể ca làm việc/khóa sổ ca riêng. Danh sách khoản thu/lịch sử giới hạn 1000 bản ghi gần nhất; tổng hợp tài xế tính toàn bộ phạm vi, chưa kiểm thử tải dữ liệu lớn.
- Đơn cũ không có marker POS mới tiếp tục quy trình xác nhận lịch sử. Các trạng thái ngoại lệ/giao một phần cũ được giữ để không mất thông tin, dù thanh tiến trình chỉ còn bốn pha.
- Chưa commit hoặc đẩy mã. Bản Docker thử đã chạy và kiểm tra API/web, sau đó dừng theo yêu cầu người dùng. Migration đã áp dụng Supabase; người dùng tự khởi động lại ứng dụng bằng mã mới.
