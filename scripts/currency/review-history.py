"""Read-only, exact-decimal investigation of the original manual review queue on Local Docker."""
import argparse
import hashlib
import json
import subprocess
from decimal import Decimal
from pathlib import Path
from uuid import UUID


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('queue', type=Path)
    parser.add_argument('output', type=Path)
    args = parser.parse_args()
    container = 'agrisage-currency-audit-db'
    config = json.loads(subprocess.check_output(['docker', 'inspect', container], text=True))[0]
    bindings = config['NetworkSettings']['Ports']['5432/tcp']
    if bindings != [{'HostIp': '127.0.0.1', 'HostPort': '55441'}]:
        raise RuntimeError('Expected the dedicated loopback Local audit container')

    def query(sql):
        # All statements are fixed SELECTs; identities below are parsed UUIDs, never supplied SQL.
        result = subprocess.run(['docker', 'exec', '-i', container, 'psql', '-X', '-qAt',
            '-v', 'ON_ERROR_STOP=1', '-U', 'postgres', '-d', 'currency_current_local'],
            input='BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;\n' + sql + '\nROLLBACK;',
            text=True, encoding='utf-8', capture_output=True, check=True)
        return json.loads(result.stdout, parse_float=Decimal)

    queue = json.loads(args.queue.read_text(encoding='utf-8-sig'), parse_float=Decimal)
    results = []
    for number, item in enumerate(queue, 1):
        kind = item['kind']
        record = dict(review_id=f'H{number:02}', kind=kind, entity_id=item['entity_id'])
        if kind == 'refund_reference_reuse_review':
            record.update(priority='P2', status='PRESERVE_DISTINCT_PAYMENTS', evidence=item['evidence'],
                missing='No correction is justified by a shared cash receipt reference alone.')
            results.append(record)
            continue
        identity = str(UUID(item['entity_id']))
        if kind == 'LEGACY_RECEIPT_POLICY':
            evidence = query(f"""SELECT jsonb_build_object('receipt',to_jsonb(g),'items',
                (SELECT jsonb_agg(to_jsonb(i) ORDER BY i.id) FROM goods_receipt_items i WHERE i.goods_receipt_id=g.id))
                FROM goods_receipts g WHERE g.id='{identity}';""")
            source = item.get('local_upload_evidence')
            upload = None
            if source:
                path = Path(source['path'])
                actual = hashlib.sha256(path.read_bytes()).hexdigest() if path.exists() else None
                upload = dict(path=str(path), expected_sha256=source['sha256'], actual_sha256=actual,
                    unchanged=actual == source['sha256'])
            record.update(priority='P1', status='BLOCKED_ORIGINAL_SUPPLIER_EVIDENCE', document=item['document'],
                root_cause='Posted legacy fractional purchase quote; a rounded replacement is not evidence of the agreed price.',
                evidence=evidence, upload=upload,
                missing='Original supplier invoice, currency/unit/packaging, accepted quantities and payable amount; then an explicit correction or historical-preservation decision.')
        else:
            lot_predicate = (f"i.inventory_lot_id=(SELECT inventory_lot_id FROM inventory_lot_balances WHERE id='{identity}')"
                if kind == 'inventory_vs_last_snapshot' else
                f"i.inventory_lot_id IN (SELECT inventory_lot_id FROM goods_receipt_items WHERE goods_receipt_id='{identity}')")
            evidence = query(f"""SELECT jsonb_build_object('movements',coalesce(jsonb_agg(to_jsonb(s) ORDER BY s.inventory_lot_id,s.posted_at,s.id),'[]'))
                FROM (SELECT i.*,m.movement_number,m.movement_type,m.status,m.posted_at,m.occurred_at,
                m.created_at AS movement_created_at,m.goods_receipt_id,m.stocktake_id,m.reversal_of_movement_id
                FROM stock_movement_items i JOIN stock_movements m ON m.id=i.stock_movement_id
                WHERE {lot_predicate} AND i.deleted_at IS NULL AND m.deleted_at IS NULL
                AND m.status IN ('POSTED','REVERSED')) s;""")
            chains = {}
            for movement in evidence['movements']:
                chains.setdefault(movement['inventory_lot_id'], []).append(movement)
            checks = []
            for lot, movements in chains.items():
                quantity, cost = 0, Decimal(0)
                mismatches = []
                for m in movements:
                    delta = m['quantity_delta_base']
                    quantity += delta
                    cost += m['total_cost_snapshot'] * (1 if delta > 0 else -1 if delta < 0 else 0)
                    if quantity != m['quantity_on_hand_after'] or cost != m['total_cost_value_after']:
                        mismatches.append(dict(item_id=m['id'], movement=m['movement_number'],
                            ledger_quantity=quantity, snapshot_quantity=m['quantity_on_hand_after'],
                            ledger_cost=cost, snapshot_cost=m['total_cost_value_after']))
                checks.append(dict(lot_id=lot, ledger_quantity=quantity, ledger_cost=cost,
                    chronology_mismatches=mismatches))
            record.update(priority='P1' if kind == 'inventory_vs_last_snapshot' else 'P2',
                status='BLOCKED_POSTING_ORDER_AND_REPLAY', evidence=evidence, chains=checks,
                root_cause='Stored snapshots do not form a continuous chain in posted_at order.' if kind == 'inventory_vs_last_snapshot'
                    else 'Original receipt total differs from the posted cost; multiplication of a rounded base-unit cost is tested per receipt line below.',
                missing='Verified posting order/source documents and a complete per-lot replay with sale/return/reversal/report effects and reversible journal; never add the residual to current stock alone.')
            if kind == 'receipt_vs_original_stock_cost':
                lines = query(f"""SELECT jsonb_agg(to_jsonb(s) ORDER BY s.id) FROM
                    (SELECT id,inventory_lot_id,received_quantity,rejected_quantity,conversion_to_base_snapshot,
                    purchase_unit_cost,base_unit_cost,line_total_amount,
                    (SELECT coalesce(sum(mi.total_cost_snapshot),0) FROM stock_movement_items mi
                     JOIN stock_movements m ON m.id=mi.stock_movement_id
                     WHERE m.goods_receipt_id='{identity}' AND mi.inventory_lot_id=gi.inventory_lot_id
                     AND m.movement_type='STOCK_IN' AND m.status IN ('POSTED','REVERSED')
                     AND m.reversal_of_movement_id IS NULL AND mi.deleted_at IS NULL AND m.deleted_at IS NULL) AS posted_lot_cost,
                    round((received_quantity-rejected_quantity)*conversion_to_base_snapshot*base_unit_cost,6) AS rounded_unit_product,
                    line_total_amount-round((received_quantity-rejected_quantity)*conversion_to_base_snapshot*base_unit_cost,6) AS residual
                    FROM goods_receipt_items gi WHERE goods_receipt_id='{identity}' AND deleted_at IS NULL) s;""")
                record.update(document=item['evidence']['receipt_number'], receipt_lines=lines,
                    document_minus_posted=item['evidence']['total_amount'] - item['evidence']['posted_cost']
                        if isinstance(item['evidence']['total_amount'], Decimal) else
                        Decimal(item['evidence']['total_amount']) - Decimal(item['evidence']['posted_cost']),
                    document_minus_rounded_unit_products=sum((line['residual'] for line in lines), Decimal(0)),
                    one_line_per_lot=len({line['inventory_lot_id'] for line in lines}) == len(lines),
                    every_line_matches_rounded_unit_posting=all(line['rounded_unit_product'] == line['posted_lot_cost'] for line in lines))
        results.append(record)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(dict(database='currency_current_local', read_only=True,
        review_count=len(results), pending_count=sum(r['status'].startswith('BLOCKED') for r in results),
        records=results), ensure_ascii=False, indent=2, default=lambda v: str(v) if isinstance(v, Decimal) else None), encoding='utf-8')
    print(f'{len(results)} investigated entries; history unchanged. See {args.output}')


if __name__ == '__main__':
    main()
