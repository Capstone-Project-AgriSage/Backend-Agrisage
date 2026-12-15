-- User confirmed actual receipt = 1,200,000 VND on 2026-12-14.
-- Explicit one-record maintenance correction, preserving original values in append-only audit history.
-- Local copy only. Default is DRY RUN. psql -v apply=true commits after all assertions pass.
\if :{?apply}
\else
\set apply false
\endif
BEGIN;
SET LOCAL lock_timeout='5s';
DO $$ BEGIN
 IF current_database()<>'currency_current_local' THEN RAISE EXCEPTION 'Local currency copy required'; END IF;
END $$;
SELECT id FROM orders WHERE id='01a2609e-e482-714b-a676-199605a7295c' FOR UPDATE;
SELECT id FROM payments WHERE id='01a260a1-fa06-72b0-88fd-88314aee271c' FOR UPDATE;
SELECT id FROM payment_allocations WHERE id='01a260a1-fa06-72b1-a2cb-18d7e16a1da8' FOR UPDATE;
SELECT id FROM cod_collections WHERE id='01a260a1-fa11-70ae-a1b0-174a3b2945df' FOR UPDATE;
SELECT EXISTS(SELECT 1 FROM audit_logs WHERE correlation_id='currency-cod-20261214-apply') AS already_applied \gset
\if :already_applied
DO $$ BEGIN
 IF (SELECT count(*) FROM audit_logs WHERE correlation_id='currency-cod-20261214-apply')<>4
 OR EXISTS(SELECT 1 FROM audit_logs WHERE correlation_id='currency-cod-20261214-rollback')
 OR (SELECT count(*) FROM audit_logs a JOIN (
     SELECT 'PAYMENT' AS entity_type,id,to_jsonb(p) AS current_values FROM payments p WHERE id='01a260a1-fa06-72b0-88fd-88314aee271c'
     UNION ALL SELECT 'PAYMENT_ALLOCATION',id,to_jsonb(p) FROM payment_allocations p WHERE id='01a260a1-fa06-72b1-a2cb-18d7e16a1da8'
     UNION ALL SELECT 'COD_COLLECTION',id,to_jsonb(p) FROM cod_collections p WHERE id='01a260a1-fa11-70ae-a1b0-174a3b2945df'
     UNION ALL SELECT 'ORDER',id,to_jsonb(p) FROM orders p WHERE id='01a2609e-e482-714b-a676-199605a7295c'
   ) p ON p.entity_type=a.entity_type AND p.id=a.entity_id
   WHERE a.correlation_id='currency-cod-20261214-apply' AND p.current_values @> a.new_values::jsonb)<>4
 THEN RAISE EXCEPTION 'Applied journal differs from current records; manual reconciliation required'; END IF;
END $$;
SELECT 'PASS: already applied; four journal entries and current values verified; no writes';
\else
DO $$ BEGIN
 IF NOT EXISTS(SELECT 1 FROM orders WHERE id='01a2609e-e482-714b-a676-199605a7295c'
   AND status='PARTIALLY_FULFILLED' AND settlement_type='COD' AND total_amount=1200000 AND deleted_at IS NULL)
 OR NOT EXISTS(SELECT 1 FROM payments WHERE id='01a260a1-fa06-72b0-88fd-88314aee271c'
   AND order_id='01a2609e-e482-714b-a676-199605a7295c' AND amount=1.20 AND status='PAID' AND payment_method='CASH' AND deleted_at IS NULL)
 OR NOT EXISTS(SELECT 1 FROM payment_allocations WHERE id='01a260a1-fa06-72b1-a2cb-18d7e16a1da8'
   AND payment_id='01a260a1-fa06-72b0-88fd-88314aee271c' AND allocated_amount=1.20 AND prepayment_consumed_amount=1.20 AND status='ACTIVE' AND deleted_at IS NULL)
 OR NOT EXISTS(SELECT 1 FROM cod_collections WHERE id='01a260a1-fa11-70ae-a1b0-174a3b2945df'
   AND payment_id='01a260a1-fa06-72b0-88fd-88314aee271c' AND amount=1.20 AND remitted_amount=0 AND deleted_at IS NULL)
 THEN RAISE EXCEPTION 'Expected original values or identities changed; repair aborted'; END IF;
 IF EXISTS(SELECT 1 FROM order_items WHERE order_id='01a2609e-e482-714b-a676-199605a7295c' AND deleted_at IS NULL
   AND (fulfilled_base_quantity<>base_quantity OR cancelled_base_quantity<>0))
 OR EXISTS(SELECT 1 FROM payments WHERE order_id='01a2609e-e482-714b-a676-199605a7295c' AND deleted_at IS NULL
   AND id<>'01a260a1-fa06-72b0-88fd-88314aee271c' AND status IN ('PAID','PARTIALLY_REFUNDED','REFUNDED'))
 OR EXISTS(SELECT 1 FROM refunds WHERE original_payment_id='01a260a1-fa06-72b0-88fd-88314aee271c' AND deleted_at IS NULL)
 THEN RAISE EXCEPTION 'Fulfillment, payment or refund history changed; manual reconciliation required'; END IF;
END $$;
CREATE TEMP TABLE cod_repair_before(entity_type text,id uuid,store_id uuid,before_values jsonb);
INSERT INTO cod_repair_before
SELECT 'PAYMENT',id,store_id,jsonb_build_object('amount',amount,'updated_at',updated_at) FROM payments WHERE id='01a260a1-fa06-72b0-88fd-88314aee271c'
UNION ALL SELECT 'PAYMENT_ALLOCATION',a.id,p.store_id,jsonb_build_object('allocated_amount',a.allocated_amount,'prepayment_consumed_amount',a.prepayment_consumed_amount,'updated_at',a.updated_at)
 FROM payment_allocations a JOIN payments p ON p.id=a.payment_id WHERE a.id='01a260a1-fa06-72b1-a2cb-18d7e16a1da8'
UNION ALL SELECT 'COD_COLLECTION',id,store_id,jsonb_build_object('amount',amount,'updated_at',updated_at) FROM cod_collections WHERE id='01a260a1-fa11-70ae-a1b0-174a3b2945df'
UNION ALL SELECT 'ORDER',id,store_id,jsonb_build_object('status',status,'completed_at',completed_at,'updated_at',updated_at,'version',version) FROM orders WHERE id='01a2609e-e482-714b-a676-199605a7295c';
UPDATE payments SET amount=1200000,updated_at=now() WHERE id='01a260a1-fa06-72b0-88fd-88314aee271c';
UPDATE payment_allocations SET allocated_amount=1200000,prepayment_consumed_amount=1200000,updated_at=now() WHERE id='01a260a1-fa06-72b1-a2cb-18d7e16a1da8';
UPDATE cod_collections SET amount=1200000,updated_at=now() WHERE id='01a260a1-fa11-70ae-a1b0-174a3b2945df';
UPDATE orders SET status='COMPLETED',completed_at=(SELECT greatest(p.confirmed_at,d.completed_at)
 FROM payments p JOIN cod_collections c ON c.payment_id=p.id JOIN deliveries d ON d.id=c.delivery_id
 WHERE p.id='01a260a1-fa06-72b0-88fd-88314aee271c'),updated_at=now(),version=version+1
 WHERE id='01a2609e-e482-714b-a676-199605a7295c';
INSERT INTO audit_logs(id,store_id,actor_user_id,action,entity_type,entity_id,old_values,new_values,reason,correlation_id,occurred_at)
SELECT gen_random_uuid(),b.store_id,NULL,'CURRENCY_LOCAL_COD_CORRECTION',b.entity_type,b.id,b.before_values,
 CASE b.entity_type WHEN 'PAYMENT' THEN (SELECT jsonb_build_object('amount',amount,'updated_at',updated_at) FROM payments WHERE id=b.id)
 WHEN 'PAYMENT_ALLOCATION' THEN (SELECT jsonb_build_object('allocated_amount',allocated_amount,'prepayment_consumed_amount',prepayment_consumed_amount,'updated_at',updated_at) FROM payment_allocations WHERE id=b.id)
 WHEN 'COD_COLLECTION' THEN (SELECT jsonb_build_object('amount',amount,'updated_at',updated_at) FROM cod_collections WHERE id=b.id)
 ELSE (SELECT jsonb_build_object('status',status,'completed_at',completed_at,'updated_at',updated_at,'version',version) FROM orders WHERE id=b.id) END,
 'User confirmed actual COD received was 1,200,000 VND on 2026-12-14. Explicit Local repair, no new cash receipt and no history deletion.',
 'currency-cod-20261214-apply',now() FROM cod_repair_before b;
DO $$ BEGIN
 IF (SELECT count(*) FROM audit_logs WHERE correlation_id='currency-cod-20261214-apply')<>4
 OR (SELECT amount FROM payments WHERE id='01a260a1-fa06-72b0-88fd-88314aee271c')
   <>(SELECT allocated_amount FROM payment_allocations WHERE id='01a260a1-fa06-72b1-a2cb-18d7e16a1da8')
 OR (SELECT amount FROM payments WHERE id='01a260a1-fa06-72b0-88fd-88314aee271c')
   <>(SELECT amount FROM cod_collections WHERE id='01a260a1-fa11-70ae-a1b0-174a3b2945df')
 THEN RAISE EXCEPTION 'Correction reconciliation failed'; END IF;
END $$;
SELECT entity_type,entity_id,old_values,new_values FROM audit_logs WHERE correlation_id='currency-cod-20261214-apply' ORDER BY entity_type;
\endif
\if :apply
COMMIT;
\else
ROLLBACK;
\endif
