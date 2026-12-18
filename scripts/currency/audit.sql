-- Read-only audit, including soft-deleted financial history. Run with psql -X -v ON_ERROR_STOP=1.
CREATE TEMP TABLE currency_findings(kind text, relation text, field text, affected bigint, samples jsonb);
CREATE TEMP TABLE currency_digests(relation text, rows bigint, numeric_columns text, digest text);
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
DO $$
DECLARE t record; n bigint; digest text;
BEGIN
  FOR t IN SELECT table_name,string_agg(quote_ident(column_name),',' ORDER BY column_name) AS columns
    FROM information_schema.columns WHERE table_schema='public' AND data_type='numeric'
    GROUP BY table_name
  LOOP
    EXECUTE format('SELECT count(*),md5(coalesce(string_agg(md5(row(%s,id)::text),'''' ORDER BY id),'''')) FROM %I',t.columns,t.table_name) INTO n,digest;
    INSERT INTO currency_digests VALUES(t.table_name,n,t.columns,digest);
  END LOOP;
END $$;
DO $$
DECLARE c record; n bigint; sample jsonb;
BEGIN
  FOR c IN SELECT table_name, column_name, numeric_precision, numeric_scale
    FROM information_schema.columns WHERE table_schema='public' AND data_type='numeric'
  LOOP
    -- Six-decimal internal cost, probabilities, percentages and coordinates are valid fractions.
    IF c.numeric_scale = 2 AND c.numeric_precision IN (18,14) THEN
      EXECUTE format('SELECT count(*) FROM %I WHERE %I <> trunc(%I)', c.table_name,c.column_name,c.column_name) INTO n;
      EXECUTE format('SELECT coalesce(jsonb_agg(s),''[]'') FROM (SELECT id, %I AS value FROM %I WHERE %I <> trunc(%I) ORDER BY id LIMIT 20) s',c.column_name,c.table_name,c.column_name,c.column_name) INTO sample;
      INSERT INTO currency_findings VALUES ('fractional_transaction',c.table_name,c.column_name,n,sample);
      EXECUTE format('SELECT count(*) FROM %I WHERE abs(%I)>9007199254740991',c.table_name,c.column_name) INTO n;
      INSERT INTO currency_findings VALUES ('outside_exact_javascript_integer_range',c.table_name,c.column_name,n,'[]');
    END IF;
    EXECUTE format('SELECT count(*) FROM %I WHERE %I::text IN (''NaN'',''Infinity'',''-Infinity'')',c.table_name,c.column_name) INTO n;
    IF n > 0 THEN INSERT INTO currency_findings VALUES ('non_finite',c.table_name,c.column_name,n,'[]'); END IF;
  END LOOP;
END $$;
INSERT INTO currency_findings
SELECT 'order_line_calculation','order_items','line_total_amount',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT id,quantity,unit_price,line_total_amount,base_quantity,conversion_to_base_snapshot FROM order_items
 WHERE deleted_at IS NULL AND (line_total_amount<>quantity*unit_price OR base_quantity<>quantity*conversion_to_base_snapshot)) s;
INSERT INTO currency_findings
SELECT 'debt_entry_calculation','debt_entries','outstanding_amount',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT id,fulfillment_value,prepayment_applied_amount,original_amount,outstanding_amount FROM debt_entries
 WHERE deleted_at IS NULL AND (original_amount<>fulfillment_value-prepayment_applied_amount OR outstanding_amount<0 OR outstanding_amount>original_amount)) s;
INSERT INTO currency_findings
SELECT 'return_settlement','sales_returns','total_return_amount',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT id,total_return_amount,total_refund_amount,total_debt_adjustment FROM sales_returns
 WHERE deleted_at IS NULL AND status IN ('INSPECTED','PARTIALLY_RESOLVED','COMPLETED')
 AND total_return_amount<>total_refund_amount+total_debt_adjustment) s;
INSERT INTO currency_findings
SELECT 'return_detail','sales_returns','total_return_amount',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT r.id,r.total_return_amount,coalesce(sum(i.return_value),0) AS detail FROM sales_returns r
 LEFT JOIN sales_return_items i ON i.sales_return_id=r.id AND i.deleted_at IS NULL
 WHERE r.deleted_at IS NULL GROUP BY r.id HAVING r.total_return_amount<>coalesce(sum(i.return_value),0)) s;
INSERT INTO currency_findings
SELECT 'invalid_inventory_balance','inventory_lot_balances','total_cost_value',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT id,quantity_on_hand,quantity_reserved,total_cost_value FROM inventory_lot_balances WHERE deleted_at IS NULL
 AND (quantity_on_hand<quantity_reserved OR quantity_reserved<0 OR total_cost_value<0 OR (quantity_on_hand=0 AND total_cost_value<>0))) s;
INSERT INTO currency_findings
SELECT 'order_total','orders','total_amount',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT o.id,o.total_amount,coalesce(sum(i.line_total_amount),0) AS detail
 FROM orders o LEFT JOIN order_items i ON i.order_id=o.id AND i.deleted_at IS NULL
 WHERE o.deleted_at IS NULL GROUP BY o.id HAVING o.total_amount<>coalesce(sum(i.line_total_amount),0)
 OR o.subtotal_amount<>coalesce(sum(i.line_total_amount),0)) s;
INSERT INTO currency_findings
SELECT 'receipt_line','goods_receipt_items','line_total_amount',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT id,line_total_amount,(received_quantity-coalesce((to_jsonb(goods_receipt_items)->>'rejected_quantity')::bigint,0))*purchase_unit_cost AS expected
 FROM goods_receipt_items WHERE deleted_at IS NULL
 AND line_total_amount<>(received_quantity-coalesce((to_jsonb(goods_receipt_items)->>'rejected_quantity')::bigint,0))*purchase_unit_cost) s;
INSERT INTO currency_findings
SELECT 'receipt_total','goods_receipts','total_amount',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT r.id,r.total_amount,coalesce(sum(i.line_total_amount),0) AS detail
 FROM goods_receipts r LEFT JOIN goods_receipt_items i ON i.goods_receipt_id=r.id AND i.deleted_at IS NULL
 WHERE r.deleted_at IS NULL GROUP BY r.id HAVING r.total_amount<>coalesce(sum(i.line_total_amount),0)) s;
INSERT INTO currency_findings
SELECT 'debt_account_vs_entries','debt_accounts','current_balance',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT a.id,a.current_balance,coalesce(sum(e.outstanding_amount),0) AS entries
 FROM debt_accounts a LEFT JOIN debt_entries e ON e.debt_account_id=a.id AND e.deleted_at IS NULL
 WHERE a.deleted_at IS NULL GROUP BY a.id HAVING a.current_balance<>coalesce(sum(e.outstanding_amount),0)) s;
INSERT INTO currency_findings
SELECT 'debt_account_vs_ledger','debt_accounts','current_balance',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT a.id,a.current_balance,coalesce(sum(t.amount_delta),0) AS ledger
 FROM debt_accounts a LEFT JOIN debt_transactions t ON t.debt_account_id=a.id AND t.deleted_at IS NULL AND t.status='POSTED'
 WHERE a.deleted_at IS NULL GROUP BY a.id HAVING a.current_balance<>coalesce(sum(t.amount_delta),0)) s;
INSERT INTO currency_findings
SELECT 'payment_overallocated','payments','amount',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT p.id,p.amount,sum(a.allocated_amount) AS allocated FROM payments p JOIN payment_allocations a ON a.payment_id=p.id
 WHERE p.deleted_at IS NULL AND a.deleted_at IS NULL AND a.status='ACTIVE' GROUP BY p.id HAVING sum(a.allocated_amount)>p.amount) s;
INSERT INTO currency_findings
SELECT 'duplicate_provider_transaction','payments','provider_transaction_id',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT provider,provider_transaction_id,count(*) AS occurrences FROM payments
 WHERE provider_transaction_id IS NOT NULL AND deleted_at IS NULL GROUP BY provider,provider_transaction_id HAVING count(*)>1) s;
INSERT INTO currency_findings
SELECT 'inventory_vs_signed_ledger','inventory_lot_balances','total_cost_value',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT b.id,b.quantity_on_hand,b.total_cost_value,
   coalesce(sum(i.quantity_delta_base),0) AS ledger_quantity,
   coalesce(sum(CASE WHEN i.quantity_delta_base>0 THEN i.total_cost_snapshot ELSE -i.total_cost_snapshot END),0) AS ledger_cost
 FROM inventory_lot_balances b LEFT JOIN (stock_movement_items i JOIN stock_movements m ON m.id=i.stock_movement_id
   AND m.deleted_at IS NULL AND m.status IN ('POSTED','REVERSED')) ON i.inventory_lot_id=b.inventory_lot_id AND i.deleted_at IS NULL
 WHERE b.deleted_at IS NULL GROUP BY b.id
 HAVING b.quantity_on_hand<>coalesce(sum(i.quantity_delta_base),0) OR b.total_cost_value<>
   coalesce(sum(CASE WHEN i.quantity_delta_base>0 THEN i.total_cost_snapshot ELSE -i.total_cost_snapshot END),0)) s;
INSERT INTO currency_findings
SELECT 'inventory_vs_last_snapshot','inventory_lot_balances','total_cost_value',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT b.id,b.total_cost_value,b.quantity_on_hand,i.total_cost_value_after,i.quantity_on_hand_after
 FROM inventory_lot_balances b JOIN LATERAL (
   SELECT i.total_cost_value_after,i.quantity_on_hand_after FROM stock_movement_items i JOIN stock_movements m ON m.id=i.stock_movement_id
   WHERE i.inventory_lot_id=b.inventory_lot_id AND i.deleted_at IS NULL AND m.deleted_at IS NULL AND m.status='POSTED'
   ORDER BY m.posted_at DESC,i.created_at DESC,i.id DESC LIMIT 1) i ON true
 WHERE b.deleted_at IS NULL AND (b.total_cost_value<>i.total_cost_value_after OR b.quantity_on_hand<>i.quantity_on_hand_after)) s;
-- Independent document/ledger reconciliations. Findings are evidence for review, never an UPDATE instruction.
INSERT INTO currency_findings
SELECT 'order_header_vs_details','orders','total_amount',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT o.id,o.order_number,o.subtotal_amount,o.total_amount,coalesce(sum(i.line_total_amount),0) AS detail_total
 FROM orders o LEFT JOIN order_items i ON i.order_id=o.id AND i.deleted_at IS NULL
 WHERE o.deleted_at IS NULL GROUP BY o.id
 HAVING o.subtotal_amount<>coalesce(sum(i.line_total_amount),0) OR o.total_amount<>o.subtotal_amount) s;
INSERT INTO currency_findings
SELECT 'allocation_consumption_bounds','payment_allocations','prepayment_consumed_amount',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT id,payment_id,allocated_amount,prepayment_consumed_amount,status FROM payment_allocations
 WHERE deleted_at IS NULL AND (allocated_amount<0 OR prepayment_consumed_amount<0 OR prepayment_consumed_amount>allocated_amount)) s;
INSERT INTO currency_findings
SELECT 'cod_vs_payment','cod_collections','amount',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT c.id,c.payment_id,c.amount,c.remitted_amount,p.amount AS payment_amount,p.status
 FROM cod_collections c LEFT JOIN payments p ON p.id=c.payment_id
 WHERE c.deleted_at IS NULL AND (p.id IS NULL OR p.deleted_at IS NOT NULL OR c.amount<>p.amount
   OR c.amount<0 OR c.remitted_amount<0 OR c.remitted_amount>c.amount)) s;
INSERT INTO currency_findings
SELECT 'refund_exceeds_receipt','payments','amount',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT p.id,p.amount,sum(r.amount) AS completed_refunds FROM payments p JOIN refunds r ON r.original_payment_id=p.id
 WHERE p.deleted_at IS NULL AND r.deleted_at IS NULL AND r.status='COMPLETED' GROUP BY p.id HAVING sum(r.amount)>p.amount) s;
INSERT INTO currency_findings
SELECT 'refund_reference_reuse_review','refunds','external_reference',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT refund_method,external_reference,count(*) AS occurrences,array_agg(id ORDER BY id) AS ids,array_agg(original_payment_id ORDER BY id) AS original_payment_ids FROM refunds
 WHERE deleted_at IS NULL AND status='COMPLETED' AND nullif(trim(external_reference),'') IS NOT NULL
 GROUP BY refund_method,external_reference HAVING count(*)>1) s;
INSERT INTO currency_findings
SELECT 'multiple_posted_reversals','stock_movements','reversal_of_movement_id',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT reversal_of_movement_id,count(*) AS occurrences,array_agg(id ORDER BY id) AS ids FROM stock_movements
 WHERE deleted_at IS NULL AND status='POSTED' AND reversal_of_movement_id IS NOT NULL
 GROUP BY reversal_of_movement_id HAVING count(*)>1) s;
INSERT INTO currency_findings
SELECT 'reversal_quantity_cost','stock_movements','reversal_of_movement_id',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT r.id,r.reversal_of_movement_id,i.inventory_lot_id,sum(i.quantity_delta_base) AS quantity_delta,
 sum(CASE WHEN i.quantity_delta_base>0 THEN i.total_cost_snapshot ELSE -i.total_cost_snapshot END) AS cost_delta
 FROM stock_movements r JOIN stock_movement_items i ON i.stock_movement_id IN (r.id,r.reversal_of_movement_id) AND i.deleted_at IS NULL
 WHERE r.deleted_at IS NULL AND r.status='POSTED' AND r.reversal_of_movement_id IS NOT NULL
 GROUP BY r.id,i.inventory_lot_id HAVING sum(i.quantity_delta_base)<>0
 OR sum(CASE WHEN i.quantity_delta_base>0 THEN i.total_cost_snapshot ELSE -i.total_cost_snapshot END)<>0) s;
INSERT INTO currency_findings
SELECT 'receipt_vs_original_stock_cost','goods_receipts','total_amount',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT g.id,g.receipt_number,g.status,g.total_amount,coalesce(sum(i.total_cost_snapshot),0) AS posted_cost
 FROM goods_receipts g LEFT JOIN stock_movements m ON m.goods_receipt_id=g.id AND m.deleted_at IS NULL
 AND m.status IN ('POSTED','REVERSED') AND m.movement_type='STOCK_IN' AND m.reversal_of_movement_id IS NULL
 LEFT JOIN stock_movement_items i ON i.stock_movement_id=m.id AND i.deleted_at IS NULL
 WHERE g.deleted_at IS NULL AND g.status IN ('CONFIRMED','REVERSED') GROUP BY g.id
 HAVING g.total_amount<>coalesce(sum(i.total_cost_snapshot),0)) s;
INSERT INTO currency_findings
SELECT 'return_quantity_exceeds_order','sales_return_items','returned_base_quantity',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT o.id,o.fulfilled_base_quantity,sum(i.returned_base_quantity) AS returned FROM order_items o
 JOIN sales_return_items i ON i.order_item_id=o.id AND i.deleted_at IS NULL
 JOIN sales_returns r ON r.id=i.sales_return_id AND r.deleted_at IS NULL AND r.status IN ('INSPECTED','PARTIALLY_RESOLVED','COMPLETED')
 WHERE o.deleted_at IS NULL AND i.inventory_disposition IN ('RESTOCK','WRITE_OFF') GROUP BY o.id
 HAVING sum(i.returned_base_quantity)>o.fulfilled_base_quantity) s;
INSERT INTO currency_findings
SELECT 'return_cost_vs_original_snapshot','sales_return_items','return_inventory_cost_value',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT m.id AS original_stock_movement_item_id,array_agg(i.id ORDER BY i.id) AS return_item_ids,
 sum(i.returned_base_quantity) AS returned_base_quantity,sum(i.return_inventory_cost_value) AS allocated_cost,
 round(sum(i.returned_base_quantity)*m.total_cost_snapshot/(-m.quantity_delta_base),6) AS proportional_original_cost
 FROM sales_return_items i JOIN stock_movement_items m ON m.id=i.original_stock_movement_item_id
 JOIN sales_returns r ON r.id=i.sales_return_id
 WHERE i.deleted_at IS NULL AND r.deleted_at IS NULL AND r.status IN ('INSPECTED','PARTIALLY_RESOLVED','COMPLETED')
 AND i.inventory_disposition IN ('RESTOCK','WRITE_OFF') AND m.quantity_delta_base<0
 GROUP BY m.id HAVING sum(i.return_inventory_cost_value)<>round(sum(i.returned_base_quantity)*m.total_cost_snapshot/(-m.quantity_delta_base),6)) s;
INSERT INTO currency_findings
SELECT 'multi_price_partial_recognition_review','order_items','line_total_amount',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT order_id,store_product_id,array_agg(id ORDER BY id) AS order_item_ids,
 round(sum(fulfilled_base_quantity)*sum(line_total_amount)/nullif(sum(base_quantity),0),0) AS weighted_policy_value,
 sum(round(fulfilled_base_quantity*line_total_amount/nullif(base_quantity,0),0)) AS item_attributable_value
 FROM order_items WHERE deleted_at IS NULL GROUP BY order_id,store_product_id
 HAVING count(DISTINCT unit_price/conversion_to_base_snapshot)>1 AND sum(fulfilled_base_quantity)>0
 AND sum(fulfilled_base_quantity)<sum(base_quantity)
 AND round(sum(fulfilled_base_quantity)*sum(line_total_amount)/nullif(sum(base_quantity),0),0)
 <>sum(round(fulfilled_base_quantity*line_total_amount/nullif(base_quantity,0),0))) s;
INSERT INTO currency_findings
SELECT 'order_overpaid_review','orders','total_amount',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT o.id,o.order_number,o.status,o.total_amount,
 coalesce((SELECT sum(p.amount) FROM payments p WHERE p.order_id=o.id AND p.deleted_at IS NULL
 AND p.status IN ('PAID','PARTIALLY_REFUNDED','REFUNDED') AND p.payment_method<>'EXCHANGE_CREDIT'),0)
 -coalesce((SELECT sum(r.amount) FROM refunds r WHERE r.order_id=o.id AND r.deleted_at IS NULL AND r.status='COMPLETED' AND r.refund_method<>'EXCHANGE_CREDIT'),0) AS net_received
 FROM orders o WHERE o.deleted_at IS NULL
 ) s WHERE net_received>total_amount;
INSERT INTO currency_findings
SELECT 'cash_payment_similarity_review','payments','amount',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT order_id,payment_method,amount,date_trunc('second',confirmed_at) AS confirmed_second,
 array_agg(id ORDER BY id) AS payment_ids FROM payments
 WHERE deleted_at IS NULL AND order_id IS NOT NULL AND status IN ('PAID','PARTIALLY_REFUNDED','REFUNDED')
 AND payment_method='CASH' GROUP BY order_id,payment_method,amount,date_trunc('second',confirmed_at) HAVING count(*)>1) s;
INSERT INTO currency_findings
SELECT 'unexpected_currency','payments','currency',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (SELECT id,currency,amount FROM payments WHERE currency<>'VND') s;
INSERT INTO currency_findings
SELECT 'unexpected_currency','refunds','currency',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (SELECT id,currency,amount FROM refunds WHERE currency<>'VND') s;
INSERT INTO currency_findings
SELECT 'delivery_return_source_missing','delivery_item_lot_allocations','delivered_base_quantity',count(*),coalesce(jsonb_agg(to_jsonb(s)),'[]') FROM (
 SELECT l.id,d.order_id,l.inventory_lot_id,l.delivered_base_quantity FROM delivery_item_lot_allocations l
 JOIN delivery_items i ON i.id=l.delivery_item_id JOIN deliveries d ON d.id=i.delivery_id
 WHERE l.deleted_at IS NULL AND i.deleted_at IS NULL AND d.deleted_at IS NULL AND l.delivered_base_quantity>0
 AND NOT EXISTS(SELECT 1 FROM delivery_attempt_items ai JOIN delivery_attempts a ON a.id=ai.delivery_attempt_id
 JOIN stock_movement_items mi ON mi.stock_movement_id=a.sale_stock_movement_id AND mi.inventory_lot_id=l.inventory_lot_id
 WHERE ai.delivery_item_lot_allocation_id=l.id AND ai.delivered_base_quantity>0 AND a.sale_stock_movement_id IS NOT NULL
 AND a.deleted_at IS NULL AND ai.deleted_at IS NULL AND mi.deleted_at IS NULL AND mi.quantity_delta_base<0)) s;
SELECT jsonb_pretty(jsonb_build_object('database',current_database(),'captured_at',now(),
 'numeric_digests',(SELECT jsonb_agg(to_jsonb(d) ORDER BY relation) FROM currency_digests d),
 'row_counts',jsonb_build_object('orders',(SELECT count(*) FROM orders),'receipts',(SELECT count(*) FROM goods_receipts),'payments',(SELECT count(*) FROM payments),'debt_accounts',(SELECT count(*) FROM debt_accounts),'lots',(SELECT count(*) FROM inventory_lot_balances)),
 'findings',(SELECT jsonb_agg(to_jsonb(f) ORDER BY kind,relation,field) FROM currency_findings f),
 'numeric_columns',(SELECT jsonb_agg(to_jsonb(c)) FROM (SELECT table_name,column_name,numeric_precision,numeric_scale FROM information_schema.columns WHERE table_schema='public' AND data_type='numeric' ORDER BY table_name,column_name) c)));
ROLLBACK;
