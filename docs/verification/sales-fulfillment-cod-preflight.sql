-- Read-only preflight before SalesFulfillmentCod. Run against a restored production backup first.
-- The migration never backfills stock issues for historical notes.
SELECT settlement_type, status, count(*) FROM orders GROUP BY settlement_type, status ORDER BY 1, 2;

-- Must return zero rows before adding the per-attempt debt idempotency index.
SELECT delivery_attempt_id, count(*)
FROM debt_entries
WHERE delivery_attempt_id IS NOT NULL
GROUP BY delivery_attempt_id HAVING count(*) > 1;

-- Historical dispatched notes keep completion-time posting until they finish.
SELECT status, count(*) FROM deliveries WHERE dispatched_at IS NOT NULL GROUP BY status;

-- Baseline of physical stock, customer debt and held credit, to compare after the schema migration.
SELECT sum(quantity_on_hand) AS on_hand, sum(quantity_reserved) AS reserved FROM inventory_lot_balances WHERE deleted_at IS NULL;
SELECT sum(current_balance) AS customer_debt FROM debt_accounts WHERE deleted_at IS NULL;
SELECT sum(amount_reserved - amount_consumed - amount_released) AS held_credit
FROM credit_reservations WHERE deleted_at IS NULL;

-- Check baseline migration state; no schema writes in this file.
SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 5;
