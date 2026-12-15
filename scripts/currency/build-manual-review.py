"""Build a review queue from Local read-only evidence; never connects to a database or changes history."""
import argparse
import csv
import json
from decimal import Decimal
from pathlib import Path

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('audit', type=Path)
parser.add_argument('legacy_receipts', type=Path)
parser.add_argument('output_directory', type=Path)
parser.add_argument('--source-evidence', type=Path)
args = parser.parse_args()
audit = json.loads(args.audit.read_text(encoding='utf-8-sig'), parse_float=Decimal)
receipts = json.loads(args.legacy_receipts.read_text(encoding='utf-8-sig'), parse_float=Decimal)
source_files = json.loads(args.source_evidence.read_text(encoding='utf-8-sig')) if args.source_evidence else []
source_by_name = {Path(f['path']).name: f for f in source_files}
queue = []
for receipt_id in sorted({r['id'] for r in receipts}):
    lines = [r for r in receipts if r['id'] == receipt_id]
    first = lines[0]
    source = source_by_name.get(first['source_file_name'])
    queue.append(dict(kind='LEGACY_RECEIPT_POLICY', entity_id=receipt_id,
        document=first['receipt_number'], status=first['status'],
        supplier_invoice_number=first['supplier_invoice_number'], source_file_name=first['source_file_name'],
        decision='PRESERVE_VERIFIED_UPLOAD_PENDING_SUPPLIER_INVOICE' if source else 'PRESERVE_PENDING_ORIGINAL_INVOICE',
        local_upload_evidence={key: source[key] for key in ('path','sha256')} if source else None,
        reason='Legacy fractional purchase prices are internally consistent; integer-VND replacement cannot be inferred from rounding.',
        evidence=lines))
for finding in audit['findings']:
    if finding['kind'] not in ('receipt_vs_original_stock_cost', 'inventory_vs_last_snapshot', 'refund_reference_reuse_review', 'return_cost_vs_original_snapshot'):
        continue
    for sample in finding['samples']:
        distinct_refund_sources = finding['kind'] == 'refund_reference_reuse_review' and len(set(sample.get('original_payment_ids', []))) == sample.get('occurrences', 0)
        queue.append(dict(kind=finding['kind'], entity_id=sample.get('id'),
            decision='NO_CHANGE_DISTINCT_ORIGINAL_PAYMENTS' if distinct_refund_sources else 'PRESERVE_AND_RECONCILE', evidence=sample,
            reason={
                'receipt_vs_original_stock_cost':'Historical cost multiplication residual. Correcting one posting without replaying later lot costs would break ledger conservation.',
                'inventory_vs_last_snapshot':'Current balance agrees with signed ledger; chronology/snapshot differs. Verify posting order and original stocktake before changing any snapshot.',
                'refund_reference_reuse_review':'A cash reference is not a provider transaction identity. Review each original payment; a split refund can legitimately share one receipt reference.',
                'return_cost_vs_original_snapshot':'Compare cumulative accepted quantities and source cost; do not rewrite a historical return from a rounded unit cost.'
            }[finding['kind']]))
args.output_directory.mkdir(parents=True, exist_ok=True)
def encode(value):
    if isinstance(value, Decimal): return str(value)
    raise TypeError(type(value).__name__)
(args.output_directory/'manual-review.json').write_text(json.dumps(queue,ensure_ascii=False,indent=2,default=encode),encoding='utf-8')
with (args.output_directory/'numeric-fields.csv').open('w',encoding='utf-8-sig',newline='') as f:
    writer=csv.DictWriter(f,fieldnames=['table_name','column_name','numeric_precision','numeric_scale','policy'])
    writer.writeheader()
    for c in audit['numeric_columns']:
        policy='INTEGER_VND_NEW_WRITES_PRESERVE_LEGACY' if c['numeric_scale']==2 and c['numeric_precision'] in (18,14) else 'INTERNAL_COST_6_DECIMALS' if c['numeric_scale']==6 and ('cost' in c['column_name'] or c['column_name']=='total_cost_value_after') else 'NON_TRANSACTION_DECIMAL_REVIEW_BY_SEMANTICS'
        writer.writerow(dict(c,policy=policy))
print(f'{len(queue)} review entries; {len(audit["numeric_columns"])} numeric fields exported. No data changes.')
