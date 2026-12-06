# Return compensation policy implementation

User decision: compensate resellable goods and goods whose fault is accepted by the store. Do not compensate customer-damaged, expired or unusable goods. Apply to ordinary returns and exchange credit; keep the one-successful-exchange rule.

Approach: add STORE_FAULT to the existing varchar-backed inspection condition enum, requiring an employee note. RESTOCK and WRITE_OFF remain accepted dispositions; NONE after inspection means refused. Keep immutable selling-price snapshots. Recompute the line's accepted return value (zero for refused lines) and header total on inspection, then use this total in the existing debt-first settlement. Historical posted records are never recalculated.

All-refused requests become REJECTED after inspection without inventory, debt, refund or replacement postings. Mixed requests compensate accepted lines only and release refused quantities when the inspection is closed. Existing completed legacy WRITE_OFF lines remain valid historical acceptances. Migration ReturnInspectionCompensationPolicy expands the condition CHECK only; no data rewrite or new columns.

- [x] Added failing domain regressions for refused value and mixed inspection, then implemented compensation/reinspection guards.
- [x] Updated design/flow contracts, enum CHECK migration, domain, shared posting, capacity queries and tests. Added a guard for legacy RECEIVED write-offs requiring explicit reinspection before posting.
- [x] Updated Management inspection forms and farmer web/mobile result labels, retaining historical settled outcomes.
- [x] PostgreSQL local: 41 passed, 0 skipped, including legacy reinspection, all-refused exchange and original/replacement-order locks. Full .NET offline test run also performed. Management and Farmer Web TypeScript/build/lint completed (pre-existing lint warnings remain); mobile analyze clean and 163 return/exchange tests pass. Mocked Playwright return/exchange flows pass at 1440x1000 and 390x844.
- [x] Migration applied only to local test PostgreSQL; shared Supabase and deployment untouched. Existing pending requests from the older exchange policy are not retroactively cancelled.
