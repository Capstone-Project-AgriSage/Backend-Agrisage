# AgriSage — kiểm thử tinh gọn, 20/12/2026

Chỉ sửa Local. Không commit/push/deploy, không chạy migration và không ghi dữ liệu
GitHub/Dev/Supabase. Kịch bản Native ghi đúng ba đơn trên bản sao PostgreSQL Local
`lean20_native`; bản sao có sẵn đủ schema, không áp dụng migration mới.

## Trạng thái đã xác minh

| Phạm vi | Trạng thái | Bằng chứng / giới hạn |
| --- | --- | --- |
| Backend CI, `4c22993` | PASS | Windows và PostgreSQL CI thành công, run `50602999689` |
| Backend publish image, cùng SHA | PASS | Trang run `50604240302` ghi Status Success, tổng 3m37s |
| Image manifest/digest | BLOCKED | Anonymous GET trả 404 cho tag SHA/main; Docker credential helper không có pull credential. Không suy ra image không tồn tại |
| Phiên bản đang chạy trên server | BLOCKED | AWS session hết hạn; GET health timeout/URLError. Người dùng chọn tiếp tục Local, không đăng nhập lại |
| Backup và migration Dev | BLOCKED | Không có quan sát hiện hành trên đích; không dùng backup/migration Local làm bằng chứng Dev |
| Management CI, `1fd029c` | PASS | GitHub run `50603008905`; check Vercel cũng success |
| Mobile CI, `c42bc3f` | PASS | GitHub run `50603027712` |
| Farmer Web GitHub Actions | NOT RUN | Chưa có workflow trên remote tại SHA `5e027f3`; check Vercel success không thay cho test. Đã thêm workflow độc lập trên Local |
| Công cụ chọn test / đối chiếu ID | PASS | 25 test, 0,103s ở lượt cuối |
| Backend Smoke | PASS | 120 ca, không skip; lượt Release cuối 18,094s gồm incremental build/runner, thực thi assertion 371ms |
| Mobile Smoke | PASS | 45 ca thuộc 3 file, 61,703s gồm khởi động/biên dịch |
| Mobile Targeted cuối | PASS | Chọn đúng một file checkout, 26/26 ca, 9,718s; không nạp Live/visual |
| Web Smoke | PASS | 4 script pure của hai client, tổng 1,281s |
| Web Targeted công nợ/đặt hàng | PASS | 11 script Management + 4 Farmer; mỗi script chỉ chọn một lần |
| Native credit checkout | PASS | 3/3 plan, 170,505s gồm build/cài APK; assertion trên thiết bị khoảng 90s |
| Native đối soát lưu đơn | PASS | Đúng 3 đơn mới, 600.000đ/đơn, DELIVERY, ba plan khác nhau, đủ hai trường xác nhận điều khoản; chưa phải giao hàng/ghi nợ |
| Analyze hai file Dart thay đổi | PASS | `No issues found!`; không có timing wrapper nên không đưa số giây suy đoán |
| Golden | FAIL | Kế thừa 164 PASS/78 FAIL, 114 ảnh lệch; không render lại vì source/fixture ảnh vẫn khớp hash |
| Duyệt baseline | BLOCKED | Giữ nguyên hash toàn bộ 258 ảnh baseline; chưa có phê duyệt thiết kế |
| Storage thật / đánh giá AI | BLOCKED | 3 test Storage upload/delete trái phạm vi chỉ đọc; 1 test AI thiếu dataset có nhãn/provider được phép |
| Full Regression mới | NOT RUN | Tái sử dụng kết quả còn phù hợp, không chạy lại cả bộ |

GitHub API công khai chạm giới hạn 403 ở lần đọc job cuối. Trạng thái publish
được đối chiếu tiếp bằng trang HTML công khai của chính run/SHA, không gọi dispatch.
Các check Vercel thành công là kết quả tự động của lần push trước, không phải
một thao tác triển khai trong lượt này. Không suy ra môi trường đích từ tên project.

## Những thay đổi Local

- Một runner chung tại `scripts/testing/run.py`, bốn manifest do từng repo sở hữu
  và bốn tài liệu `TESTING.md`. Mặc định Targeted Regression; Smoke và Full tách rõ.
- OR-union filter Backend mỗi assembly một lần; Web tái sử dụng một Vite cho mỗi
  repo; scripts tự mở Vite có cổng riêng. Các nhóm giao nhau không chạy trùng script.
- Test-only edit chọn đúng lớp/file phù hợp; Backend production thay đổi kéo theo
  client sạch phụ thuộc hợp đồng. File shared/không nhận diện mở rộng phạm vi.
  Ảnh QA sinh ra không kích hoạt vòng lặp chạy Golden.
- Mobile offline liệt kê file thay vì nạp thêm 369 ca Live/visual rồi skip.
  Giữ nguyên hai chiều rộng, trạng thái cuộn và hai cỡ chữ lớn ở Full.
- Bỏ đúng một test checkout không có địa chỉ: mọi thiết lập/assertion của nó đã
  có trong ca trước đó, ca được giữ còn kiểm tra mở form thêm địa chỉ. Bộ Unit
  Mobile tương ứng giảm từ 1.051 xuống 1.050 ca; không tuyên bố đã chạy mới 1.050.
- Mở rộng target Native mua chịu hiện có từ một lên ba plan trong cùng APK/build,
  kiểm tra khóa nút trước hai xác nhận và nhãn lịch trả đã lưu. Đối soát DB độc lập
  xác nhận ba đơn, tổng 1.800.000đ. Không tạo ba harness sao chép nhau.
- Thêm CI Farmer Web trên Local: lint, build (đã bao gồm TypeScript), hai contract
  nhanh. Chưa push nên chưa được GitHub thực thi. Không chạy TypeScript hai lần.
- Công cụ `migration_inventory.py` chỉ so sánh file ID, không kết nối database.
  Source có 67 ID; Local clone khớp đủ 67, Dev chưa có export nên BLOCKED. Có test
  riêng cho migration mới nhưng timestamp cũ bị che bởi `MAX(MigrationId)`.

## Review Golden và trùng lặp

Đã xem đủ 19 contact sheet/114 cặp Before/After và đối chiếu SHA256 ảnh master,
ảnh actual hiện tại, cùng 258 baseline. Cả 78 test lỗi đều có pixel mismatch cụ thể;
không có primary exception khác trong bằng chứng hiện hành. Phân nhóm 114 ảnh:

| Nhóm từ review | Số ảnh | Kết luận |
| --- | ---: | --- |
| Thay đổi chủ đích | 36 | Chọn dòng giỏ, lịch trả/dư nợ, ảnh bắt buộc và cách lấy hàng; chờ duyệt thiết kế |
| Chuẩn cũ | 64 | Chủ yếu khoảng cách đơn vị tiền; còn gồm các fixture đã chỉnh số tiền/ngày/quy cách; chờ duyệt baseline |
| Lỗi đã sửa trước lượt này | 8 | Tổng nợ, banner hạn mức, khóa trả khi preview lỗi, nội dung trợ giúp; vẫn lệch baseline cũ |
| Dữ liệu test | 6 | Ảnh QA, nội dung/điểm cuộn của luồng đổi/trả; không dùng như bằng chứng dịch vụ thật |

Không xác nhận thêm lỗi UI chưa xử lý từ bộ ảnh được review. Đây là giới hạn của
bộ ảnh, không phải chứng nhận mọi màn hình đều đúng. Không xóa Golden nào: hai
viewport và các trạng thái/cuộn khác nhau không phải ca dư thừa. 549 file test/
helper đã được kiểm kê hash, không có file giống byte; chỉ loại một ca trùng
ngữ nghĩa đã chứng minh. Không coi test khác tầng/client là trùng chỉ vì cùng
nghiệp vụ. Danh sách đủ 78 test và tên 114 ảnh nằm trong `golden-review.json`.

## Số lượng và thời gian trước/sau

Các hàng dưới **khác phạm vi**, minh họa chi phí khi chọn test liên quan thay vì
chạy toàn bộ; không phải benchmark tăng tốc cùng một bộ assertion.

| Phạm vi | Trước: lượt Full đã lưu | Sau: lượt chọn lọc đã đo |
| --- | --- | --- |
| Hai Web | 88 script; dải timestamp của log dài ít nhất 855,6s (~14m16s), không có đồng hồ tổng chính xác | 15 script Targeted; tổng thời gian hai runner 182,812s (~3m03s); Management 148,281s, Farmer 34,531s. Hai runner được khởi chạy song song |
| Mobile Unit/widget | 1.051 ca, 78,570s | Targeted checkout 26 ca, 9,718s. Smoke 45 ca trước đó mất 61,703s khi còn chi phí khởi động/biên dịch; không suy ra tăng tốc cùng bộ từ các lượt này |
| Backend | Unit 1.432 ca ~3s; Integration 2.090 PASS +4 BLOCKED, 823,662s | Smoke 120 ca: 18,094s gồm runner/build; assertion 0,371s. Integration không chạy lại |
| Native online | Một plan; không có timing tổng tương đương | Ba plan trong một build, 170,505s; đây là tăng độ phủ, không phải tuyên bố giảm runtime |
| Chọn phạm vi | Thường chạy cả bộ | Plan mặc định hiện tại 0,328s; chọn một file checkout + báo Native cần harness, không chọn lại Golden/88 Web |

Lượt Native đầu bị lỗi đóng gói asset trong build Local, chưa chạy assertion.
Giữ riêng log/exit thất bại, chuyển thư mục output sinh ra sang archive có thể
khôi phục rồi chạy lại đúng một target. Lượt trọn vẹn mới PASS 3/3; không ghép
những đoạn retry thành một lượt Full. Không sửa code nghiệp vụ để ép test qua.

## Bằng chứng kế thừa và phần còn thiếu

Đã đối chiếu 206 hash và toàn bộ source delta của các commit vừa push với mốc
`local-accept20-security/final-source.json`. Không có source delta ứng dụng nào
nằm ngoài anchor. Sau thay đổi lần này, chỉ hai file test Mobile trong anchor
đổi byte; cả hai có kiểm tra mới. 204 file còn lại khớp. Toolchain follow-up
`global.json`/Dockerfile có build/unit riêng từ lượt trước. Các test/tool/config
mới của lượt này được kiểm tra riêng, không gán vào kết quả cũ.

Do đó giữ bằng chứng trước cho Backend 1.432 Unit/2.090 Integration, 88 script
Web, Live 127, các chặng Native không thay đổi và Golden 164/78 trong đúng phạm
vi Local đã ghi. Không gán những kết quả đó thành quan sát Dev hiện tại.

NOT RUN: chuỗi UI chuyên biệt Native hóa đơn, quá hạn/ngoại lệ, giãn trả góp,
miễn lãi dương, đổi hàng tại cửa hàng/tại nhà và vòng đời đổi tại nhà xuyên
client chưa được bổ sung trọn vẹn ở lượt này. Hai loại checkout Native còn thiếu
trước đây đã được bổ sung và PASS; không ký thay các chuỗi khác bằng Unit/API.
Các giới hạn khác trong ma trận nghiệm thu trước vẫn còn hiệu lực.

BLOCKED tiếp: cần quan sát chỉ đọc từ server/database để chốt phiên bản chạy,
backup hiện hành/khả năng phục hồi, đầy đủ migration ID và digest. Không có
phê duyệt baseline; không có dữ liệu AI/provider phù hợp; không thực hiện ghi
Supabase để vượt qua các blocker.

Bằng chứng máy đọc tại `D:/Capstone/.runlogs/lean20`: `remote.json`,
`publish-status.json`, `registry-access.json`, `reuse-final.json`,
`golden-review.json`, `suite-inventory.json`, `native-plans-result.json`,
`native-reconciliation.json`, `local-migration-comparison.json`,
`dev-migration-comparison.json`, `selector-checks.log` và `*/results.json`. Hướng dẫn dùng runner:
[TESTING.md](../../TESTING.md).
