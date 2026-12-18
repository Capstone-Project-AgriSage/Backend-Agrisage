# Return pickup and original-payment refunds

Approved requirements: customer-created returns use STAFF_PICKUP only; staff may record a counter return against its original order. Delivery staff must see assigned return/exchange pickups, contact/address, original order, goods, appointment and notes, and record pickup proof or a failure reason. Inspection distinguishes an expired condition from responsibility: store fault must be explicitly confirmed with a note. Accepted value reduces the original debt first; only the paid remainder is refunded. Cash is returned as cash; payOS/bank payments use manual bank transfer with reference and uploaded proof. No customer wallet or historical financial rewrites.

Approach: reuse pickup attempts, debt posting, STORE_FAULT and existing proof uploads. Add a delivery work page and an original-payment refund read model instead of a new logistics system, wallet or schema migration. Preserve old recorded collections; disallow a customer-created pickup being switched to drop-off. Exchange pickup continues using the same staff work list.

## Implementation plan

Execute inline using the existing ASP.NET Core, React and Flutter patterns.

- [x] Add failing backend tests for customer-only pickup, original-payment refund method/proof/capacity, and confirmed expiry responsibility.
- [x] Restrict customer create/collection changes without changing staff counter returns or historical records.
- [x] Expose refundable original order payments (including allocated debt repayments), enforce method/capacity and bank transfer proof on return refunds. Existing debt-first settlement remains authoritative.
- [x] Add explicit expiry responsibility to inspection without adding enum/schema values; store-fault expiry maps to STORE_FAULT with an inspection note.
- [x] Add Management pickup API client, permission route, sidebar, paged list/detail, proof upload and failure action; add a dashboard shortcut/count. No financial data exposed to delivery staff.
- [x] Update Management refund dialogs to select a genuine original payment and derive method; block bank completion without proof/reference. Hide drop-off switch for customer requests.
- [x] Update Farmer Web and Mobile to pickup-only creation with mandatory address; retain historical detail rendering.
- [x] Run targeted PostgreSQL/HTTP tests, web type/build/lint and browser interaction checks, Flutter analyze/tests. Review changes before publishing.

Review focus: mixed payment sources and debt allocations; concurrent refund capacity; retrying failed pickups; legacy counter returns; no duplicate financial postings; expiry reason is not automatic acceptance.


Validation (2026-12-08): 1,248 unit tests passed; PostgreSQL/HTTP integration run 1,920 passed and 27 skipped. The initial solution run had a compilation error in a newly added validator test; explicit DTO constructors fixed it and the full unit suite was rerun successfully. Flutter full suite: 931 passed, 369 skipped; analyze passed; test APK release build succeeded using production API configuration (debug signing, not a Play release). Management and Farmer Web type/build checks passed; lint has existing warnings. Browser checks cover driver pickup/proof/failure, original-payment refund evidence, expiry responsibility and 13 Farmer return cases. Review found no important/critical issues; the note-length boundary and legacy counter-switch visibility were corrected. No production migration, push or deployment performed for this change.

Final rebuild and targeted PostgreSQL/HTTP verification: 31 passed, zero skipped or failed. Local Vite test server and the dedicated test PostgreSQL container were stopped afterward.
