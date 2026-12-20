-- A consistent, read-only reconciliation per account. No future interest, no double counting of sales.
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
WITH entries AS (
    SELECT debt_account_id, sum(original_amount) AS original_principal,
           sum(outstanding_amount - interest_outstanding - overdue_interest_outstanding) AS principal_due,
           sum(interest_amount) AS earned, sum(overdue_interest_amount) AS late_earned,
           sum(interest_outstanding + overdue_interest_outstanding) AS interest_due,
           count(*) FILTER (WHERE outstanding_amount < interest_outstanding + overdue_interest_outstanding
               OR least(interest_outstanding, overdue_interest_outstanding, deferred_interest) < 0
               OR interest_outstanding > interest_amount OR overdue_interest_outstanding > overdue_interest_amount
               OR outstanding_amount <> trunc(outstanding_amount)) AS invalid_entries,
           count(*) FILTER (WHERE plan_type IS NULL AND
               (interest_amount <> 0 OR overdue_interest_amount <> 0 OR deferred_interest <> 0)) AS legacy_interest,
           sum(outstanding_amount) AS due
    FROM debt_entries WHERE deleted_at IS NULL GROUP BY debt_account_id
), ledger AS (
    SELECT debt_account_id, sum(amount_delta) AS balance,
           sum(interest_delta + overdue_interest_delta) AS interest_balance,
           -sum(amount_delta) FILTER (WHERE transaction_type = 'PAYMENT') AS received,
           -sum(interest_delta + overdue_interest_delta) FILTER (WHERE transaction_type = 'PAYMENT') AS interest_paid,
           -sum(interest_delta + overdue_interest_delta) FILTER (WHERE transaction_type = 'ADJUSTMENT_OUT') AS interest_reduced,
           -sum(amount_delta - interest_delta - overdue_interest_delta)
             FILTER (WHERE transaction_type IN ('RETURN','ADJUSTMENT_OUT')) AS principal_reduced,
           count(*) FILTER (WHERE reversal_of_transaction_id IS NOT NULL OR transaction_type = 'REVERSAL') AS reversals
    FROM debt_transactions WHERE status = 'POSTED' AND deleted_at IS NULL GROUP BY debt_account_id
), cash AS (
    SELECT e.debt_account_id, sum(pa.allocated_amount) AS allocated
    FROM payment_allocations pa JOIN payments p ON p.id = pa.payment_id
    JOIN debt_entries e ON e.id = pa.debt_entry_id
    WHERE pa.status = 'ACTIVE' AND pa.allocation_type = 'DEBT' AND p.status IN ('PAID','PARTIALLY_REFUNDED','REFUNDED')
      AND pa.deleted_at IS NULL AND p.deleted_at IS NULL GROUP BY e.debt_account_id
), refunded AS (
    -- A completed refund changes payment status without reversing the earned receipt.
    -- Aggregate refunds once per payment, even when it paid several installments.
    SELECT p.store_id, p.payer_farmer_profile_id, sum(r.amount) AS returned_cash
    FROM payments p JOIN refunds r ON r.original_payment_id=p.id
    WHERE p.payment_context='DEBT_REPAYMENT' AND p.deleted_at IS NULL
      AND r.status='COMPLETED' AND r.refund_method <> 'EXCHANGE_CREDIT' AND r.deleted_at IS NULL
    GROUP BY p.store_id, p.payer_farmer_profile_id
), fulfilled AS (
    -- Independent control for the disposable one-trip fixtures. Order lines, not payment dates.
    SELECT o.store_id, count(DISTINCT o.id) AS delivered_orders,
           sum(round(i.line_total_amount*i.fulfilled_base_quantity/nullif(i.base_quantity,0))) AS delivered,
           sum(round(greatest(i.suggested_unit_price-i.unit_price,0)*i.quantity
               *i.fulfilled_base_quantity/nullif(i.base_quantity,0))) AS discounts
    FROM orders o JOIN order_items i ON i.order_id=o.id
    WHERE o.deleted_at IS NULL AND i.deleted_at IS NULL AND i.fulfilled_base_quantity>0
    GROUP BY o.store_id
), returned AS (
    SELECT store_id, sum(total_return_amount) AS returned
    FROM sales_returns WHERE status='COMPLETED' AND deleted_at IS NULL GROUP BY store_id
), holds AS (
    SELECT farmer_credit_profile_id, sum(amount_reserved - amount_released - amount_consumed) AS held
    FROM credit_reservations WHERE deleted_at IS NULL GROUP BY farmer_credit_profile_id
), sale_cost_lines AS (
    -- Counter/historical handovers recognize their issue; a delivery recognizes only received quantities.
    SELECT m.store_id, m.id AS posting_id, l.store_product_id, sum(i.total_cost_snapshot) AS cost
    FROM stock_movements m JOIN stock_movement_items i ON i.stock_movement_id=m.id
    JOIN inventory_lots l ON l.id=i.inventory_lot_id
    WHERE m.deleted_at IS NULL AND i.deleted_at IS NULL AND m.status='POSTED' AND m.movement_type='SALE'
      AND m.order_id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM deliveries d WHERE d.issue_stock_movement_id=m.id)
    GROUP BY m.store_id,m.id,l.store_product_id
    UNION ALL
    SELECT d.store_id,a.id,l.store_product_id,
           sum(i.delivered_base_quantity * cost.total / nullif(cost.quantity,0))
    FROM deliveries d JOIN delivery_attempts a ON a.delivery_id=d.id
    JOIN delivery_attempt_items i ON i.delivery_attempt_id=a.id
    JOIN delivery_item_lot_allocations allocation ON allocation.id=i.delivery_item_lot_allocation_id
    JOIN inventory_lots l ON l.id=allocation.inventory_lot_id
    JOIN LATERAL (SELECT sum(s.total_cost_snapshot) AS total, sum(-s.quantity_delta_base) AS quantity
        FROM stock_movement_items s WHERE s.stock_movement_id=d.issue_stock_movement_id
          AND s.inventory_lot_id=l.id AND s.deleted_at IS NULL) cost ON true
    WHERE d.deleted_at IS NULL AND a.deleted_at IS NULL AND i.deleted_at IS NULL
      AND d.issue_stock_movement_id IS NOT NULL AND a.completed_at IS NOT NULL
      AND a.status IN ('SUCCESS','PARTIAL_SUCCESS') AND i.delivered_base_quantity>0
    GROUP BY d.store_id,a.id,l.store_product_id
), recognized_cost AS (
    SELECT store_id,sum(round(cost)) AS cost FROM sale_cost_lines GROUP BY store_id
), issued_cost AS (
    SELECT m.store_id,sum(i.total_cost_snapshot) AS cost
    FROM stock_movements m JOIN stock_movement_items i ON i.stock_movement_id=m.id
    WHERE m.deleted_at IS NULL AND i.deleted_at IS NULL AND m.status='POSTED' AND m.movement_type='SALE'
    GROUP BY m.store_id
)
SELECT a.id, a.farmer_profile_id,
       coalesce(s.delivered_orders,0) AS store_orders, coalesce(s.delivered,0) AS store_sales,
       coalesce(s.discounts,0) AS store_discounts, coalesce(t.returned,0) AS store_returns,
       coalesce(rc.cost,0) AS store_recognized_sale_cost, coalesce(ic.cost,0) AS store_issued_sale_cost,
       (SELECT coalesce(sum(amount),0) FROM payments WHERE store_id=a.store_id AND deleted_at IS NULL
           AND confirmed_at IS NOT NULL AND status IN ('PAID','PARTIALLY_REFUNDED','REFUNDED')
           AND payment_method <> 'EXCHANGE_CREDIT') AS store_received,
       (SELECT coalesce(sum(amount),0) FROM refunds WHERE store_id=a.store_id AND deleted_at IS NULL
           AND status='COMPLETED' AND refund_method <> 'EXCHANGE_CREDIT') AS store_refunded,
       coalesce(e.original_principal,0) AS original_principal,
       coalesce(l.received,0) - coalesce(l.interest_paid,0) AS principal_paid,
       coalesce(l.principal_reduced,0) AS principal_reduced, coalesce(e.principal_due,0) AS principal_due,
       coalesce(e.earned,0) AS earned, coalesce(e.late_earned,0) AS late_earned,
       coalesce(l.interest_paid,0) AS interest_paid, coalesce(l.interest_reduced,0) AS interest_reduced,
       coalesce(e.interest_due,0) AS interest_due, coalesce(l.received,0) AS received,
       coalesce(r.returned_cash,0) AS refunded,
       coalesce(l.received,0) - coalesce(r.returned_cash,0) AS net_received,
       a.current_balance, coalesce(h.held,0) AS held, c.credit_limit - a.current_balance - coalesce(h.held,0) AS raw_available,
       greatest(0, a.current_balance + coalesce(h.held,0) - c.credit_limit) AS over_limit,
       coalesce(e.invalid_entries,0) AS invalid_entries, coalesce(e.legacy_interest,0) AS legacy_interest,
       coalesce(e.interest_due,0) - coalesce(l.interest_balance,0) AS interest_gap,
       a.current_balance - coalesce(e.due,0) AS entry_gap,
       a.current_balance - coalesce(l.balance,0) AS ledger_gap,
       coalesce(l.received,0) - coalesce(cash.allocated,0) AS payment_gap, coalesce(l.reversals,0) AS review_reversals
FROM debt_accounts a LEFT JOIN entries e ON e.debt_account_id = a.id
LEFT JOIN ledger l ON l.debt_account_id = a.id LEFT JOIN cash ON cash.debt_account_id = a.id
LEFT JOIN farmer_credit_profiles c ON c.farmer_profile_id = a.farmer_profile_id AND c.store_id = a.store_id AND c.deleted_at IS NULL
LEFT JOIN refunded r ON r.store_id=a.store_id AND r.payer_farmer_profile_id=a.farmer_profile_id
LEFT JOIN fulfilled s ON s.store_id=a.store_id
LEFT JOIN returned t ON t.store_id=a.store_id
LEFT JOIN holds h ON h.farmer_credit_profile_id = c.id
LEFT JOIN recognized_cost rc ON rc.store_id=a.store_id
LEFT JOIN issued_cost ic ON ic.store_id=a.store_id
WHERE a.deleted_at IS NULL ORDER BY a.id;
-- Store totals can cancel opposite errors. Check each entry, payment and hold separately.
WITH posted AS (
    SELECT debt_entry_id, sum(amount_delta) AS net, sum(interest_delta) AS regular,
           sum(overdue_interest_delta) AS late
    FROM debt_transactions WHERE status='POSTED' AND deleted_at IS NULL GROUP BY debt_entry_id
), allocations AS (
    SELECT payment_id, sum(allocated_amount) AS applied
    FROM payment_allocations WHERE status='ACTIVE' AND allocation_type='DEBT' AND deleted_at IS NULL GROUP BY payment_id
)
SELECT 'entry_ledger_gap' AS check_name, count(*) AS violations
FROM debt_entries e LEFT JOIN posted p ON p.debt_entry_id=e.id
WHERE e.deleted_at IS NULL AND (e.outstanding_amount <> coalesce(p.net,0)
    OR e.interest_outstanding <> coalesce(p.regular,0) OR e.overdue_interest_outstanding <> coalesce(p.late,0))
UNION ALL
SELECT 'repayment_gap', count(*) FROM payments p LEFT JOIN allocations a ON a.payment_id=p.id
WHERE p.deleted_at IS NULL AND p.status IN ('PAID','PARTIALLY_REFUNDED','REFUNDED') AND p.payment_context='DEBT_REPAYMENT' AND p.amount <> coalesce(a.applied,0)
UNION ALL
SELECT 'refund_over_payment', count(*) FROM (
    SELECT p.id FROM refunds r JOIN payments p ON p.id = r.original_payment_id
    WHERE r.deleted_at IS NULL AND r.status='COMPLETED' AND p.payment_context='DEBT_REPAYMENT'
    GROUP BY p.id HAVING sum(r.amount) > max(p.amount)
) excess
UNION ALL
SELECT 'invalid_hold', count(*) FROM credit_reservations WHERE deleted_at IS NULL
    AND (least(amount_consumed,amount_released) < 0 OR amount_consumed+amount_released > amount_reserved)
UNION ALL
SELECT 'duplicate_payment_posting', count(*) FROM (
    SELECT payment_allocation_id FROM debt_transactions
    WHERE transaction_type='PAYMENT' AND status='POSTED' AND deleted_at IS NULL
    GROUP BY payment_allocation_id HAVING count(*) > 1
) repeated
UNION ALL
SELECT 'allocation_posting_gap', count(*) FROM payment_allocations a
LEFT JOIN debt_transactions t ON t.payment_allocation_id=a.id AND t.status='POSTED'
    AND t.deleted_at IS NULL AND t.transaction_type='PAYMENT'
WHERE a.status='ACTIVE' AND a.allocation_type='DEBT' AND a.deleted_at IS NULL
    AND (a.allocated_amount IS DISTINCT FROM -t.amount_delta OR a.debt_entry_id IS DISTINCT FROM t.debt_entry_id)
UNION ALL
SELECT 'wrong_account_posting', count(*) FROM debt_transactions t
JOIN debt_entries e ON e.id=t.debt_entry_id JOIN debt_accounts a ON a.id=t.debt_account_id
WHERE t.status='POSTED' AND t.deleted_at IS NULL AND e.debt_account_id<>a.id
UNION ALL
SELECT 'refund_status_gap', count(*) FROM payments p LEFT JOIN (
    SELECT original_payment_id, sum(amount) AS amount FROM refunds WHERE status='COMPLETED'
    AND deleted_at IS NULL GROUP BY original_payment_id
) r ON r.original_payment_id=p.id
WHERE p.deleted_at IS NULL AND p.payment_context='DEBT_REPAYMENT'
AND ((p.status='REFUNDED' AND p.amount<>coalesce(r.amount,0))
    OR (p.status='PARTIALLY_REFUNDED' AND (coalesce(r.amount,0)<=0 OR r.amount>=p.amount))
    OR (p.status='PAID' AND r.amount>0));
ROLLBACK;
