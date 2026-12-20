# Currency audit and Local-only repair

`audit.sql` scans all numeric columns and reconciles orders, receipts, returns, payments, debt and inventory in a READ ONLY transaction. Temporary tables only hold the report. It emits raw decimal values, numeric-column digests and row counts; no permanent row is changed.

Run from PowerShell using a verified Local Docker container:

```powershell
Get-Content scripts/currency/audit.sql -Raw | docker exec -i agrisage-currency-audit-db psql -X -qAt -v ON_ERROR_STOP=1 -U postgres -d currency_current_local
```

`AuditRunner` requires `CURRENCY_LOCAL_CONNECTION_STRING` with a literal loopback host and an explicit database name. It never loads Development settings or User Secrets and rejects remote hosts before opening a connection. It only executes the checked-in read-only audit. Optional `--backup` uses read-only pg_dump and a unique UTC timestamp/GUID archive name, preserving previous backups. Quiesce writers while pairing a report with its backup; compare digests before resuming writes. Reports/dumps can contain confidential business data; keep them outside Git.

```powershell
dotnet run --project scripts/currency/AuditRunner -- D:/Capstone/Backend-Agrisage D:/Capstone/output/currency-audit-20261214/local-readonly.json
```

The `WholeDongWriteSafety` EF migration preserves numeric(18,2) and numeric(20,6), adds write guards, and never rounds history. Generate and review Up/Down scripts before deployment. Historical unchanged fractions remain auditable; they are not automatically declared corrupt.

`verify-write-policy.sql` checks fractional INSERT/UPDATE rejection, whole-dong acceptance, unchanged legacy metadata and preserved six-decimal cost, then rolls back.

`repair-local-cod.sql` targets only the user-confirmed DL-20261210-0025 cash receipt. It verifies the exact original identities/amounts, holds row locks, corrects payment/allocation/consumption/COD and completed order state, and appends four before/after audit records. Replay verifies all four already-corrected records and the audit journal, then exits successfully without writing. Divergent state is rejected. `rollback-local-cod.sql` restores the recorded originals, advances the order concurrency version and appends rollback history. Repair refuses any database except `currency_current_local`; rollback additionally permits the isolated `currency_cod_rollback_rehearsal` database. Both and default to ROLLBACK; `psql -v apply=true` explicitly commits.

Validated sequence: pg_dump backup → restore into isolated Local → audit/digests → migration dry-run → apply → migration rollback/reapply → COD dry-run → explicit COD apply → rollback rehearsal → reconciliation, verified no-op replay, committed rollback on an isolated clone, verified no-op rollback replay and drift rejection.

No Dev/Supabase cleanup or migration is authorized by these scripts. A separate approved remote rollout must validate fresh preconditions and retain the full backup/journal. Never remove the Local guard and run blindly on a shared database.


`compare_reports.py before.json after.json` checks numeric schema, recorded row counts and per-table numeric hashes. It rejects every unexpected change. For the explicit COD correction, pass `--allow-table payments --allow-table payment_allocations --allow-table cod_collections`. Review the four before/after audit entries as well; numeric hashes do not prove non-numeric history unchanged.

Currency Android E2E (isolated QA emulator + loopback API, no real payments/storage/SMS):

```powershell
flutter drive --no-pub --driver=test_driver/integration_test.dart --target=integration_test/app_flow_test.dart -d emulator-5562 --dart-define=API_BASE_URL=http://10.0.2.2:55229 --dart-define=E2E_SCREENSHOTS=false --dart-define=E2E_CURRENCY_ONLY=true
```

This explicitly selects registration/cart/checkout/simulated payment/order cancellation. Profile/AI checks are skipped in this run, not silently reported as passing. The full application flow remains available without E2E_CURRENCY_ONLY.

`reconcile-reports.sql` independently aggregates source postings and document totals for the 2026 Vietnam calendar year. Compare its output with real API `/api/reports/sales` for DAY/PRODUCT/STAFF/CUSTOMER_GROUP and `/api/reports/payments`. These checks validate current reporting policy; they do not prove a scanned supplier invoice or physical cash matches a historical entry.

`build-manual-review.py <audit.json> <legacy-receipts.json> <output-directory>` exports exact legacy document identities/values and all numeric field policies. It has no database access and never infers an integer replacement for an unverified historical price. Keep generated customer evidence outside Git.

The return-cost regression sells 18 base units with exact source cost 100 VND, then accepts six separate whole-selling-unit returns of three units. The six RETURN_IN postings and return cost snapshots must restore exactly 100.000000 VND. A historical cost inconsistency is blocked rather than absorbed into a later return.

`legacy-exceptions.sql` exports accepted/rejected quantities, original unit/line costs and upload identities without changing history. `audit-snapshots.py <output.json>` checks issued invoice totals/conversions, transaction-like JSON money and preservation of original JSON/PDF against the explicit pre-run Local restore.

`verify-original-rows.py <qa-documents.json> <output.json>` compares every original numeric row with `currency_before_evidence_20261214`. After the known QA sales are compensated through business returns/refunds, every original numeric row must be identical. Appended order/payment/return/refund/stock rows must trace to the explicit QA order identities. A coarse whole-table digest comparison correctly flags appended QA history; do not waive whole financial tables to make it pass.

Final Local evidence and acceptance limits: `docs/audits/currency-local-followup-20261214.md`. No historical fractional purchase quote or ambiguous cost chronology is normalized automatically. Existing issued PDFs and audit-log JSON remain evidence.

The 2026-12-15 continuation is recorded in `docs/audits/currency-local-completion-20261215.md`.
`ExactClientMoneyWriteSafety` limits new/changed transaction values to the shared exact JSON/client integer range
±9,007,199,254,740,991, preserves unchanged legacy values, and leaves six-decimal costing intact. Read-only invoice
filters still cover the historical DB range. `verify-write-policy.sql` now requires this migration as well.

`review-history.py <original-manual-review.json> <output.json>` investigates every original queue entry, verifies the
dedicated Docker container's loopback port, exports complete related lot ledgers and checks each chronological
snapshot with exact decimals. It verifies supplied original upload hashes and receipt-line rounding residuals,
but never infers a replacement price or applies a replay. A chronology mismatch does not prove the physical
posting order. `digest-public-rows.sql` complements the numeric audit with complete-row hashes for all public
tables; pair the before/after reports with a quiesced-writer backup and account explicitly for migration history.

For an API/test process that must remain Local-only, explicitly set `Redis__Enabled=false` and
`Redis__RequireLoopback=true`. `Redis:ConnectionString` is not a supported disable setting: the real configuration
uses `Redis:Url` with `REDIS_URL` fallback, including User Secrets. Validate the effective options before using a
helper. Catalog cache data keys now include PostgreSQL server/database/schema/role identity; password rotation
does not change the data identity. The 2026-12-15 report records an inherited remote-cache incident and separates
the affected runs from subsequent guarded Local reruns. No remote cache cleanup is authorized by these tools.
