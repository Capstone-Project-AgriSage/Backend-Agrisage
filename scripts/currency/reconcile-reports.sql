-- Local reconciliation of immutable source documents against the current reporting policy.
-- Scope: Vietnam calendar year 2026. Read only; no inference of undocumented historical prices.
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
DO $$ BEGIN IF current_database() NOT IN ('currency_current_local','currency_client_e2e_20261214','currency_before_evidence_20261214','currency_completion_e2e_20261215') THEN RAISE EXCEPTION 'Explicit Local currency copy required'; END IF; END $$;
WITH scope AS (SELECT id FROM stores WHERE deleted_at IS NULL AND status='ACTIVE' ORDER BY created_at LIMIT 1),
prices AS (SELECT order_id,store_product_id,sum(line_total_amount) AS value,sum(base_quantity) AS quantity FROM order_items WHERE deleted_at IS NULL GROUP BY order_id,store_product_id),
recognized AS (
 SELECT m.id AS posting_id,m.order_id,m.posted_at AS at,i.inventory_lot_id,-i.quantity_delta_base AS quantity,i.total_cost_snapshot AS cost
 FROM stock_movements m JOIN stock_movement_items i ON i.stock_movement_id=m.id AND i.deleted_at IS NULL
 WHERE m.store_id=(SELECT id FROM scope) AND m.deleted_at IS NULL AND m.movement_type='SALE' AND m.status='POSTED' AND m.order_id IS NOT NULL
 AND NOT EXISTS(SELECT 1 FROM deliveries d WHERE d.issue_stock_movement_id=m.id AND d.deleted_at IS NULL)
 UNION ALL
 SELECT a.id,d.order_id,a.completed_at,l.inventory_lot_id,i.delivered_base_quantity,
 i.delivered_base_quantity*(SELECT sum(s.total_cost_snapshot)/nullif(sum(-s.quantity_delta_base),0) FROM stock_movement_items s WHERE s.stock_movement_id=d.issue_stock_movement_id AND s.inventory_lot_id=l.inventory_lot_id AND s.deleted_at IS NULL)
 FROM deliveries d JOIN delivery_attempts a ON a.delivery_id=d.id AND a.deleted_at IS NULL
 JOIN delivery_attempt_items i ON i.delivery_attempt_id=a.id AND i.deleted_at IS NULL
 JOIN delivery_item_lot_allocations l ON l.id=i.delivery_item_lot_allocation_id AND l.deleted_at IS NULL
 WHERE d.store_id=(SELECT id FROM scope) AND d.deleted_at IS NULL AND d.issue_stock_movement_id IS NOT NULL AND a.completed_at IS NOT NULL
 AND a.status IN ('SUCCESS','PARTIAL_SUCCESS') AND i.delivered_base_quantity>0
), grouped AS (
 SELECT r.posting_id,r.order_id,l.store_product_id,sum(r.quantity) AS quantity,sum(r.cost) AS cost
 FROM recognized r JOIN inventory_lots l ON l.id=r.inventory_lot_id AND l.deleted_at IS NULL
 WHERE r.at>='2026-01-01 00:00:00+07' AND r.at<'2027-01-01 00:00:00+07'
 GROUP BY r.posting_id,r.order_id,l.store_product_id
), sales AS (
 SELECT g.order_id,round(g.quantity*p.value/nullif(p.quantity,0),0) AS value,round(g.cost,0) AS cost FROM grouped g
 JOIN prices p ON p.order_id=g.order_id AND p.store_product_id=g.store_product_id
), returned AS (
 SELECT coalesce(sum(i.return_value),0) AS value FROM sales_returns r JOIN sales_return_items i ON i.sales_return_id=r.id AND i.deleted_at IS NULL
 WHERE r.store_id=(SELECT id FROM scope) AND r.deleted_at IS NULL AND r.status='COMPLETED' AND r.completed_at>='2026-01-01 00:00:00+07' AND r.completed_at<'2027-01-01 00:00:00+07'
), receipts AS (
 SELECT coalesce(sum(p.amount),0) AS amount FROM payments p WHERE p.store_id=(SELECT id FROM scope) AND p.deleted_at IS NULL
 AND p.payment_method<>'EXCHANGE_CREDIT' AND p.status IN ('PAID','PARTIALLY_REFUNDED','REFUNDED') AND p.confirmed_at>='2026-01-01 00:00:00+07' AND p.confirmed_at<'2027-01-01 00:00:00+07'
), refunds_total AS (
 SELECT coalesce(sum(r.amount),0) AS amount FROM refunds r WHERE r.store_id=(SELECT id FROM scope) AND r.deleted_at IS NULL
 AND r.refund_method<>'EXCHANGE_CREDIT' AND r.status='COMPLETED' AND r.completed_at>='2026-01-01 00:00:00+07' AND r.completed_at<'2027-01-01 00:00:00+07'
)
SELECT jsonb_pretty(jsonb_build_object('database',current_database(),'store_id',(SELECT id FROM scope),'from_date','2026-01-01','to_date','2026-12-31',
 'sales',jsonb_build_object('orderCount',count(DISTINCT order_id),'fulfilledValue',coalesce(sum(value),0),'costOfGoods',coalesce(sum(cost),0),
 'grossProfit',coalesce(sum(value-cost),0),'returnValue',(SELECT value FROM returned),'netSales',coalesce(sum(value),0)-(SELECT value FROM returned)),
 'cash',jsonb_build_object('receivedAmount',(SELECT amount FROM receipts),'refundedAmount',(SELECT amount FROM refunds_total),'netReceivedAmount',(SELECT amount FROM receipts)-(SELECT amount FROM refunds_total)),
 'inventory_value_raw',(SELECT coalesce(sum(b.total_cost_value),0) FROM inventory_lot_balances b JOIN inventory_lots l ON l.id=b.inventory_lot_id JOIN store_products p ON p.id=l.store_product_id WHERE p.store_id=(SELECT id FROM scope) AND b.deleted_at IS NULL AND l.deleted_at IS NULL AND p.deleted_at IS NULL),
 'debt_balance',(SELECT coalesce(sum(current_balance),0) FROM debt_accounts WHERE store_id=(SELECT id FROM scope) AND deleted_at IS NULL))) FROM sales;
ROLLBACK;
