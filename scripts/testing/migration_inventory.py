"""Offline, complete-set migration comparison. Never connects to a database.

Supply a plain list captured with a read-only SQL session:
  BEGIN READ ONLY;
  SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";
  ROLLBACK;
An absent observation is BLOCKED, never treated as an empty/fully migrated DB.
"""
import argparse
import json
from pathlib import Path
import re

PATTERN = re.compile(r'^20\d{12}_[A-Za-z0-9]+$')

def compare(expected, observed):
    missing = sorted(set(expected)-set(observed))
    unexpected = sorted(set(observed)-set(expected))
    return {'status':'FAIL' if missing or unexpected else 'PASS',
            'expectedCount':len(set(expected)), 'observedCount':len(set(observed)),
            'missing':missing, 'unexpected':unexpected}

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--observed',type=Path)
    parser.add_argument('--output',type=Path,required=True)
    args = parser.parse_args()
    repo = Path(__file__).resolve().parents[2]
    expected = sorted(p.stem for p in (repo/'src/AgriSage.Infrastructure/Persistence/Migrations').glob('*.cs') if PATTERN.fullmatch(p.stem))
    if not expected: raise SystemExit('No migration inventory found')
    result = {'expectedIds':expected,'readOnly':True}
    if args.observed:
        values = [s.strip() for s in args.observed.read_text(encoding='utf-8-sig').splitlines() if s.strip()]
        if not values or any(not PATTERN.fullmatch(s) for s in values) or len(set(values))!=len(values):
            raise SystemExit('Observation must be nonempty, unique migration IDs only; no headers or MAX(MigrationId)')
        result.update(compare(expected,values))
        result['observedFile'] = str(args.observed)
    else:
        result.update(status='BLOCKED',reason='No current migration-ID observation from the target database')
    args.output.parent.mkdir(parents=True,exist_ok=True)
    args.output.write_text(json.dumps(result,indent=2),encoding='utf-8')
    print(result['status'],len(expected),'expected migration IDs')
    return 0 if result['status']=='PASS' else 2 if result['status']=='BLOCKED' else 1

if __name__=='__main__':
    raise SystemExit(main())
