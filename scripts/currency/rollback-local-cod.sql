-- Roll back only the explicit Local COD correction. Default = rehearsal, -v apply=true commits.
-- Original records and the correction audit entries remain; rollback appends its own audit entries.
\if :{?apply}
\else
\set apply false
\endif
BEGIN;
SET LOCAL lock_timeout='5s';
DO $$ BEGIN
 IF current_database() NOT IN ('currency_current_local','currency_cod_rollback_rehearsal') THEN RAISE EXCEPTION 'Local currency copy required'; END IF;
 IF (SELECT count(*) FROM audit_logs WHERE correlation_id='currency-cod-20261214-apply')<>4 THEN
   RAISE EXCEPTION 'Expected unapplied rollback journal not found'; END IF;
END $$;
SELECT id FROM orders WHERE id='01a2609e-e482-714b-a676-199605a7295c' FOR UPDATE;
SELECT id FROM payments WHERE id='01a260a1-fa06-72b0-88fd-88314aee271c' FOR UPDATE;
SELECT id FROM payment_allocations WHERE id='01a260a1-fa06-72b1-a2cb-18d7e16a1da8' FOR UPDATE;
SELECT id FROM cod_collections WHERE id='01a260a1-fa11-70ae-a1b0-174a3b2945df' FOR UPDATE;
SELECT EXISTS(SELECT 1 FROM audit_logs WHERE correlation_id='currency-cod-20261214-rollback') AS already_rolled_back \gset
\if :already_rolled_back
DO $$ BEGIN
 IF (SELECT count(*) FROM audit_logs WHERE correlation_id='currency-cod-20261214-rollback')<>4
 OR (SELECT count(*) FROM audit_logs a JOIN (
     SELECT 'PAYMENT' AS entity_type,id,to_jsonb(p) AS current_values FROM payments p WHERE id='01a260a1-fa06-72b0-88fd-88314aee271c'
     UNION ALL SELECT 'PAYMENT_ALLOCATION',id,to_jsonb(p) FROM payment_allocations p WHERE id='01a260a1-fa06-72b1-a2cb-18d7e16a1da8'
     UNION ALL SELECT 'COD_COLLECTION',id,to_jsonb(p) FROM cod_collections p WHERE id='01a260a1-fa11-70ae-a1b0-174a3b2945df'
     UNION ALL SELECT 'ORDER',id,to_jsonb(p) FROM orders p WHERE id='01a2609e-e482-714b-a676-199605a7295c'
   ) p ON p.entity_type=a.entity_type AND p.id=a.entity_id
   WHERE a.correlation_id='currency-cod-20261214-rollback' AND p.current_values @> a.new_values::jsonb)<>4
 THEN RAISE EXCEPTION 'Rollback journal differs from current records; manual reconciliation required'; END IF;
END $$;
SELECT 'PASS: already rolled back; four journal entries and current values verified; no writes';
\else
DO $$ BEGIN
 IF NOT EXISTS(SELECT 1 FROM payments WHERE id='01a260a1-fa06-72b0-88fd-88314aee271c' AND amount=1200000 AND status='PAID')
 OR NOT EXISTS(SELECT 1 FROM payment_allocations WHERE id='01a260a1-fa06-72b1-a2cb-18d7e16a1da8' AND allocated_amount=1200000 AND prepayment_consumed_amount=1200000 AND status='ACTIVE')
 OR NOT EXISTS(SELECT 1 FROM cod_collections WHERE id='01a260a1-fa11-70ae-a1b0-174a3b2945df' AND amount=1200000 AND remitted_amount=0)
 OR NOT EXISTS(SELECT 1 FROM orders WHERE id='01a2609e-e482-714b-a676-199605a7295c' AND status='COMPLETED'
   AND version=(SELECT (new_values->>'version')::int FROM audit_logs WHERE correlation_id='currency-cod-20261214-apply' AND entity_type='ORDER'))
 THEN RAISE EXCEPTION 'Records changed after correction; rollback requires a new reconciliation'; END IF;
END $$;
-- A restoration of known legacy fractions is the sole explicit exception to the new write guard.
-- Trigger state is transactional and is restored even if any assertion fails.
ALTER TABLE payments DISABLE TRIGGER whole_vnd_write;
ALTER TABLE payment_allocations DISABLE TRIGGER whole_vnd_write;
ALTER TABLE cod_collections DISABLE TRIGGER whole_vnd_write;
UPDATE payments p SET amount=(a.old_values->>'amount')::numeric,updated_at=(a.old_values->>'updated_at')::timestamptz
 FROM audit_logs a WHERE a.correlation_id='currency-cod-20261214-apply' AND a.entity_type='PAYMENT' AND p.id=a.entity_id;
UPDATE payment_allocations p SET allocated_amount=(a.old_values->>'allocated_amount')::numeric,
 prepayment_consumed_amount=(a.old_values->>'prepayment_consumed_amount')::numeric,updated_at=(a.old_values->>'updated_at')::timestamptz
 FROM audit_logs a WHERE a.correlation_id='currency-cod-20261214-apply' AND a.entity_type='PAYMENT_ALLOCATION' AND p.id=a.entity_id;
UPDATE cod_collections p SET amount=(a.old_values->>'amount')::numeric,updated_at=(a.old_values->>'updated_at')::timestamptz
 FROM audit_logs a WHERE a.correlation_id='currency-cod-20261214-apply' AND a.entity_type='COD_COLLECTION' AND p.id=a.entity_id;
UPDATE orders p SET status=a.old_values->>'status',completed_at=(a.old_values->>'completed_at')::timestamptz,
 updated_at=now(),version=p.version+1
 FROM audit_logs a WHERE a.correlation_id='currency-cod-20261214-apply' AND a.entity_type='ORDER' AND p.id=a.entity_id;
ALTER TABLE payments ENABLE TRIGGER whole_vnd_write;
ALTER TABLE payment_allocations ENABLE TRIGGER whole_vnd_write;
ALTER TABLE cod_collections ENABLE TRIGGER whole_vnd_write;
INSERT INTO audit_logs(id,store_id,actor_user_id,action,entity_type,entity_id,old_values,new_values,reason,correlation_id,occurred_at)
SELECT gen_random_uuid(),store_id,NULL,'CURRENCY_LOCAL_COD_ROLLBACK',entity_type,entity_id,new_values,
 CASE WHEN entity_type='ORDER' THEN (SELECT jsonb_build_object('status',status,'completed_at',completed_at,'updated_at',updated_at,'version',version) FROM orders WHERE id=entity_id) ELSE old_values END,
 'Explicit rollback of Local COD correction; original values restored and concurrency version advanced.',
 'currency-cod-20261214-rollback',now() FROM audit_logs WHERE correlation_id='currency-cod-20261214-apply';
DO $$ BEGIN
 IF (SELECT amount FROM payments WHERE id='01a260a1-fa06-72b0-88fd-88314aee271c')<>1.20
 OR (SELECT allocated_amount FROM payment_allocations WHERE id='01a260a1-fa06-72b1-a2cb-18d7e16a1da8')<>1.20
 OR (SELECT amount FROM cod_collections WHERE id='01a260a1-fa11-70ae-a1b0-174a3b2945df')<>1.20 THEN
   RAISE EXCEPTION 'Rollback value verification failed'; END IF;
END $$;
SELECT 'PASS: restored original amounts and appended rollback audit, write guards enabled';
\endif
\if :apply
COMMIT;
\else
ROLLBACK;
\endif
