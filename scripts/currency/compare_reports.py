"""Compare recorded audit snapshots; allow only explicitly named numeric-table changes."""
import argparse
import json
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("before", type=Path)
    parser.add_argument("after", type=Path)
    parser.add_argument("--allow-table", action="append", default=[])
    args = parser.parse_args()
    before = json.loads(args.before.read_text(encoding="utf-8-sig"))
    after = json.loads(args.after.read_text(encoding="utf-8-sig"))
    if not before.get("numeric_digests") or not after.get("numeric_digests"):
        parser.error("Both reports must include numeric_digests; audit snapshots are required.")
    original = {row["relation"]: row for row in before["numeric_digests"]}
    current = {row["relation"]: row for row in after["numeric_digests"]}
    changed = sorted(name for name in original.keys() | current.keys() if original.get(name) != current.get(name))
    unexpected = sorted(set(changed) - set(args.allow_table))
    counts_match = before["row_counts"] == after["row_counts"]
    numeric_schema_matches = before["numeric_columns"] == after["numeric_columns"]
    result = {
        "passed": not unexpected and counts_match and numeric_schema_matches,
        "row_counts_match": counts_match,
        "numeric_schema_matches": numeric_schema_matches,
        "changed_numeric_tables": changed,
        "unexpected_changes": unexpected,
        "note": "Numeric hashes do not prove non-numeric history is unchanged; review the correction audit journal too.",
    }
    print(json.dumps(result, ensure_ascii=False, indent=2))
    return 0 if result["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
