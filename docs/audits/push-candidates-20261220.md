# File đề xuất push — chưa stage/commit/push

Danh sách Local ngày 20/12/2026. Chỉ liệt kê, không thực thi Git write.
Ảnh QA đã sửa giữ nguyên trên đĩa; không dùng `git add .` hoặc `git add -A`.

## Backend-Agrisage

Đề xuất: 9 file; loại trừ: 0 file QA.

- `TESTING.md`
- `docs/audits/lean-followup-20261220.md`
- `docs/audits/lean-testing-20261220.md`
- `docs/audits/local-acceptance-close-20261220.md`
- `docs/audits/push-candidates-20261220.md`
- `scripts/testing/migration_inventory.py`
- `scripts/testing/run.py`
- `scripts/testing/test_selection.py`
- `testing/plan.json`

## Management-Webs

Đề xuất: 2 file; loại trừ: 21 file QA.

- `TESTING.md`
- `testing/plan.json`

Loại trừ 21 PNG đã tracked dưới `artifacts/`; không reset chúng.

## Farmer-Web

Đề xuất: 8 file; loại trừ: 2 file QA.

- `.github/workflows/ci.yml`
- `.gitignore`
- `TESTING.md`
- `package-lock.json`
- `package.json`
- `testing/ci.mjs`
- `testing/ci.test.mjs`
- `testing/plan.json`

Loại trừ `artifacts/content/article-desktop.png` và `artifacts/content/contact-history-mobile.png`.

## Farmer-Mobile

Đề xuất: 9 file; loại trừ: 456 file QA.

- `TESTING.md`
- `integration_test/local_debt_lifecycle_test.dart`
- `integration_test/local_debt_ui_test.dart`
- `integration_test/local_exchange_test.dart`
- `integration_test/local_online_credit_test.dart`
- `test/features/orders/checkout_screen_test.dart`
- `testing/GOLDEN_APPROVALS.md`
- `testing/golden-approvals.json`
- `testing/plan.json`

Loại trừ 456 file `test/visual/failures/*`. Giữ nguyên 258 baseline trong `test/visual/shots/` (đang được ignore), không force-add.

## Không đưa lên Git

- `.runlogs/`, log, ảnh nghiệm thu, APK, build/dist, AVD/DB Local, file cấu hình môi trường hoặc thông tin đăng nhập.
- 57 trạng thái Golden chưa duyệt: chỉ metadata danh sách chờ duyệt, không cập nhật baseline.
- Link ảnh trong hồ sơ Golden là bằng chứng Local; chúng chưa trở thành artifact chia sẻ khi loại ảnh khỏi Git.

Danh sách đầy đủ file bị loại và SHA-256 của mọi file ứng viên nằm tại
`D:/Capstone/.runlogs/accept-local20/review.json`. Chưa có file staged ở cả bốn repo.
