# Single exchange implementation plan

Goal: after one successful exchange, block returns and exchanges on both the original and replacement orders, for Farmers and staff.

Architecture: reuse AfterSalesLock and the existing replacement-order relationship. Keep the current refund policy pending the user's separate decision. No schema change.

- [x] Add regression coverage for original and replacement eligibility after completion, including direct create attempts.
- [x] Docker was subsequently started; the database regression now passes on isolated local PostgreSQL, including direct create attempts against the replacement. The user-facing reason regression failed before implementation as expected.
- [x] Include incoming completed exchanges in AfterSalesLock and replace messages that invite a second exchange.
- [x] Update the return/exchange contracts to match the user's one-exchange rule.
- [x] Run offline tests: unit 1182 passed; integration 1301 passed, 570 skipped. Existing EF1002/EF1003 and xUnit2031 warnings in unrelated tests remain. No deployment or shared migrations.
