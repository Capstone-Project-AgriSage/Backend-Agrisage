# AgriSage testing

The four sibling repositories share one Local selector, maintained here in
`scripts/testing/run.py`. Each client owns `testing/plan.json`; no test or
production module is copied between clients. Python 3.10+, the existing .NET,
Node and Flutter SDKs, and installed project dependencies are required. The
workspace layout is `Capstone/{Backend-Agrisage,Management-Webs,Farmer-Web,Farmer-Mobile}`.

From `Capstone`:

```powershell
# Default: only affected tests for working-tree changes, including untracked files.
python Backend-Agrisage/scripts/testing/run.py

# Review the selection before running. --paths are repository-relative.
python Backend-Agrisage/scripts/testing/run.py --repo Farmer-Web --paths src/features/debt/DebtPage.tsx --plan

# A branch/change range includes committed changes AND working-tree changes.
python Backend-Agrisage/scripts/testing/run.py --repo Backend-Agrisage --base origin/main

python Backend-Agrisage/scripts/testing/run.py --tier smoke
python Backend-Agrisage/scripts/testing/run.py --tier full --plan
python Backend-Agrisage/scripts/testing/test_selection.py
```

| Tier | Purpose | What it runs |
| --- | --- | --- |
| Smoke Test | Fast feedback before review | Money/order/credit/payment/return domain checks; two pure scripts per Web; Mobile money, checkout and payment URL tests |
| Targeted Regression (default) | Validate the actual change | Related areas plus explicit cross-feature dependencies; OR-union Backend filter once per assembly; distinct Web script once; one Flutter process for selected unit/widget files; related Golden files for screen/widget/theme changes |
| Full Regression | Release candidate, shared changes or an unexplained cross-feature failure | All offline tests and browser contracts, all 9 Mobile visual files; separate explicit BLOCKED entries for database, coordinated Native/Live journeys and real providers until their dedicated harness evidence is supplied |

Unknown application paths and shared code widen to all offline contracts rather
than silently omitting coverage. Documentation/generated images do not select
business tests. In the default four-repository run, Backend production changes
also select affected clean clients through `backend-contracts/*` dependency paths;
shared Backend changes widen client selection. An explicit `--repo` limits scope.
Test tooling/CI edits automatically schedule the selector checks once per
workspace invocation; Farmer Web CI edits also schedule its portable CI checks.
They do not justify repeating unchanged business journeys.
The selector's `--plan` is NOT RUN, never PASS. A full invocation with blocked
prerequisites is not full acceptance. Exit: 0 no failures/blockers, 1 FAIL,
2 BLOCKED. Empty selection is explicitly NOT RUN.

Browser contracts reuse one loopback Vite per repository. Scripts that own Vite
use their own ephemeral ports. Test scripts with `test-local-*`/`real-api` are
excluded from intercepted browser contracts because they write coordinated
fixtures. `UI_PLAYWRIGHT_MODULE` and `UI_BROWSER_CHANNEL` can point to an existing
Playwright installation/browser; on this workspace the existing Local tooling
is discovered without installing packages.

Do not launch two Flutter builds in the same checkout concurrently. Keep
`--concurrency=2` for unit/widgets and 1 for Golden. Plain Mobile offline
selection names its files explicitly, avoiding 369 skipped Live/visual cases.
Both 320/390 widths and large-text scales have distinct layout risks and remain
in Full; snapshots at different scroll positions are not duplicates.
Source PNG/SVG/font edits are application changes; generated QA failure images
are ignored. Git path detection preserves Unicode, both sides of renames and
deletions, and uses the branch merge base for committed changes.

Pending Mobile baselines are listed in
[`Farmer-Mobile/testing/GOLDEN_APPROVALS.md`](../Farmer-Mobile/testing/GOLDEN_APPROVALS.md)
with all 114 exact image names/hashes in the adjacent JSON. These requests do not
approve or update any baseline. Reuse their image review only while hashes match.

For Native, `integration_test/local_online_credit_test.dart` now runs the three
plans (SEASON_END, END_OF_MONTH, INSTALLMENTS) in one APK/build. It requires the
existing loopback API at emulator `10.0.2.2:50950`, a verified Local Farmer,
`LOCAL_DEMO_PASSWORD`, `LOCAL_PRODUCT`, `LOCAL_PACK`, an address, enough stock and
credit for three orders, and a dedicated cloned Local DB. It submits orders;
never point it at Dev. Record backend order plans/stock/holds before and after,
not only the success screen. Other cross-client Native stages retain their
coordinated Local harness; intercepted/Unit tests do not certify those stages.
`integration_test/local_debt_ui_test.dart` additionally accepts
`LOCAL_DEBT_STAGE=overdue`: the dedicated Local fixture has one 600,000 VND
overdue debt. That scenario verifies the overview, blocked credit option,
available full-payment option and route to repayment without submitting money.
The default allocation scenario keeps its original 3.6 million fixture.

The runner removes inherited Live/database/provider opt-in flags and cannot run
deployment, migration, seed, push or provider writes. Real DB regression requires
an explicitly verified loopback connection via its existing harness. Remote
Supabase upload/delete tests are BLOCKED under read-only access. Real AI needs
labelled images/model/provider; payment and SMS simulation prove Local flow only.

Reuse prior evidence only when the old source hash, complete intervening diff,
test assertions, fixture, environment and tested scope still agree. A newer
commit ID alone neither invalidates nor proves an old run. Invalidate changed
test cases and affected dependents, not unrelated suites. Keep FAIL/BLOCKED rows
visible; do not edit baselines, skip assertions, or merge partial retries into a
fictional full PASS.

Migration inspection is separate and strictly offline:

```powershell
python Backend-Agrisage/scripts/testing/migration_inventory.py --output .runlogs/dev-migrations.json
# With a current ID-only export obtained by a read-only DB query:
python Backend-Agrisage/scripts/testing/migration_inventory.py --observed .runlogs/dev-ids.txt --output .runlogs/dev-migrations.json
```

This compares the complete set, including newly inserted older timestamps;
`MAX(MigrationId)` is insufficient. A missing observation is BLOCKED. It neither
connects to nor changes any DB. A matching Local clone is not evidence about Dev.
