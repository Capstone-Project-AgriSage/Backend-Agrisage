"""Read-only Local audit of issued invoice JSON/PDF, provider metadata and season-close snapshots.
No historical snapshot is rewritten. Supply one output JSON path; keep customer evidence outside Git.
"""
import argparse
import json
import re
import subprocess
from decimal import Decimal, InvalidOperation
from pathlib import Path

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('output', type=Path)
args = parser.parse_args()

def query(database, sql):
    if database not in ('currency_current_local', 'currency_before_evidence_20261214'):
        raise ValueError('Explicit Local evidence databases required.')
    result = subprocess.run(['docker', 'exec', '-i', 'agrisage-currency-audit-db', 'psql', '-X', '-qAt',
        '-v', 'ON_ERROR_STOP=1', '-U', 'postgres', '-d', database],
        input='BEGIN TRANSACTION READ ONLY;\n'+sql+'\nROLLBACK;', text=True, encoding='utf-8', capture_output=True, check=True)
    return json.loads(result.stdout, parse_float=Decimal)

snapshots = query('currency_current_local', """SELECT jsonb_build_object(
 'invoices',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',id,'number',invoice_number,'total',total_amount,'snapshot',snapshot_json)),'[]') FROM sales_invoices),
 'providers',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',id,'snapshot',provider_metadata)),'[]') FROM payments WHERE provider_metadata IS NOT NULL),
 'seasons',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',id,'snapshot',closed_summary)),'[]') FROM crop_seasons WHERE closed_summary IS NOT NULL));""")
findings = []
scanned_values = 0
money_key = re.compile(r'(amount|price|cost|balance|limit|discount|revenue|profit|value)$|^(remainingToPay|availablePrepayment|consumedPrepayment|orderTotal)$', re.I)

def walk(document, value, path='$', key=''):
    global scanned_values
    if isinstance(value, dict):
        for name, child in value.items(): walk(document, child, path+'.'+name, name)
    elif isinstance(value, list):
        for index, child in enumerate(value): walk(document, child, path+f'[{index}]', key)
    elif value is not None and money_key.search(key):
        scanned_values += 1
        try:
            if isinstance(value, bool): raise InvalidOperation()
            number = Decimal(str(value))
            finite = number.is_finite()
            scaled = number * 1_000_000 if 'cost' in key.lower() else number
            valid = finite and scaled == scaled.to_integral_value()
        except InvalidOperation:
            valid = False
        if not valid: findings.append({'kind':'snapshot_money_representation_review','document':document,'path':path,'value':str(value)})

for group in snapshots:
    for row in snapshots[group]: walk({'type':group,'id':row['id']},row['snapshot'])
for invoice in snapshots['invoices']:
    snapshot = invoice['snapshot']
    order = snapshot.get('order', {})
    detail_total = sum((Decimal(str(item.get('lineTotalAmount',0))) for item in order.get('items',[])), Decimal(0))
    if invoice['total'] != order.get('totalAmount') or detail_total != order.get('subtotalAmount'):
        findings.append({'kind':'invoice_snapshot_total_mismatch','id':invoice['id'],'invoice_number':invoice['number']})
    for item in order.get('items',[]):
        if item.get('lineTotalAmount') != item.get('quantity',0)*item.get('unitPrice',0) or item.get('baseQuantity') != item.get('quantity',0)*item.get('conversionToBase',0):
            findings.append({'kind':'invoice_snapshot_line_calculation','id':invoice['id'],'item_id':item.get('id')})

columns = query('currency_current_local', """SELECT json_agg(s) FROM (SELECT table_name,
 string_agg(quote_ident(column_name),',' ORDER BY column_name) AS cols,count(*) AS fields
 FROM information_schema.columns WHERE table_schema='public' AND data_type IN ('json','jsonb')
 GROUP BY table_name ORDER BY table_name) s;""")
preservation = []
for table in columns:
    name = table['table_name']
    identifier = '"'+name.replace('"','""')+'"'
    sql = f"SELECT coalesce(json_object_agg(id,md5(row({table['cols']},id)::text)),'{{}}') FROM {identifier};"
    before, after = query('currency_before_evidence_20261214',sql), query('currency_current_local',sql)
    changed = sorted(key for key in before if key not in after or before[key] != after[key])
    preservation.append({'table':name,'json_columns':table['fields'],'original_rows':len(before),'changed_original_rows':changed,'appended_rows':len(after.keys()-before.keys())})
    if changed: findings.append({'kind':'original_json_changed','table':name,'ids':changed})
pdf_sql = "SELECT coalesce(json_object_agg(id,coalesce(md5(pdf_content),'NULL')),'{}') FROM sales_invoices;"
before_pdf, after_pdf = query('currency_before_evidence_20261214',pdf_sql), query('currency_current_local',pdf_sql)
pdf_changed = sorted(key for key in before_pdf if key not in after_pdf or before_pdf[key] != after_pdf[key])
if pdf_changed: findings.append({'kind':'issued_pdf_changed','ids':pdf_changed})
result = {'passed':not findings,'invoice_count':len(snapshots['invoices']),'provider_metadata_count':len(snapshots['providers']),
 'closed_season_count':len(snapshots['seasons']),'money_values_scanned':scanned_values,
 'json_columns_scanned':sum(t['fields'] for t in columns),'original_json_preservation':preservation,
 'issued_pdf_count':len(before_pdf),'issued_pdf_changed':pdf_changed,'findings':findings,
 'scope':'Transaction-like values in invoice/provider/season snapshots; cost fields allow six decimals. Audit-log JSON and planning/AI provenance remain immutable evidence, not cleanup targets.'}
args.output.write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')
print(f"Invoices={result['invoice_count']}, JSON columns={result['json_columns_scanned']}, money leaves={scanned_values}, findings={len(findings)}")
raise SystemExit(0 if not findings else 1)
