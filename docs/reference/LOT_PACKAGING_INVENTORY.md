# Tồn bao nguyên và hàng lẻ theo lô

Yêu cầu người dùng ngày 04/12/2026: quản lý đóng gói thực tế trên cùng nguồn tồn và giá vốn lô.

## Quy tắc đã xác nhận

- Tổng tồn vẫn là `inventory_lot_balances.quantity_on_hand`, theo đơn vị cơ sở; không tạo kho bao và kho kg độc lập.
- Mỗi lô đối chiếu theo quy cách quản lý của sản phẩm: số bao nguyên và lượng hàng lẻ đã mở. Hàng lẻ có thể lớn hơn một bao; không tự chia kg lẻ thành bao nguyên.
- Bán bao chỉ dùng bao nguyên còn trống; bán đơn vị cơ sở chỉ dùng hàng lẻ. Khi thiếu lẻ, nhân viên phải xác nhận mở bao riêng trước khi bán. Không tự mở trong FEFO, giữ chỗ hay xuất kho.
- FEFO chỉ chọn lô ACTIVE, còn hạn, đã xác nhận đóng gói và có đúng dạng hàng cần bán; xếp hạn dùng trong nhóm phù hợp. Mỗi phần lấy nguyên bao phải là bội nguyên của quy cách.
- Dữ liệu cũ giữ bao nguyên và hàng lẻ NULL, nghĩa là chưa xác định. Migration không chia tổng kg hoặc suy luận từ đơn vị trên phiếu cũ. Lô này bị chặn bán theo bao/kg cho tới khi được đối chiếu.
- Xác nhận đóng gói phải khớp tổng tồn và không có giữ chỗ chưa xử lý. Mở bao chỉ lấy bao chưa giữ; tổng lượng, tổng giá trị và bình quân giá vốn không đổi. Các thao tác có khóa lô, version, transaction, operation key và audit.
- Phiếu nhập mới chọn đúng quy cách bao quản lý: xác nhận nhập N bao ghi tăng N bao nguyên, không tăng hàng lẻ; lô mới sẵn sàng bán bao. Nhập thêm vào lô đã xác nhận giữ nguyên phân loại và giữ chỗ. Nhập vào lô cũ chưa xác nhận vẫn để chưa xác nhận vì không biết phần tồn cũ.
- Nhập theo quy cách khác, trả, điều chỉnh hoặc đảo chưa khai báo dạng đóng gói làm mất hiệu lực phần đối chiếu đóng gói, yêu cầu kiểm tra lại; không tự suy diễn hàng trả còn nguyên bao. Giữ chỗ hiện hữu vẫn có lịch sử và được giải phóng đúng dạng.
- Giá vốn bao = tổng giá trị / tổng đơn vị cơ sở × hệ số bao. Giá vốn kg là bình quân lô. Không tự sửa chứng từ giá vốn cũ.

## Schema bổ sung

`inventory_lot_balances`: nullable `stock_packaging_id` FK product_packagings (Restrict), `stock_packaging_conversion` bigint > 1, `whole_package_count` bigint >= 0, `loose_base_quantity` bigint >= 0; `whole_reserved_base_quantity` bigint NOT NULL DEFAULT 0.

Xác nhận khi hai số đếm khác NULL, có quy cách và `whole_package_count * stock_packaging_conversion + loose_base_quantity = quantity_on_hand`. Giữ bao nguyên không quá lượng bao; giữ lẻ không quá lượng lẻ. Mọi số lượng giữ không vượt tổng. `version` có sẵn bảo vệ cả thay đổi đóng gói không đổi tổng kg.

`inventory_reservation_items`: `packaging_kind` varchar(20), BASE / WHOLE / LOOSE / UNVERIFIED. Bản ghi lịch sử mặc định UNVERIFIED, không nhận diện là bao hay hàng lẻ. Mỗi giữ chỗ mới ghi dạng để tiêu thụ, đổi lô và giải phóng chính xác.

Không backfill số bao/lẻ. Migration additive; không sửa tổng tồn, giữ chỗ, giá vốn, phiếu nhập hoặc sổ kho cũ. Down phải từ chối khi có thông tin đóng gói mới để tránh mất thông tin nghiệp vụ.

## API

Hiển thị số lượng: stock summary bổ sung số nguyên quy cách/lẻ đã giữ và chưa giữ (mọi trạng thái), tách khỏi số bán được (chỉ lô đủ điều kiện). Cảnh báo trả đơn vị cơ sở/quy cách và ghi rõ phạm vi lô hay sản phẩm. Thẻ kho và báo cáo lịch sử chỉ có số cơ sở và quy cách quy đổi, không suy diễn đóng gói lịch sử từ trạng thái hiện tại. Tồn mục tiêu giữ nguyên nhu cầu gốc, ghi số quy cách tương đương; chỉ lượng đặt nhập làm tròn theo quy cách mua. Các bổ sung là read-only, không thay schema hoặc dữ liệu tồn.

Component dùng chung `QuantityDisplay` phân biệt `physical`, `demand`, `purchase`, `equivalent` và `base`. Ví dụ tồn đã đếm **70 bao + 59 kg lẻ**, dưới là tổng **3.559 kg**; nếu chưa đếm chỉ hiển thị **3.559 kg** và trạng thái chưa xác nhận. Mục tiêu **1.041 kg** ghi tương đương **20,82 bao**, không biến thành tồn 21 bao/1.050 kg. Đề xuất đặt **21 bao** có tổng quy đổi **1.050 kg**. Các số liệu lịch sử luôn có đơn vị và chữ “quy đổi” khi hiển thị quy cách tương đương.

Cảnh báo ghi **Tồn thực tế**, **Đã giữ**, **Ngưỡng cảnh báo**: tồn tối đa so với tồn thực tế, tồn tối thiểu so với tổng bán được; hết hàng là 0 bán được; cảnh báo hạn dùng không dùng ngưỡng số lượng. Mỗi dòng chỉ rõ phạm vi lô hay tổng sản phẩm.

- POST `/api/inventory/lots/{id}/packaging/confirm`: packagingId, wholePackageCount, looseBaseQuantity, expectedVersion, operationKey, reason.
- POST `/api/inventory/lots/{id}/packaging/open`: packageCount, expectedVersion, operationKey, reason.
- Quyền tương ứng: INVENTORY.CONFIRM_PACKAGING cho chủ cửa hàng hoặc người được giao quyền; INVENTORY.OPEN_PACKAGES mặc định cho nhân viên bán hàng, chủ cửa hàng và Admin. API không đổi giá vốn hoặc lượng tồn tổng.
- Lot DTO trả `packaging` gồm trạng thái xác nhận, quy cách, số bao, lẻ, giữ chỗ theo dạng, version và giá vốn bao/cơ sở. Stock summary phân biệt lượng quy đổi từ tổng và bao nguyên đã xác nhận; cảnh báo thiếu tổng theo ngưỡng hiện có, hết bao nguyên là cảnh báo riêng về dạng hàng.

## Giao dịch và kiểm chứng

Use case bán giữ quyền sở hữu transaction hiện tại. Khóa balance theo thứ tự ID trước khi kiểm tra hoặc thay đổi cả lượng và đóng gói. Xác nhận/mở bao dùng store lock rồi balance lock; đọc version sau khóa. Thay đổi trạng thái lô cũng khóa balance để không chạy xuyên qua kiểm tra đủ điều kiện bán.

Integration test: migration không suy diễn legacy; tổng và giá trị không đổi khi mở; hỗn hợp bao/lẻ; thiếu bao dù đủ tổng kg; thiếu lẻ dù còn bao; blocked/expired; giữ và hủy đúng dạng; rollback cả giao dịch; hai transaction cạnh tranh bao cuối; optimistic concurrency; giá vốn bao/kg; FEFO trong dạng hàng đủ điều kiện.

## Flow thao tác và ví dụ thuyết trình

1. **Phiếu nhập hàng** → tạo phiếu → chọn sản phẩm và quy cách **bao (50 kg)** → nhập 20 bao, đơn giá 625.000 đ/bao, số lô và hạn dùng → gửi duyệt/xác nhận theo quyền. Chỉ phiếu đã xác nhận mới cộng tồn.
2. **Tồn kho** → mở chi tiết sản phẩm → tab **Lô hàng**. Lô mới hiển thị **20 bao nguyên, 0 kg lẻ, tổng 1.000 kg**, giá vốn **625.000 đ/bao và 12.500 đ/kg**. Không tự chuyển bao thành hàng lẻ.
3. Khi khách cần mua 7 kg, vào menu **⋮** của đúng lô → **Mở bao nguyên** → nhập **1 bao**, ghi lý do → **Xác nhận**. Kho còn **19 bao nguyên + 50 kg lẻ**, tổng và giá trị vẫn giữ nguyên.
4. Vào màn hình bán hàng → chọn đơn vị **kg**, nhập **7 kg** → kiểm tra lô được FEFO đề xuất → xác nhận và hoàn tất giao hàng/xuất bán. Kho còn **19 bao + 43 kg lẻ = 993 kg**. Giá trị tồn còn **12.412.500 đ**.
5. Quay lại **Tồn kho** và **Thẻ kho** để đối chiếu: nhập +1.000 kg, xuất bán −7 kg; mở bao chỉ thay đổi đóng gói và có audit, không tạo lượng tồn mới.

Lời trình bày: “Hệ thống lưu một nguồn tồn theo lô, đồng thời theo dõi bao nguyên thực tế và hàng đã mở. Nhập bằng bao làm tăng bao nguyên. Bán bao chỉ giữ bao nguyên; bán kg chỉ giữ hàng lẻ. Nhân viên xác nhận mở bao khi cần, nên tổng kg không bị nhân đôi và không thể bán phần lẻ như bao còn niêm phong.”

Với lô cũ, mở **⋮ → Xác nhận đóng gói thực tế**, nhập số đã đếm và lý do; tổng phải khớp và không còn giữ chỗ. Ví dụ **70 bao + 59 kg lẻ** luôn giữ nguyên cách ghi đó, không tự đổi thành **71 bao + 9 kg**.

## Đối soát giá vốn lô trong ảnh

Lô **SKU-1703**, sản phẩm **DAUTRAU-NPK-202015**, có 1.000 kg và giá trị tồn 310 đ. Phiếu **GR-20261203-0002** ghi 20 bao × 15,50 đ/bao, nên bình quân là **0,31 đ/kg**, tương ứng **15,50 đ/bao 50 kg**. Hiển thị trước đây **16 đ/bao** là làm tròn số tiền đơn vị. Giao diện mới giữ phần thập phân; không tự sửa giá nhập lịch sử. Mức **625.000 đ/bao / 12.500 đ/kg** phía trên là ví dụ cho phiếu nhập mới, không phải giá trị thay thế của lô cũ.
