"""Verify original numeric rows against the preserved pre-run Local restore and trace QA exceptions.

Requires quiesced writers. Read-only SELECTs only; fixed Local container/database identities.
Usage: python verify-original-rows.py <local-qa-documents.json> <output.json>
"""
import argparse
import json
import subprocess
import uuid
from pathlib import Path

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('qa_documents', type=Path)
parser.add_argument('output', type=Path)
args = parser.parse_args()
original_database = 'currency_before_evidence_20261214'
current_database = 'currency_current_local'

def query(database, sql):
    if database not in (original_database, current_database):
        raise ValueError('Only the explicit Local evidence databases are permitted.')
    result = subprocess.run(['docker', 'exec', '-i', 'agrisage-currency-audit-db',
        'psql', '-X', '-qAt', '-v', 'ON_ERROR_STOP=1', '-U', 'postgres', '-d', database],
        input='BEGIN TRANSACTION READ ONLY;\n' + sql + '\nROLLBACK;', text=True,
        encoding='utf-8', capture_output=True, check=True)
    return json.loads(result.stdout)

qa = json.loads(args.qa_documents.read_text(encoding='utf-8-sig'))
qa_ids = {str(uuid.UUID(row['id'])) for row in qa}
if not qa_ids:
    raise ValueError('Explicit QA document identities are required.')
quoted_ids = ','.join("'" + value + "'" for value in sorted(qa_ids))
columns = query(current_database, """SELECT json_agg(s) FROM (
 SELECT table_name,string_agg(quote_ident(column_name),',' ORDER BY column_name) AS cols
 FROM information_schema.columns WHERE table_schema='public' AND data_type='numeric'
 GROUP BY table_name ORDER BY table_name) s;""")
changes, removed, added, evidence = [], [], {}, []
for table in columns:
    name = table['table_name']
    identifier = '"' + name.replace('"', '""') + '"'
    sql = f"SELECT coalesce(json_object_agg(id,md5(row({table['cols']},id)::text)),'{{}}') FROM {identifier};"
    before, after = query(original_database, sql), query(current_database, sql)
    removed.extend((name, key) for key in before if key not in after)
    changed = sorted(key for key in before if key in after and before[key] != after[key])
    if changed:
        changes.append({'table': name, 'ids': changed})
    new = sorted(after.keys() - before.keys())
    if new:
        added[name] = new
    evidence.append({'table': name, 'original_rows': len(before),
        'original_rows_changed': len(changed), 'new_rows': len(new)})
if removed or changes:
    raise ValueError('Original numeric rows changed or were removed; reconciliation failed.')
expected_tables = {'orders', 'order_items', 'payments', 'payment_allocations', 'stock_movement_items', 'user_addresses', 'sales_returns', 'sales_return_items', 'refunds'}
if set(added) != expected_tables or set(added['orders']) != qa_ids:
    raise ValueError('Unexpected appended tables or order identities.')
for name in ('order_items', 'payments', 'payment_allocations'):
    join = 'JOIN payments p ON p.id=a.payment_id' if name == 'payment_allocations' else ''
    order_column = 'p.order_id' if name == 'payment_allocations' else 'a.order_id'
    ids = query(current_database, f'SELECT json_agg(a.id) FROM {name} a {join} WHERE {order_column} IN ({quoted_ids});')
    if set(added[name]) != set(ids or []):
        raise ValueError(f'Appended {name} do not match the QA orders.')
ids = query(current_database, f"SELECT json_agg(i.id) FROM stock_movement_items i JOIN stock_movements m ON m.id=i.stock_movement_id WHERE m.order_id IN ({quoted_ids});")
if set(added['stock_movement_items']) != set(ids or []):
    raise ValueError('Appended stock postings do not match the QA orders.')
returns = query(current_database, f"SELECT json_agg(id) FROM sales_returns WHERE order_id IN ({quoted_ids});")
if set(added['sales_returns']) != set(returns or []):
    raise ValueError('Appended returns do not match the QA orders.')
return_items = query(current_database, f"SELECT json_agg(i.id) FROM sales_return_items i JOIN sales_returns r ON r.id=i.sales_return_id WHERE r.order_id IN ({quoted_ids});")
if set(added['sales_return_items']) != set(return_items or []):
    raise ValueError('Appended return lines do not match the QA orders.')
refunds = query(current_database, f"SELECT json_agg(f.id) FROM refunds f LEFT JOIN sales_returns r ON r.id=f.sales_return_id WHERE coalesce(f.order_id,r.order_id) IN ({quoted_ids});")
if set(added['refunds']) != set(refunds or []):
    raise ValueError('Appended refunds do not match the QA orders.')
result = {'passed': True, 'removed_original_rows': removed,
    'changed_original_numeric_rows': changes, 'added_qa_numeric_rows': added,
    'table_evidence': evidence,
    'note': 'Every original numeric row remains identical to the pre-run backup after compensating the two QA sales through returns/refunds. All appended financial rows trace to the explicit QA orders. Numeric hashes do not prove non-numeric metadata unchanged.'}
args.output.write_text(json.dumps(result, indent=2), encoding='utf-8')
print('PASS: original numeric rows conserved; appended financial rows trace to the explicit QA orders.')
