-- Trace legacy monetary fractions to the original upload/invoice identity, without editing posted history.
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
DO $$ BEGIN IF current_database()<>'currency_current_local' THEN RAISE EXCEPTION 'Explicit Local currency copy required'; END IF; END $$;
SELECT jsonb_pretty(coalesce(jsonb_agg(to_jsonb(s) ORDER BY s.receipt_number,s.item_id),'[]')) FROM (
 SELECT g.id,g.receipt_number,g.status,g.supplier_invoice_number,g.source_type,g.source_file_name,
 i.id AS item_id,i.inventory_lot_id,i.supplier_lot_number,i.received_quantity,i.rejected_quantity,
 i.received_quantity-i.rejected_quantity AS accepted_quantity,i.conversion_to_base_snapshot,
 i.purchase_unit_cost,i.base_unit_cost,i.line_total_amount,
 (i.received_quantity-i.rejected_quantity)*i.purchase_unit_cost AS calculated_accepted_total
 FROM goods_receipts g JOIN goods_receipt_items i ON i.goods_receipt_id=g.id
 WHERE i.purchase_unit_cost<>trunc(i.purchase_unit_cost) OR i.line_total_amount<>trunc(i.line_total_amount)
 ) s;
ROLLBACK;
