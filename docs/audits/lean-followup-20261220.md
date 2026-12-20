# AgriSage — tiếp tục kiểm thử Local, 20/12/2026

Giữ Smoke → Targeted mặc định → Full. Không chạy Full trong lượt này. Không
commit/push/deploy, không migration và không thay đổi dữ liệu từ xa. Không đổi
code nghiệp vụ. Bằng chứng mới: `D:/Capstone/.runlogs/continue-lean20`.

## Kết quả

| Phạm vi | Trạng thái | Kết quả thực tế |
|---|---|---|
| Chọn phạm vi bốn repo | PASS | 32 kiểm tra, 0,346s; bao gồm rename/deletion/Unicode, ảnh/font source, parity CI/Local và kiểm tra cấu hình chỉ lên lịch một lần |
| Hạ tầng CI Farmer Web | PASS | 5 kiểm tra riêng + 1 probe Vite thực chạy riêng, không thực thi lại assertion nghiệp vụ cũ |
| Cài đặt lock/lint/build Farmer Web | PASS | `npm ci --ignore-scripts`; build/typecheck 6,914s; lint cuối đạt, timing riêng trong JSON |
| Native quá hạn mới | PASS | 1 kịch bản, 83,611s gồm build/cài APK; assertion thiết bị khoảng 30s; analyze không có issue |
| Đối soát Native Local | PASS | Không đơn, thanh toán, stock movement hay debt ledger mới; dư và gốc trước/sau không đổi |
| Danh sách Golden cần duyệt | PASS về kiểm kê/hash | Đủ 114 ảnh/57 trạng thái; 258 baseline giữ nguyên |
| Assertion Golden | FAIL | Giữ kết quả 78 FAIL từ bằng chứng còn hợp lệ; không render hay chạy lại Golden |
| Duyệt thiết kế/baseline | BLOCKED | Chưa có quyết định cho từng ảnh; không tự phê duyệt hoặc cập nhật hàng loạt |
| Storage thực | BLOCKED | 3 test bắt buộc upload/delete Supabase, trái phạm vi Local-only |
| AI thực | BLOCKED | Không cấu hình dataset có nhãn để đánh giá; `AI-Service/weights` không có ba file `.pt`; không gọi provider/DB bên ngoài |
| GitHub-hosted CI mới | NOT RUN | Workflow chỉ sửa trên Local; kết quả Local không được gọi là một lượt CI Linux |
| Full Regression | NOT RUN | Tận dụng bằng chứng source/fixture/dependency còn phù hợp |

Lint vẫn có warning cũ trong source React và tooling `.claude` (ví dụ gọi
`Date.now` lúc render và set state trong effect), exit 0; không có warning ở
`testing/ci*.mjs` trong lượt cuối. Không sửa source nghiệp vụ ngoài phạm vi này.

## Golden

[Danh sách duyệt theo từng trạng thái](../../../Farmer-Mobile/testing/GOLDEN_APPROVALS.md)
chứa ảnh trước/sau ở 320px và 390px. File JSON bên cạnh ghi đủ 114 tên baseline,
tên test, lý do, hash gốc và hash đề nghị, tất cả `PENDING_APPROVAL`/`FAIL`.

Đối chiếu lại hash của 114 cặp đã được review qua 19 sheet và toàn bộ 258 baseline.
Không có lỗi UI mới được xác nhận trong bộ ảnh này. Nhóm gốc gồm 36 ảnh thay đổi
chủ đích, 64 ảnh chuẩn cũ/định dạng tiền/fixture, 8 ảnh lỗi hoặc fixture đã sửa ở
lượt trước và 6 ảnh dữ liệu QA/điểm cuộn. Không tính những sửa cũ thành sửa mới.
Không xóa test cho viewport/trạng thái khác nhau; không dùng fixture để tuyên bố
provider/AI thực đã đạt. Nếu thiết kế nào không được duyệt, chỉ sửa và kiểm tra
lại màn đó trước khi xem xét baseline tương ứng.

## Thay đổi cấu hình

- Sửa việc bỏ qua nhầm PNG/SVG/font trong source; chỉ ảnh QA sinh ra và output
  build mới được loại khỏi phạm vi. Asset Mobile chọn visual regression.
- Git diff dùng NUL/UTF-8, giữ cả đường dẫn cũ/mới của rename và deletion;
  committed changes tính từ merge base. Đường dẫn Windows được chuẩn hóa.
- Sửa manifest/CI/test tooling tự lên lịch kiểm tra bộ chọn một lần; không kéo
  theo hàng nghìn assertion nghiệp vụ không thay đổi.
- CI Farmer Web chạy được với một checkout độc lập, dùng chung area/dependency
  manifest với runner Local. Smoke trước, sau đó các script Targeted duy nhất.
  Có lock Playwright 1.65.2, timeout/concurrency, browser loopback, report/exit
  thất bại và cleanup Vite. Không phụ thuộc một deployment Vercel.
- Không lặp TypeScript trước `npm run build` vì build đã bao gồm TypeScript.
  Đã kiểm dependency cũ: mọi version/integrity giữ nguyên; Playwright thêm mới
  bằng đúng phiên bản của harness browser đã tạo bằng chứng cũ.

## Kịch bản nghiệp vụ mới

Mở rộng target hiện có `local_debt_ui_test.dart` bằng stage `overdue`, dùng một
bản sao DB Local đã có schema. Chỉ dịch các ngày của đúng khoản nợ QA 600.000đ
lùi 180 ngày để kích hoạt quá hạn, giữ nguyên khoảng cách ngày, số tiền, sổ, tồn
và chính sách; không chạy job lãi hay migration. Màn công nợ hiển thị đúng quá
hạn, checkout chặn CREDIT/không mở plan picker, vẫn cho FULL_PAYMENT sau khi đồng
ý, và lối trả nợ mở đúng màn. Không bấm tạo đơn hay thanh toán. Đối soát SQL
Local xác nhận không có thay đổi tài chính/kho. Stage allocation mặc định không
bị thực thi lại với fixture khác.

Lượt đầu bị chặn trước assertion do C chỉ còn khoảng 1,2GB, emulator không khởi
động. Đã tạo bản sao AVD ghi được trên D, không sửa/xóa AVD gốc. Lượt đầy đủ mới
PASS 1/1; giữ log bị chặn riêng. Bản sao AVD ở `.runlogs/continue-lean20/avds`
có thể tái sử dụng cho các lượt Native sau, tránh phụ thuộc dung lượng ổ C.

## Bằng chứng kế thừa và việc chưa hoàn tất

Backend và Management source ứng dụng/fixture khớp anchor cũ. Farmer Web chỉ đổi
test tooling/dependency, các dependency cũ không đổi version/integrity. Source
ứng dụng Mobile và các fixture Golden không đổi. Kết quả cũ chỉ kế thừa cho
phạm vi không bị sửa; stage Native mới có kết quả riêng. Không chạy lại 88 Web,
1.432 Unit/2.090 Integration Backend, toàn bộ Mobile hay ba Native plan đã PASS.

Còn NOT RUN: các chuỗi Native chuyên biệt giãn trả góp, miễn lãi dương, đổi tại
cửa hàng/tại nhà và luồng đổi tại nhà xuyên client chưa được bổ sung nghiệm thu
trọn vẹn. Bằng chứng Unit/API/browser fixture hiện có không thay thế các chuỗi
thiết bị đó. Không kết luận nghiệm thu toàn bộ.

Để gỡ blocker thật cần quyết định duyệt baseline theo danh sách; môi trường
Storage Local phù hợp sẵn có hoặc phạm vi cho phép kiểm nhà cung cấp riêng;
dataset có nhãn/model Local phù hợp để đánh giá AI. Không tạo mock mới để gọi
những test bị chặn là PASS.
