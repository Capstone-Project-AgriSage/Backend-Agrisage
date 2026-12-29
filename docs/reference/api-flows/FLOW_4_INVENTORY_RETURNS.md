# Flow L4 — Inventory, Stocktake, Returns and Refunds (owner: Teammate 4)

User-requested extension 2026-12-04: [physical lot packaging and explicit bag opening](../LOT_PACKAGING_INVENTORY.md).
Stock unit conversion alone does not prove sealed package availability. Lot classification and opening are audited,
versioned transactions against the same inventory balance; legacy packaging remains unverified.

## Replenishment extension — approved implementation scope (2026-11-02)

The inventory extension keeps one operational store and never posts stock from a recommendation.
Existing `alerts` adds OUT_OF_STOCK, search and category filters; stock-summary adds `hasSellableStock`
without changing `hasStock` (physical stock). LOW_STOCK remains sellable stock < configured minimum.
Store-product PUT accepts an optional nested `replenishment` object; omission preserves configuration.
The object contains enabled, method (MIN_MAX or DEMAND_BASED), targetStockLevelBase?,
leadTimeDays, safetyStockBase, targetCoverageDays, preferredSupplierId?, and fallbackMinStockLevelBase?.
An explicit null target clears the fixed target. Defaults: enabled=true, lead=7, safety=0, coverage=14.
Store-product responses also include `baseUnit` and `displayPackaging? {unitCode, conversionToBase}`,
using the same unit selection as stock-summary. Configuration displays stock thresholds in this management
unit and converts input back to exact whole base-unit quantities before PUT. All `*Base` request/response
quantities retain their existing meaning; unit metadata does not change historical stock or packaging conversions.
An unconfigured target is not invented when sales history is insufficient.

POST `/api/inventory/replenishment/{storeProductId}/preview` provides a read-only planning
preview for unsaved leadTimeDays (0–365), safetyStockBase (>=0), targetCoverageDays (1–90),
and fallbackMinStockLevelBase (nullable >=0). It requires STORE_PRODUCTS.UPDATE, uses the same
90 completed days, stock, pending receipts, seasonal targets and purchase rounding as planning,
and returns {item, orderThresholdBaseQuantity, generatedAt, fromDate, toDate}. Disabled planning
can be simulated without enabling it. No configuration, stock or documents are saved.
Optional `method` defaults to DEMAND_BASED for existing callers. MIN_MAX previews accept
`minStockLevelBase?` and `targetStockLevelBase?` (nonnegative, target >= minimum when both set),
and use those unsaved fixed thresholds instead of forcing a demand calculation. Seasonal rules
remain the first planning influence in both modes, using the highest target without summing it.
The management configuration recommends sales-based planning and automatically computes safety;
the owner sets supplier, lead days and extra coverage days. Fixed thresholds and sparse-history
fallbacks are explicit advanced settings. Existing stored settings change only on Save.

New GET `/api/inventory/replenishment/{suggestions|stockout|forecast|seasonal}` accepts search,
categoryId, storeProductId, priority, reason, dataStatus, historyDays (14–365, default 90),
horizonDays (1–90, default 30), page/pageSize and sortBy (priority|name|stockout|quantity), descending.
Response retains PagedResult fields, adding summary, generatedAt, fromDate, toDate and horizonDays.
Summary covers all filtered matches before paging, never a sum of quantities across different units.
Forecast uses completed Vietnam days, posted SALE less RETURN_IN and reversals of those movements;
adjustments, drafts and cancelled orders are excluded. At least 14 observed days and 3 sale days are
required for a forecast. Zero rate or insufficient history returns null stockout/forecast, not a fake date.
Exception: zero sellable stock is already known to be unavailable; daysOfStock=0 and stockout date=today
even when history is insufficient. This is a current stock fact, not a demand forecast.
Forecast is a simple historical average, not a claim of recovered unmet demand; missing availability
history is disclosed. Reservations are subtracted once in sellable stock. Draft receipts are not inbound.
Min-Max triggers below the stock minimum and replenishes up to the fixed target (or minimum
when no target is stored). Demand-based planning uses average sales × lead time + safety as
its reorder point, and average sales × (lead time + coverage) + safety as its target.
With insufficient sales history, the optional fallback minimum acts as both threshold and
regular target. Once history is sufficient, the demand-based calculation takes over.
Seasonal targets use max, never additive double counting. Positive shortages are rounded up
to the selected purchase packaging.
When a product has multiple ACTIVE purchase packagings, planning selects the one with the
largest conversion to base (ties by packaging ID). The packaging ID, purchase unit, rounded
quantity and estimated unit cost all refer to that same selection. For example, 1 carton =
10 boxes = 200 packets: a shortage of 870 packets suggests 5 cartons (1,000 packets).
Inactive, deleted and non-purchase packagings are excluded. Existing plan/receipt snapshots
retain their original packaging; selecting a carton never changes stock or physical lot counts.
Purchase-plan list `GET /api/inventory/purchase-plans` accepts optional `storeProductId` and
`pendingOnly` filters. Search matches plan number, supplier, product name, catalog SKU and store SKU.
`pendingOnly=true` includes COMMITTED, ORDERED and PARTIALLY_RECEIVED plans with an outstanding
line for the selected product (or any product when no ID is selected). It uses the same scope as
replenishment's pending quantity. Pagination and summaries apply after these filters.
The replenishment pending quantity links to this filtered list; historical/reversed receipts
do not hide the plan or count as received stock.
An enabled seasonal rule applies from `startsOn − prepareDays` through `endsOn`, inclusive.
Listed products below their effective target are marked `SEASONAL` and appear before ordinary shortage rows
in the default suggestions sort. Within the seasonal group, sort by the highest priority among active rules
for the product. The seasonal and suggestions views expose that level for shortage rows. Sales forecasts and stockout estimates use
the ordinary sales rate. The effective target is the greatest of the regular target and any applicable
seasonal stock targets. Omitted seasonal targets use the regular target.

Seasonal rules: GET/POST `/api/inventory/seasonal-rules`, GET/PUT `/{id}`, POST `/{id}/deactivate`.
Rule writes contain name, cropType, region?, startsOn, endsOn, prepareDays (0–90), and items
[{storeProductId, targetStockLevelBase?, priority? (HIGH|MEDIUM|LOW)}]. PUT also accepts isActive and version.
Existing items receive MEDIUM during migration. New items without a priority default to MEDIUM.
When an update omits `priority`, the stored level is kept for that item.
Existing rules keep their dates and products. The legacy `demand_factor` column is retained for existing
deployments and has no effect on suggestions, forecasts, or the API contract.
Dates are explicit per season/year; there is no automatic annual repetition. The inventory rules are
independent of the proposed credit crop-season APIs. The seasonal list supports search, isActive,
fromDate, toDate and paging; detail contains all items. Writes are audited, optimistic concurrency
prevents silently overwriting another operator. Only the current store's products are accepted.

Additional read reports: GET `/api/inventory/expiry-risk` (historyDays, withinDays, search, category, paging) and
GET `/api/reports/inventory-movement/export` (existing movement-report filters; xlsx attachment).
Expiry risk allocates expected sales FEFO across eligible free quantities; reserved quantities are not
predicted as free stock. Expired stock is at risk; held stock is disclosed separately. Insufficient history
means unknown risk for future expiry.

Permissions: replenishment reads use REPLENISHMENT.READ (owner/admin, delegable to Sales), seasonal
rules read/write use SEASONAL_RULES.READ/MANAGE (owner/admin, delegable); reports/export require
REPORTS.READ; ordinary stock alerts retain INVENTORY.READ. No public/Farmer/Delivery access.

## Seasonal product suggestions — F4.7, approved scope (2026-11-25, changed the same day: notification only)

Before a crop season the store is told which products are worth stocking, each with a reason and the data behind it.
The server alone decides this: data and rules choose what may be suggested and every number. There is **no AI call and
no screen where the store asks for a suggestion** (the first design used the AI; the user changed it to notifications
only). A suggestion changes nothing by itself: no stock, rule, store product, price or receipt. Table design:
`DATABASE_DESIGN.md` §35.25.

Decisions (lead and L4 owner with the user, 2026-11-25):
- Permissions are the seasonal-rule ones: SEASONAL_RULES.READ lists and reads suggestions, SEASONAL_RULES.MANAGE
  receives the reminders. No new permission.
- Products the store does not carry yet are suggested too, only through an approved `disease_products` link for the
  crop. They come back with `inStore=false` and no quantity; the store adds them with the existing
  `POST /api/store-products`.
- Every run and its items are saved, so the dashboard and the product management page can show them.
- Only a background reminder prepares suggestions (one per upcoming season) and notifies; the store reads them on the
  dashboard and the product management page and from the notification.
- 2026-11-26 (the lead's "step 2", with the user): from a suggestion the owner opens the seasonal-rule form filled in by
  the server (`rule-draft`, rule 6) and saves it with the existing `POST /api/inventory/seasonal-rules`; the server never
  saves a rule by itself. A season an active rule covers is reported as `coveringRule` and left off the web notices
  (rule 7). The draft is prepared when read.

| Method | Route | Permission | Body / query | Response |
|---|---|---|---|---|
| GET | `/api/inventory/seasonal-suggestions` | SEASONAL_RULES.READ | `page, pageSize, cropType?, fromDate?, toDate?` (earliest season start first) | `200 SeasonalSuggestionPage` |
| GET | `/api/inventory/seasonal-suggestions/{id}` | SEASONAL_RULES.READ | — | `200 SeasonalSuggestionResponse` |
| GET | `/api/inventory/seasonal-suggestions/{id}/rule-draft` | SEASONAL_RULES.MANAGE | — | `200 SeasonalRuleDraftResponse` (nothing saved) |

Roles: `Operate` (ADMIN, STORE_OWNER, SALES_STAFF) with the permission above; a Sale member has it only when the
owner delegates it; no Farmer or Delivery access. No endpoint creates, changes or decides a run. The rule draft needs
SEASONAL_RULES.MANAGE, the permission that saves the rule.

- `SeasonalSuggestionResponse`: `id, cropType, cropName, region, startsOn, endsOn, prepareDays, comparedFrom,
  comparedTo, candidateCount, seasonalRuleId?, createdAt, items[], coveringRule? {id, name}`. Item: `id, rank, productId, storeProductId?,
  inStore, sku, productName, baseUnit, group (FERTILIZER|CROP_PROTECTION|SEED|OTHER), confidence (HIGH|MEDIUM|LOW),
  reason, evidence[] {kind, text}, soldLastSeasonBase?, sellableBase?, suggestedTargetBase?, orderByDate?`.
  Evidence kinds: SALES, LINK, DIAGNOSIS, ADVISORY, RULE, STOCK.
- `SeasonalSuggestionPage`: the usual paged shape of list rows `id, cropType, cropName, startsOn, endsOn, itemCount,
  createdAt, coveringRule? {id, name}`.
- `SeasonalRuleDraftResponse`: `suggestionId, name, cropType, cropName, region?, startsOn, endsOn, prepareDays,
  coveringRule? {id, name}, items[] {storeProductId, sku, productName, baseUnit, targetStockLevelBase?},
  skipped[] {productId, sku, productName, reason (NOT_CARRIED)}`. The body of `POST /api/inventory/seasonal-rules` is
  made from it as the owner edits it.

Rules:
1. History window: the same calendar days in the latest year whose window ended before today (29 Feb reads as
   28 Feb). Sold quantities follow the replenishment forecast: posted SALE less RETURN_IN and their reversals.
2. Candidates (deterministic, at most 200): the Store's active, sellable products with at least one signal (sold in
   the history window, an approved link for an active problem of the crop, advised for the crop in the last 365 days,
   an item of a seasonal rule of the crop in the last two years); and up to 50 active catalog products the Store does
   not carry that have an approved link for the crop. A crop-protection product (one with an active ingredient or a
   PROTECTION link for any crop) is eligible only with an approved link for this crop. Candidates are ordered by a
   fixed score (sales, links, problem cases in the history window, advice, rules); the top 20 with a signal are kept.
   Reasons and evidence texts are written by the server.
3. Numbers come from the server: `suggestedTargetBase` uses the replenishment rules (`ReplenishmentMath`: daily demand
   of the history window when it has ≥ 14 observed days and ≥ 3 sale days, the product's lead time, coverage, safety
   and minimum); null when the history is sparse or the Store does not carry the product. `orderByDate` =
   `startsOn − prepareDays − lead time` (7 days for a product not carried).
4. Reminders (background task, hourly, one instance at a time): upcoming seasons come from last year's seasonal rules
   of the Store (the same dates this year) and from open crop seasons (order window start → day before harvest start).
   A season is upcoming when it starts within 30 days and no active seasonal rule of the same crop overlaps it (for a
   crop season: and it has no linked rule). At 30 days the server makes one run per season and notifies the
   holders of SEASONAL_RULES.MANAGE (`SEASONAL_SUGGESTION_READY`, entity `SEASONAL_SUGGESTION_RUN`); at 14 days,
   while still no rule covers it, it sends one more notice for the same run. Each notice is sent once; nothing else
   is created.
5. Audit: `SEASONAL_SUGGESTION_CREATED`.
6. Rule draft (`GET …/{id}/rule-draft`, nothing saved): name `Vụ {crop name} {startsOn} – {endsOn}` (dd/MM/yyyy), the
   run's crop code, region, days and preparation days. Lines: the suggested products the Store carries now, in rank
   order, with `suggestedTargetBase` as an editable stock target. The owner can clear the target to use
   regular replenishment settings. Products not carried are listed in `skipped` (NOT_CARRIED).
7. Covered season: an active seasonal rule of the same crop whose days overlap the run's season (the reminder's test in
   rule 4). List rows, the detail and the draft return it as `coveringRule`; the web shows only uncovered seasons and,
   when the draft is already covered, says so instead of opening the form.

Errors: `400` validation, `403` rule draft without SEASONAL_RULES.MANAGE, `404` run not in this Store.

Must prove (F4.7): history-window dates (leap day), eligibility (crop protection without a link for the crop is never
suggested; products not carried only through an approved link), null quantity on sparse history, reminders (upcoming
detection, one scheduled run per season, each notice once, none when a rule exists), permission map and roles, no
endpoint that creates or changes a run, migration review; rule draft (carried lines and targets, skipped products,
optional target, covering rule, MANAGE only, nothing saved).

Version 2.0 — 2026-10-03. Conventions, shared shapes, interfaces and ownership rules: [README.md](README.md).
Sources: `DATABASE_DESIGN.md` §21–29, §52–54, §7.1, §7.5, §VIII, §XXI–XXII, §35.8–35.11, §35.17–35.19, §35.24;
`BUSINESS_RULES.md` rules 10, 30–33, 52–58.

Inventory is the mentor's main focus. L4 owns everything that changes or explains stock outside a sale: receiving
(already built: suppliers, goods receipts, lots, stock movements), Excel import, stock overview and alerts,
stocktake and manual adjustments, stock card and inventory reports, and the way back — returns and refunds.
The sale itself (FEFO reservation, SALE movement) belongs to L1/L2.

Already on `main` and now maintained by L4: `/api/suppliers`, `/api/goods-receipts` (prepare, submit and review
receipts, `GR-` numbers), `GET /api/inventory/lots`, `GET /api/inventory/lots/{id}`,
`POST /api/inventory/lots/{id}/status`, `GET /api/inventory/stock-movements` (+ `/{id}`). Movement search accepts
`movementNumber` before paging. The list returns `summary` with posted, reversed and unposted counts
across matching results. List and detail include the source document and operator. Minimum stock levels are
set on store products (`/api/store-products`, field `minStockLevelBase`).

---

## 1. Demo script

Purchase plans use `DRAFT → COMMITTED → ORDERED → PARTIALLY_RECEIVED → COMPLETED`.
Staff can create and edit drafts. Only the Store Owner can commit a plan (`POST /api/inventory/purchase-plans/{id}/commit`),
confirm the order or reschedule (`POST /{id}/order`), and cancel (`POST /{id}/cancel`). Creating or updating a draft with
`commit: true` saves and commits it atomically. Commit and order do not post stock or debt. Replenishment deducts the
remaining quantity on committed and open plans and still highlights deliveries that may arrive too late. Only posted
receipts count as received. Reversals and supplier returns for replacement reopen the corresponding quantities.

| # | Step (screen) | API | Effect |
|---|---|---|---|
| 1 | Download the template, fill it, preview, import | `GET /api/goods-receipts/import-template`, `POST /import/preview`, `POST /import` | DRAFT receipt with validated lines |
| 2 | Confirm receipt or route exceptions to the Store Owner | `POST /api/goods-receipts/{id}/submit`, `POST /api/goods-receipts/{id}/confirm` | CONFIRMED and posted, or PENDING_APPROVAL before posting |
| 3 | Stock overview and alerts | `GET /api/inventory/stock-summary`, `GET /api/inventory/alerts` | low stock, expiring and expired lots |
| 4 | Automatically expire lots | OperationsWorker (`BackgroundJobs.ExpireLots=true`, every 600 seconds) | ACTIVE lots past their recorded expiry become EXPIRED; no owner action |
| 5 | Write off expired / damaged goods | `POST /api/inventory/adjustments` | ADJUSTMENT_OUT at average cost |
| 6 | Stocktake: create, count, a sale happens meanwhile, refresh stale lines, complete | `/api/stocktakes…` | ADJUSTMENT_IN / OUT for the differences |
| 7 | Stock card of one product and the period report | `GET /api/inventory/stock-card`, `GET /api/reports/inventory-movement` | opening + every movement = closing |
| 8 | A farmer returns goods: request → approve → receive → inspect → settle | `/api/returns…` | RETURN_IN into the original lot, debt reduced first |
| 9 | Refund the paid remainder; refund a cancelled order | `/api/returns/{id}/refunds…`, `/api/orders/{id}/refunds…` | refunds COMPLETED, payment (PARTIALLY_)REFUNDED |

---

## 2. Tasks

| Task | Content | Depends on | Delivers to |
|---|---|---|---|
| F4.1 | **New** stock summary, alerts, expire-due | — | everyone (stock screens) |
| F4.2 | Stocktake and manual adjustments | — | F2.6 (incident adjustments, decision D5) |
| F4.3 | **New** goods receipt import from Excel — **done by the lead** (2026-10-03), L4 maintains it | — | — |
| F4.4 | Sales returns | fulfilled orders (tests build them through Domain; end-to-end after M2), F3.5 `IDebtReturnPosting` (temporary: applies 0) | F4.5 |
| F4.5 | Refunds of returns and of cancelled orders, payment refunded status, proof-photo delete guard | F4.4, F1.6 | — |
| F4.6 | **New** stock card, inventory movement and valuation reports | — | — |

---

## 3. F4.1 — Stock summary, alerts and expired lots (new)

| Method | Route | Roles | Query / body | Response |
|---|---|---|---|---|
| GET | `/api/inventory/stock-summary` | Operate | `search` (SKU, name), `categoryId`, `lowStockOnly`, `hasStock`, paging | `200 PagedResult<StockSummaryItem>` |
| GET | `/api/inventory/alerts` | Operate | `type` = `EXPIRING` \| `EXPIRED` \| `LOW_STOCK` (omit = all), `withinDays` (1–365, default 30), paging | `200 PagedResult<InventoryAlertItem>` |
| POST | `/api/inventory/lots/expire-due` | Manage | — | `200 { expiredLotCount, lots: [ { id, lotNumber, expiryDate } ] }` |

`StockSummaryItem` (one row per store product):

```json
{
  "storeProductId": "uuid", "sku": "SKU-001", "productName": "…", "baseUnit": "KG",
  "onHandBaseQuantity": 500, "reservedBaseQuantity": 125, "availableBaseQuantity": 375,
  "sellableAvailableBaseQuantity": 300,
  "stockValue": 52500000.00,
  "minStockLevelBase": 400, "isLowStock": true,
  "nearestExpiryDate": "2027-01-31", "lotCount": 3
}
```

- `sellableAvailableBaseQuantity` counts only ACTIVE, not expired lots (what can still be reserved).
- `isLowStock` = `minStockLevelBase` is set and `sellableAvailableBaseQuantity` < it.
- `stockValue` = Σ inventory value of the product's lots; `nearestExpiryDate` among sellable lots with stock.

`InventoryAlertItem`: `type, storeProductId, sku, productName, inventoryLotId | null, lotNumber | null,
expiryDate | null, daysToExpiry | null, lotStatus | null, onHandBaseQuantity, reservedBaseQuantity,
minStockLevelBase | null`.

- EXPIRING: lots with on hand > 0 and expiry in [today, today + `withinDays`] (Vietnam days).
- EXPIRED: lots with on hand > 0 and expiry < today, whatever their status — stock to write off with an
  adjustment (reason EXPIRED) or to move off a reservation.
- LOW_STOCK: store products as defined above (lot fields null).
- `expire-due` marks every ACTIVE lot whose expiry < today as EXPIRED, in one transaction (decision F-D6). Every
  reservation/sale check already refuses expired lots by date, so the endpoint only aligns the status for screens
  and reports; a reservation on such a lot must be moved (pickup with another lot, delivery `ChangeLots`).

### 3.1 Lot trace (2026-12-29)

| Method | Route | Roles | Query | Response |
|---|---|---|---|---|
| GET | `/api/inventory/lots/{id}/trace` | Operate + INVENTORY.READ + ORDERS.READ | `holdingOnly?`, `page`, `pageSize` | `200 LotTraceResponse` |

Answers "where did this lot come from, who has it now" when a supplier or a customer reports a bad lot. Read only, from the
stock ledger; base units. `LotTraceResponse`: `lot` (`InventoryLotResponse`), `baseUnit`, `totals`, `receipts[]` (receipt,
supplier with phone, quantity left by that receipt), `orders` (paged, newest first: order, customer snapshot with phone,
`issued`, `returned`, `inDelivery`, `withCustomer`).

- `onHand = received − issued + restocked + adjusted + unrecorded`. `unrecorded` is stock entered without a movement.
- `withCustomers = issued − restocked − writtenOffReturns − inDelivery`: goods taken back without going into stock again
  (STORE_FAULT) and goods still on the truck are not with a customer.
- `holdingOnly=true` keeps the orders with `withCustomer > 0`. `totals` always cover the whole lot.
- 403 without ORDERS.READ, because the answer names customers. 404 for a lot of another store. Blocking the lot stays
  `POST /lots/{id}/status`.

---

## 4. F4.2 — Stocktake and manual adjustments

### Manual adjustment approval (2026-12-10)

`POST /api/inventory/adjustments` accepts operators with `STOCK_ADJUSTMENTS.CREATE` and creates a
pending DRAFT movement, without changing stock. Optional line fields `wholePackageCount` and
`looseBaseQuantity` describe the counted physical stock. The server snapshots the balance version,
quantity and packaging in the draft item's note (compact JSON, max 500 characters).
`GET /api/inventory/adjustments?inventoryLotId=&search=&status=&page=&pageSize=` lists these requests;
search matches request number, product name, lot number or requester name, and status accepts
`PENDING_APPROVAL`, `APPROVED` or `REJECTED`. Filters apply before pagination. The response adds
`summary { pendingApproval, approved, rejected }` counting all matching requests across all pages.
`GET /{id}`
returns requester, snapshots and decision. Only STORE_OWNER/ADMIN may `POST /{id}/approve` or
`POST /{id}/reject` with `{ note }` (max 150 characters, required for rejection).
Approval locks store and balances, rejects stale snapshots, rechecks reserved quantities and posts the
existing draft exactly once. Rejection cancels it without stock changes. Decisions are audited.
The existing `201 StockMovementResponse` creation shape is retained; status is now DRAFT.
`SHRINKAGE` records loss during retail sales. Optional `evidenceImageUrl` is uploaded through
`POST /api/files/stock-adjustment-proofs` (JPEG/PNG/WebP, up to 5 MB) and retained with the immutable
submission audit; attached proof photos cannot be deleted. `expectedQuantity` rejects a stale form.

`GET /api/inventory/packaging/open-plan?storeProductId=&quantityBase=` plans the additional whole
packages needed to make the requested total loose quantity available during counter sales. Selection is FEFO over active,
unexpired, confirmed lots. `POST` to the same route accepts `{ storeProductId, quantityBase,
wholeQuantityBase, operationKey, reason, lines }`; lines contain `lotId`, `lotNumber`, `expiryDate`,
`packageCount`, `version` from the preview. Whole-package demand in the same cart is protected.
The server locks and recomputes the plan, rejects stale previews, and opens all selected packages
atomically. Opening changes physical packaging only, preserving total stock and cost.

### 4.1 Stocktake

| Method | Route | Roles | Body | Response |
|---|---|---|---|---|
| POST | `/api/stocktakes` | Operate | `CreateStocktakeRequest` | `201 StocktakeResponse` (DRAFT with snapshot lines) |
| GET | `/api/stocktakes` | Operate | query: `status`, `fromDate`, `toDate`, `search`, paging | `200 PagedResult<StocktakeListItem>` |
| GET | `/api/stocktakes/{id}` | Operate | query: `onlyDifferences`, `onlyUncounted` | `200 StocktakeResponse` |
| POST | `/api/stocktakes/{id}/start` | Operate | — | `200 StocktakeResponse` (IN_PROGRESS) |
| POST | `/api/stocktakes/{id}/items` | Operate + STOCKTAKES.UPDATE | `{ inventoryLotId }` | `200 StocktakeResponse` (add an existing store lot while counting) |
| PUT | `/api/stocktakes/{id}/counts` | Operate | `{ counts: [ { itemId, countedQuantity, unitCost?, reasonCode?, note? } ] }` | `200 StocktakeResponse` |
| POST | `/api/stocktakes/{id}/refresh-stale` | Operate | — | `200 StocktakeResponse` (stale lines re-snapshotted, their counts cleared) |
| POST | `/api/stocktakes/{id}/submit` | Operate + STOCKTAKES.UPDATE | — | `200 StocktakeResponse` (PENDING_APPROVAL; counts locked, stock unchanged) |
| POST | `/api/stocktakes/{id}/request-recount` | Owner/Admin + STOCKTAKES.COMPLETE | `{ reason? }` | `200 StocktakeResponse` (RECOUNT_REQUIRED; previous results audited, new snapshots, counts cleared) |
| POST | `/api/stocktakes/{id}/complete` | Owner/Admin + STOCKTAKES.COMPLETE | — | `200 StocktakeResponse` (APPROVED; pending sheets only) |
| POST | `/api/stocktakes/{id}/cancel` | Operate | `{ reason? }` | `200 StocktakeResponse` |
| DELETE | `/api/stocktakes/{id}` | Operate | — | `204` (DRAFT only) |

`CreateStocktakeRequest`: `{ storeProductIds?: uuid[], includeEmptyLots: false, note? }` — no
`storeProductIds` = every store product. One line per lot in scope with `system_quantity_snapshot` =
current on hand and `unit_cost_snapshot` = current average cost (null when on hand = 0). Number `ST-yyyyMMdd-NNNN`.

Rules:
- Creation also accepts `categoryId` (including descendants, mutually exclusive with product IDs),
  `reason`, `assignedTo` and `blindCounting`. Start refreshes the scope and snapshots under lot locks.
  A lot already being counted or awaiting approval cannot enter another active sheet.
  Assigned staff perform counting and submission. Managers may oversee the lifecycle.
  In blind mode, stock quantities, costs and discrepancies are masked until all counts are saved.
  Saved blind counts are locked. Reasons and required cost can be completed after reveal before submission.
- BR-01–BR-05 (2026-12-01): an owner may create/count/approve the same sheet. Staff may count and
  submit, but cannot approve (including delegated completion permission). Pending sheets are read-only;
  owner-requested recount re-snapshots the whole sheet, saves previous results to audit and requires
  Start → Count → Submit again. Approval is terminal and posts adjustments once, atomically.
  Approved sheets cannot be edited, cancelled, deleted, recounted or approved again. `completedBy/At`
  remain the approval actor/time; `recountReason` exposes the latest request to counters.
- `countedQuantity` ≥ 0, base units. `difference = counted − snapshot`,
  `differenceCostValue = difference × unitCostSnapshot` (design §35.8).
- A line with a positive difference and no unit cost snapshot needs `unitCost` in the count (422 at
  completion otherwise). On a later positive count for the same empty snapshot, omitting `unitCost` keeps the saved cost.
- `reasonCode`: `DAMAGED | EXPIRED | LOST | STOCKTAKE_DIFFERENCE | MANUAL_CORRECTION | OTHER`; required when
  the difference ≠ 0.
- **Stale line (decision C-D6, exact rule since 2026-11-16, design §35.24):** the line's lot has more stock
  movement items (movement POSTED or REVERSED) with `posted_at` <= `counted_at` than `snapshot_movement_count`,
  the count seen with the snapshot. So the lot moved between the snapshot and the count; this also catches
  movements that cancel each other out and a movement that committed just after the snapshot. A movement in the
  snapshot or an ordinary movement after the count does not make the line stale. An adjustment posted by a different
  stocktake after the count makes the line stale too, so two sheets cannot post the same physical discrepancy.
  Counting right after a receipt or sale needs no wait. `GET` marks stale lines `isStale: true`. `refresh-stale` re-snapshots
  only those lines (lock the balance `FOR SHARE`, take `snapshot_at`, read the movement count, then on hand and
  average cost) through `Stocktake.RefreshItem` and clears their count, so staff recount just those lots — never
  the whole stocktake — and may do it at once.
- Creating previews the lot scope. Start locks the balances (in lot ID order), re-evaluates the scope and
  records the authoritative book quantity, snapshot time, movement count and cost. Starting a recount
  resnapshots the existing lines, including any warehouse lots added during the previous count.
- Complete (one transaction): every line counted (§35.8); lock lot balances; refuse (422, listing the lots) if
  any line is stale; one ADJUSTMENT_IN movement (`ReceiveStock` at the snapshot/entered cost) and one
  ADJUSTMENT_OUT movement (`IssueUnreserved` at average cost), both linked by `stocktake_id`; a decrease below
  the lot's reserved quantity is refused (422) — the reservation must be moved first. A counted lot stays counted
  (2026-12-25): a shortage leaves the loose stock first and opens packages for the rest; a surplus is added as whole packages
  plus a remainder smaller than one package, the form in which staff enter the count.
- Lots that physically exist but are not in the system are not created by a stocktake (use a goods
  receipt).

`StocktakeListItem`: `id, stocktakeNumber, status, lineCount, countedCount, differenceCount, createdBy, createdAt,
completedAt`.

`StocktakeResponse`: `id, stocktakeNumber, status, note, createdBy, createdAt, startedBy, startedAt,
completedBy, completedAt, totals {lines, counted, withDifference, differenceCostValue},
movements [{id, movementNumber, movementType}], items [{id, inventoryLotId, sku, productName, lotNumber,
expiryDate, systemQuantitySnapshot, snapshotAt, countedQuantity, differenceQuantity, unitCostSnapshot,
differenceCostValue, reasonCode, note, countedBy, countedAt, isStale}]`.

### 4.2 Manual stock adjustment

| Method | Route | Roles | Body | Response |
|---|---|---|---|---|
| POST | `/api/inventory/adjustments` | Manage | `StockAdjustmentRequest` | `201 StockMovementResponse` (existing shape) |

```json
{
  "reasonCode": "DAMAGED | EXPIRED | LOST | MANUAL_CORRECTION | OTHER",
  "note": "string, required, ≤1000",
  "lines": [ { "inventoryLotId": "uuid", "quantityDeltaBase": -5, "unitCost": null } ]
}
```

- One movement per request: all deltas positive → ADJUSTMENT_IN, all negative → ADJUSTMENT_OUT (mixed → 400).
- Positive delta at `unitCost` or, when null, the lot's current average cost (lot with zero stock needs
  `unitCost`); negative delta at average cost, never below the reserved quantity.
- This is how a delivery incident that destroys goods is posted (decision D5); L2's F2.6 links the returned
  movement id when resolving the incident.

---

## 5. F4.3 — Goods receipt import from Excel (`Operate`) — done

Return/replacement tracking (user-approved, 2026-12-07):
- Unified Excel: `GET /api/goods-receipts/returns/{returnId}/order-excel` (GOODS_RECEIPTS.READ) exports outstanding
  replacement quantities using the same workbook writer/sheets/16 receiving columns as purchase orders and
  receipt templates. Read-only source fields: replacement request UUID/number and original receipt number.
  `ReceiptImportRequest.replacementReturnId` is an optional constraint; the workbook resolves it automatically.
  Preview/import validate supplier, original identity, outstanding accepted quantities and active-store ownership.
  Imported deliveries create a new Excel receipt with the same immutable origin as manual replacement receipts;
  confirmation automatically fulfils the request once. Export/preview do not create receipts or update stock.
- Updated receiving flow: `POST /api/goods-receipts/returns/{returnId}/receipts` (GOODS_RECEIPTS.CREATE)
  accepts `{operationKey}` and creates/reuses an editable new receipt for the outstanding request, with the
  original supplier and immutable REPLACEMENT_RECEIPT_CREATED origin. Detail exposes `replacementReturnId`,
  `originalReceiptId`, `originalReceiptNumber` and grouped outstanding product suggestions. Staff enter actual
  lots/quality on this new receipt. Confirmation automatically allocates only accepted quantities to the original
  request in the same stock transaction; excess/wrong supplier/product fails atomically. Partial deliveries can
  create further receipts. No manual search/link step is required. Existing explicit links remain readable.
- `GET /api/goods-receipts/returns` (Operate, GOODS_RECEIPTS.READ) lists actual supplier stock returns and
  rejected-goods handling events, with supplier/original receipt, per-line returned/requested/delivered/remaining
  base quantities and purchase-unit snapshots. Filter `search`, `status`, `supplierId`, `page`, `pageSize`;
  summary counts WAITING, PARTIAL, COMPLETED use the search/supplier scope before status/paging. RETURNED means
  a return without replacement. Stock status remains independent from replacement progress.
- `POST /api/goods-receipts/returns/{returnId}/link-receipt` (Manage, GOODS_RECEIPTS.CONFIRM) accepts
  `{receiptId, operationKey, lines:[{returnReceiptItemId, receiptItemId, baseQuantity}]}`. It links already
  confirmed accepted goods of the same supplier/product, confirmed on/after the return, to outstanding demand.
  The server bounds each return line and source accepted quantity across all allocations, excluding supplier
  returns. Store + receipt locks, append-only REPLACEMENT_RECEIPT_LINKED audit and replay marker are atomic.
  Linking creates no stock movement/value/plan change; the new receipt already posted these once. Allocated
  source goods cannot subsequently be returned/reversed. No automatic inference from unrelated receipts.
  Tracking uses existing immutable return/handling audits and movements; no schema migration.
- Receipt list adds `pendingRejected` purchase-unit quantities, `replacementStatus`, `replacementRemaining`.
  Receipt detail items add `replacementAllocatedBaseQuantity` so subsequent stock corrections respect linked
  accepted quantities. The receipt stays CONFIRMED while replacement progress changes independently.

Stocked-goods supplier returns (`POST /api/goods-receipts/{id}/supplier-returns`) accept optional
`expectedOn` (ISO date) only with `resolution: REPLACEMENT`, not before today. It is recorded in the
immutable correction audit and replay identity. Quantities remain base units; the UI converts purchase
packages before posting. The date does not itself create a receipt or change stock. Full receipt reversal
accepts no replacement date and retains the existing stock/dependency checks under the transaction locks.

Receiving quality (2026-12-07): each lot is one line. `receivedQuantity` is physical delivery,
`rejectedQuantity` (default 0 for existing clients/files) is pending supplier handling, and
`acceptedQuantity = receivedQuantity - rejectedQuantity`. Require 0 <= rejected <= received.
`qualityNote` records the defect. Only accepted quantities post stock, contribute receipt value,
and advance the purchase plan. Rejected goods are recorded on the receipt outside sellable stock.
Excel appends `SL lỗi / hỏng`, `Ghi chú chất lượng`, `SL đạt` after existing columns; the accepted
column is advisory and recalculated by the server. Legacy files treat omitted rejected quantities as zero.
New templates label the physical count `Thực nhận (gồm hàng lỗi)` so earlier servers reject the
new format rather than silently importing defective quantities. Deploy the quality migration and backend first.

`POST /api/goods-receipts/{id}/rejected-returns` (`GOODS_RECEIPTS.UPDATE`, Operate roles) handles
only rejected goods from a confirmed receipt. Body: `{operationKey, reason, resolution: RETURN|REPLACEMENT,
lines: [{receiptItemId, quantity}]}`. Quantity is in the original purchase packaging (e.g. bags), not base units.
Optional `expectedOn` (yyyy-MM-dd) schedules replacement delivery, only for REPLACEMENT and not before today.
It is persisted with the resolution and lines in the immutable handling audit event and in replay identity.
Bound each quantity by `pendingRejectedQuantity = rejectedQuantity - returnedRejectedQuantity`.
RETURN returns defects without replacement; REPLACEMENT additionally increments replacementRequestedQuantity.
Both increment returnedRejectedQuantity. This explicit post-confirmation resolution preserves quality facts,
accepted quantity/value, stock and purchase-plan progress, creates no stock movement and changes no debt.
It holds the store/receipt locks, records an audit event and replay marker atomically and returns GoodsReceiptResponse.

Approved purchase orders can be downloaded via `GET /api/inventory/purchase-plans/{id}/order-excel`
(`REPLENISHMENT.READ`, active store only). Allowed statuses: COMMITTED, ORDERED, PARTIALLY_RECEIVED,
COMPLETED, CLOSED_SHORT; other statuses return 409. The workbook includes the plan number, supplier,
creator, approval date, expected receipt date, original ordered quantities, purchase packaging and conversion,
estimated prices/totals and note. The same workbook includes an editable receiving sheet and receipt header; suppliers fill actual quantities, costs, lots and delivery details before staff import it. Downloading does not change the plan or post inventory.

Purchase order exports and unplanned receipt templates use one shared workbook writer and reader.
Canonical sheets: `Thông tin đơn hàng`, `Nhập hàng`, `Sản phẩm`, `Hướng dẫn`. The header contains the active
store name, plan number and supplier, order/expected dates plus editable delivery date/time, invoice number/date,
delivery reference and note. The line headers (row 5, data from row 6) are identical in both downloads:
`Mã sản phẩm`, `Tên sản phẩm`, `Quy cách nhập`, `SL đặt`, `Giá đặt (đ)`, `Đã nhận`, `Còn lại`,
`Số lượng nhận`, `Giá nhập thực tế (đ)`, `Số lô`, `NSX`, `HSD`, `Thành tiền thực nhận (đ)`.
Grey cells are reference data; yellow cells are delivery inputs. Each lot occupies a separate row. Leave
unreceived rows blank. Calculated line totals and all order/reference quantities, prices and names are ignored
on import; the server resolves identifiers, product rules and the current plan from the active-store database.
Over-plan cumulative quantities and higher actual prices retain the existing approval behavior, never silently
post stock. A later delivery uses the same workbook with new actual rows and a distinct delivery reference.
The same supplier invoice may span deliveries. A nonblank delivery reference is unique per supplier among active
receipts, even if its invoice number changes. Without a delivery reference, the supplier invoice identifies the receipt. Retrying the same file returns the existing receipt instead of creating another document.

`GET /api/goods-receipts/import-template` accepts optional `supplierId` and `purchasePlanId` query parameters.
The planned template requires purchase-plan read permission and an open plan. It includes current received and
remaining quantities and original approved order quantities/prices. `GET .../order-excel` uses the same layout.
Nonblank workbook header values take precedence over fallback form values. Dates accept native Excel dates,
yyyy-MM-dd or dd/MM/yyyy; times use HH:mm in Vietnam (UTC+7), normalized to UTC before persistence.
A nonblank workbook plan number resolves the plan and supplier in the active store; mismatched form selections
are rejected. An unplanned workbook resolves a unique supplier name or accepts the legacy form supplier ID.
Preview returns the effective `header`, `supplierName`, `planNumber`; import revalidates everything under the
store write lock. Legacy `Thông tin phiếu nhập`, English `Receipt` and earlier Vietnamese column names remain
readable. Missing/invalid headers return validation errors rather than changing receiving mode silently.

Preview rows include `errors` for blocking data problems and `approvalReasons` for valid rows that may need
Store Owner review. Preview uses a single snapshot. Import revalidates the uploaded data under the store lock.
Receipt submission uses the same approval rules for Excel and manual receipts and recalculates the available quantities
under the store and receipt locks before posting.

Manual and Excel receipts start as `DRAFT`. `POST /api/goods-receipts/{id}/submit` requires
`GOODS_RECEIPTS.UPDATE`. It returns `CONFIRMED` when the operator also has `GOODS_RECEIPTS.CONFIRM`
and the receipt is eligible for direct posting. It returns `PENDING_APPROVAL` for exceptions,
including unplanned receipts submitted by staff and legacy unplanned receipts with an unknown creator.
Only the Store Owner with `GOODS_RECEIPTS.CONFIRM` can call `/confirm` or `/reject` for pending receipts.
Rejection requires a reason up to 1000 characters and allows edits and resubmission. The receipt detail
includes `approvalHistory`. An editable receipt linked to an open purchase plan also includes `plannedItems`
for outstanding products without an actual receipt line. Operators record the received quantities and lot data
through the existing add-item action. See [purchase planning](../INVENTORY_WRITE_AND_PURCHASE_PLANNING.md) for the posting rules.

Implemented by the lead (2026-10-03, decision F-D7); L4 maintains it. Design §22 "Excel workflow": template →
upload → parse → preview → validate → correct → DRAFT receipt → submit → Store Owner decision.

| Method | Route | Body | Response |
|---|---|---|---|
| GET | `/api/goods-receipts/import-template` | — | `200` xlsx file (`AgriSage-goods-receipt-template.xlsx`) |
| POST | `/api/goods-receipts/import/preview` | multipart: `file` + `ReceiptImportRequest` fields | `200 ReceiptImportPreviewResponse` (nothing saved) |
| POST | `/api/goods-receipts/import` | multipart: `file` + `ReceiptImportRequest` fields | `201 GoodsReceiptResponse` (DRAFT, existing shape) |

Multipart form: `file` (.xlsx, ≤ 2 MB, ≤ 500 data rows) and the header fields of `ReceiptImportRequest`:
`supplierId` (optional when resolved from the workbook), `receivedAt?`, `supplierInvoiceNumber?` (≤ 100), `supplierInvoiceDate?` (`yyyy-MM-dd`),
`note?` (≤ 1000), `idempotencyKey` (nonempty UUID, required only on import; retained across retries of that receipt session).
Deploy the FE and BE import changes together: import requests without this key return **400**.
Header rules = manual draft (supplier of the store and ACTIVE, received time not in the future).
Preview and import use the `upload` rate limit (30 requests/min per client).

**Template** (generated per store):
- `Thông tin đơn hàng` is the opening sheet. Reference data is locked; delivery fields and the unplanned
  supplier name are yellow editable cells. Header matching uses labels rather than fixed row positions.
- Receipt exports follow the supplied green/amber four-sheet design (Calibri, compact column widths), with
  four groups above the receiving headers: product, plan, actual delivery, quality/results. This styling is
  local to receipt workbooks and does not change other inventory reports.
- `Nhập hàng` retains all 16 columns including quality fields, header row 5, first data row 6. Names and order values
  are grey/green reference cells; receipt quantity/cost/lot/manufacture/expiry fields are yellow. SKU and packaging
  cells on extra rows remain editable for splitting lots. Line totals are protected formulas and ignored by the
  server. Unplanned templates have the same columns, with SKU/packaging inputs and catalogue name lookups.
- `Sản phẩm` lists active purchase packagings (up to 5,000) with SKU, name, packaging, barcode, conversion,
  base unit and lot/expiry requirements. Dropdowns reference named ranges, never long inline lists.
- `Hướng dẫn` explains delivery fields, quantities/prices per purchase packaging, lot/date rules, partial
  deliveries, duplicate document checks and the existing DRAFT → submit → confirmation/approval workflow.
  Isolated examples on this sheet are never imported.

Legacy templates retain their original seven-column or planned ten/twelve-column layouts. The reader maps
columns by name, including the old Vietnamese and English aliases; callers can still supply missing headers
through the existing multipart fields. Print-only order files without actual receiving columns cannot be imported.

Reader prefers `Nhập hàng`, then legacy `Receipt`, then the first sheet. Finds the first complete header within rows
1–10. Vietnamese/English names, including unaccented Vietnamese, match ignoring case and punctuation. Legacy English
row-1 templates still work. Unknown columns and empty rows are ignored. Canonical API error column keys remain:

| Column | Required | Meaning |
|---|---|---|
| `SKU` | yes | store SKU (matched first), otherwise the product SKU; case-insensitive |
| `Packaging` | yes | barcode, packaging name, unit name or unit code of a packaging of that product (case-insensitive); when several match, the single ACTIVE purchase packaging among them is taken; it must be an ACTIVE **purchase** packaging |
| `Quantity` | yes | whole packaging units ≥ 1 |
| `UnitCost` | yes | per packaging, ≥ 0, at most 2 decimals, never rounded; typed as text it uses a dot and no thousands separator |
| `LotNumber` | when the product tracks lots | ≤ 100 characters, trimmed |
| `ExpiryDate` | when the product requires expiry | an Excel date cell, or text `yyyy-MM-dd` / `dd/MM/yyyy` |
| `ManufactureDate` | no | same formats |

Formula cells are read as their value.

`ReceiptImportPreviewResponse`:

```json
{
  "fileName": "nhap-kho-0210.xlsx", "rowCount": 25, "validRowCount": 23,
  "subtotalAmount": 125000000.00,
  "rows": [
    { "rowNumber": 2, "sku": "SKU-001", "packaging": "Bao 25kg", "storeProductId": "uuid",
      "productPackagingId": "uuid", "productName": "…", "quantity": 10, "unitCost": 240000.00,
      "lotNumber": "L01", "expiryDate": "2027-01-31", "manufactureDate": null,
      "lineTotalAmount": 2400000.00,
      "errors": [ { "column": "ExpiryDate", "message": "The goods are already expired; expired stock cannot be received." } ] }
  ]
}
```

`rowNumber` is the actual visible Excel row (first new-template data row = 6, old template = 2);
`errors[].column` is one of the canonical sheet columns (or `Row`); `subtotalAmount` sums the
valid rows only. `duplicateInvoiceReceiptNumber` is null or the number of an active receipt
that already uses the same invoice number for this supplier (trimmed, case-insensitive).

Rules:
- Every line rule of manual receiving applies unchanged (`ReceiptItemRules`: lot/expiry flags, no expired goods, no
  DISCONTINUED product, ACTIVE purchase packaging only, money rule); each error names its column.
- Excel receiving also rejects inactive store products, production dates after the received date (Vietnam time),
  and repeated lines with the same resolved product, packaging, normalized lot, dates, quantity and unit cost.
- File-level problems answer **400** with `errors.file`: no file, not `.xlsx`, over 2 MB, not a readable workbook
  (or unpacking beyond 50 MB / 500 entries), a required column missing (named), more than 500 rows, no data row.
- `import` refuses with **422** when any row has an error — `detail` = "N of M rows are invalid…", `errors` =
  `{ "row 3": ["LotNumber: A lot number is required for this product."] }` — and saves nothing. A successful import
  creates one DRAFT receipt with `source_type = EXCEL_TEMPLATE` and `source_file_name` = the uploaded name without
  any client path (the file itself is not stored). Staff can edit and submit it for the Store Owner's decision.
- Import requires a nonempty UUID `idempotencyKey` in the multipart form (preview does not require it).
  The FE creates one key per receipt session and retains it for retries. A new delivery gets a new key,
  even when reusing the exact workbook and original purchase plan. Under the store lock, import atomically
  saves the receipt and an `inventory_write_operations` marker scoped to store, actor and GOODS_RECEIPT_IMPORT.
  The same key and payload return the original receipt, including after confirmation/cancellation; a changed
  payload with that key returns **409**. File content alone never identifies a delivery.
  Delivery references are unique per store/supplier among active receipts, independent of invoice, time or rows.
  Excel deliveries may share invoices and valid lots. Preview returns `duplicateDeliveryReceipt` (id, number,
  status, receivedAt, quantity/unit lines) and blocks import with **409** for a used reference.
  `overrideDeliveryReference=true` makes the form's `supplierDeliveryReference` override the workbook,
  including an explicitly blank value, so staff can correct a reference without editing Excel.
  Without a delivery reference, import requires `confirmNewDelivery=true`; when the resolved item content
  matches an earlier active Excel receipt of the same supplier/plan, `newDeliveryReason` (1–1000 characters)
  is also required and audited atomically. Preview returns `similarContentReceipt` for this warning.
  Content comparison ignores header dates, invoice, row order, notes and lot-number case; it never silently
  replays a previous receipt. Import rechecks all these conditions under the store lock after replay lookup.
  Excel `ReceivedAt` is server-owned: received date/time cells remain in the four-sheet layout, are blank
  in exports and ignored on import (including legacy files). Fresh templates also clear invoice/delivery
  fields. Only confirmed accepted quantities update plan progress, together with stock and ledger;
  submit rechecks remaining quantities under the store lock and routes over-plan receipts to owner approval.
- Confirmation rechecks Excel line rules and invoice reuse within the existing inventory posting transaction.
- The workbook is read in memory with ClosedXML only inside `Infrastructure/Spreadsheets/ClosedXmlReceiptSpreadsheet`
  behind `IReceiptSpreadsheet` (Application, `Features/GoodsReceipts/Import`).

---

## 6. F4.4 — Sales returns

| Method | Route | Roles | Body | Response |
|---|---|---|---|---|
| GET | `/api/orders/{id}/returnable` | Operate | — | `200 ReturnableResponse` |
| POST | `/api/returns` | Operate | `CreateReturnRequest` | `201 SalesReturnResponse` (REQUESTED) |
| GET | `/api/returns` | Operate | query: `status`, `orderId`, `farmerProfileId`, `fromDate`, `toDate`, `search`, paging | `200 PagedResult<SalesReturnListItem>` |
| GET | `/api/returns/{id}` | Operate | — | `200 SalesReturnResponse` |
| POST | `/api/returns/{id}/items` | Operate | `ReturnItemRequest` | `200 SalesReturnResponse` |
| DELETE | `/api/returns/{id}/items/{itemId}` | Operate | — | `200 SalesReturnResponse` |
| POST | `/api/returns/{id}/approve` | Manage | — | `200` |
| POST | `/api/returns/{id}/reject` | Manage | `{ reason }` | `200` |
| POST | `/api/returns/{id}/cancel` | Operate | `{ reason }` | `200` |
| POST | `/api/returns/{id}/receive` | Operate | — | `200` |
| PUT | `/api/returns/{id}/items/{itemId}/inspection` | Operate | `{ conditionStatus, inspectionNote? }` | `200` |
| POST | `/api/returns/{id}/complete-inspection` | Manage | — | `200 SalesReturnResponse` |
| GET | `/api/me/orders/{id}/returnable` | FARMER | — | own order |
| POST | `/api/me/returns` | FARMER | `CreateReturnRequest` | `201` |
| GET | `/api/me/returns` (+ `/{id}`) | FARMER | paging | own returns |
| POST | `/api/me/returns/{id}/cancel` | FARMER | `{ reason }` | own, REQUESTED only |

`CreateReturnRequest`: `{ orderId, reasonSummary?, note?, items: [ReturnItemRequest] }`. Number `RT-yyyyMMdd-NNNN`.

`ReturnItemRequest`:

```json
{
  "orderItemId": "uuid",
  "deliveryItemLotAllocationId": "uuid | null",
  "originalStockMovementItemId": "uuid | null",
  "returnedBaseQuantity": 25,
  "reasonCode": "WRONG_PRODUCT | DAMAGED_PRODUCT | QUALITY_ISSUE | EXPIRED_PRODUCT | DELIVERY_DAMAGE | CUSTOMER_REJECTION | OTHER"
}
```

`ReturnableResponse` lists, per order item and fulfillment source (delivery lot allocation or pickup
stock movement item): lot, fulfilled base quantity, already returned (non-rejected, non-cancelled returns),
returnable quantity, unit price.

Rules (design §35.9–35.11, rules 30, 55–58):
- Only after fulfillment; exactly one source per line matching the order's fulfillment type
  (DELIVERY → allocation, PICKUP → stock movement item); quantity ≤ fulfilled − already returned
  (in-flight returns count).
- **Store return policy (user, updated 2026-12-08)** — applies to returns and exchanges alike, for Farmers and staff, no
  override:
  - *7 days from receipt.* A source can be requested until the end of the 7th day (Vietnam calendar day) after the
    goods were received: the posting time of its SALE movement (a delivered attempt, or the pickup/counter handover;
    a delivery source with several attempts counts from the latest). Checked when a line is added (create or
    `POST …/items`); a return requested in time is processed even after the deadline. Past the deadline → 422.
  - *Whole selling units.* For each order item, the sum of `returnedBaseQuantity` over the return's lines is a
    multiple of the item's `conversionToBase` (a bag, a bottle — never part of one). Lines may split a unit across
    lots. Checked when a return is created and when it is approved (staff may add or remove lines in between) → 422.
  - `ReturnableResponse` adds `returnWindowDays` (30) and `returnBlockedReason` (Vietnamese, shown as is) when nothing
    can be requested because every remaining source is past its deadline. `ReturnableOrderItem` and
    `ReturnableSource` add `returnDeadline` (`yyyy-MM-dd`, the last day; on the item the latest of its sources with
    something left), and their `returnableBaseQuantity` is 0 for a source past its deadline. Clients offer whole
    selling units only (`returnableBaseQuantity ÷ conversionToBase`, rounded down).
- **Returns and exchanges lock each other (user, 2026-12-03, `AfterSalesLock`)**, for Farmers and staff:
  - an order with a plain return (any status but REJECTED/CANCELLED) can no longer be exchanged; the rest can still be
    returned until nothing whole is left;
  - an order with an exchange (any status but REJECTED/CANCELLED) can no longer be returned or exchanged again; once the
    exchange is COMPLETED both the original and replacement orders are permanently blocked for further returns and
    exchanges: only one successful exchange is allowed (user, 2026-12-06);
  - create refuses with 422 and the Vietnamese reason. On the returnable view `returnBlockedReason`, on the exchangeable
    view `exchangeBlockedReason` gives the reason (priority: exchange, closed window, nothing left / a return) and every
    `returnableBaseQuantity` is then 0; `replacementOrderId` / `replacementOrderNumber` name the replacement order of a
    completed exchange.
- Snapshots from the order item: unit price, conversion; `returnValue = round2(qty × unitPrice ÷ conversion)`
  AwayFromZero, multiply first (the only rounded computed money). Original COGS unit cost from the source
  stock movement item.
- Lines change only while REQUESTED. REJECTED records actor and reason in `audit_logs` (no columns).
- Inspection: `conditionStatus` `RESELLABLE | STORE_FAULT | DAMAGED | EXPIRED | UNUSABLE`; disposition derived
  (RESELLABLE → RESTOCK; STORE_FAULT with employee note → WRITE_OFF; other inspected conditions → NONE/refused).
  `ReturnInspectionRequest` appends `storeResponsible` (default false). For EXPIRED, the staff UI requires an explicit
  responsibility decision; confirmed store fault plus an employee note (maximum 950 characters) is persisted as
  STORE_FAULT with the expiry context in the note, accepted without restocking. The customer's EXPIRED_PRODUCT reason
  alone never decides acceptance. Missing/false responsibility preserves the non-compensated EXPIRED classification.
- `complete-inspection` (one transaction): every line inspected → `total_return_amount = Σ return value`;
  L3's `IDebtReturnPosting.ApplyReturnAsync` (README §4.8) returns the debt reduction → `total_debt_adjustment`;
  the rest is `total_refund_amount`; one RETURN_IN movement for RESTOCK lines back into the **original lot** at the
  original COGS unit cost (`ReceiveStock`), linked per line; WRITE_OFF lines change no stock (the goods
  already left stock at sale). Refused lines have zero value/cost. Status → REJECTED when every line is refused;
  otherwise COMPLETED when nothing remains to refund, else PARTIALLY_RESOLVED.
- The original order is never modified.
- A refusal **before** handover is a delivery incident (L2), not a return.

`SalesReturnListItem`: `id, returnNumber, orderId, orderNumber, farmerProfileId, customerName, status,
totalReturnAmount, totalRefundAmount, requestedAt`.

`SalesReturnResponse`: header (number, order, Farmer, status, all actor/timestamp fields, totals) +
`items` (source ids, lot, quantity, prices, return value, COGS, reason, condition, disposition,
`returnStockMovementId`, `debtAdjustmentTransactionId`) + `refunds` (`RefundResponse[]`, README §2).

**What the store paid is not for the farmer.** On the `/api/me/returns` routes and on
`GET /api/me/orders/{id}/returnable`, `originalCogsUnitCost` and `returnInventoryCostValue` are always `null`
(`FarmerReturnView`); the staff routes return them as above.

---

## 7. F4.5 — Refunds (`Manage`)

No automatic payOS refund (rule 33): staff pay back outside the system (cash or bank transfer) and record it.
Number `RF-yyyyMMdd-NNNN`. Every refund route is Manage (decision C-D5) and returns `RefundResponse` (README §2).

### 7.1 Refunds of a sales return

| Method | Route | Body | Response |
|---|---|---|---|
| GET | `/api/returns/{id}/refund-payments` | — | Original paid payment sources and remaining refundable capacity; `REFUNDS.CREATE_RETURN` |
| POST | `/api/returns/{id}/refunds` | `RefundRequest` | `201 RefundResponse` (PENDING) |
| POST | `/api/returns/{id}/refunds/{refundId}/complete` | `{ externalReference?, proofFileUrl?, note? }` | `200` |
| POST | `/api/returns/{id}/refunds/{refundId}/fail` | `{ note? }` | `200` |
| POST | `/api/returns/{id}/refunds/{refundId}/cancel` | `{ reason }` | `200` |

`RefundRequest`: `{ refundMethod: "CASH | BANK_TRANSFER | OTHER_EXTERNAL", amount, originalPaymentId?,
externalReference?, note? }`.

Return policy update (2026-12-07): bind each refund to a paid source from the original order, including active
debt-repayment allocations for that order. Cash sources require CASH; payOS/bank sources require BANK_TRANSFER.
`GET /refund-payments` returns `{ paymentId, paymentNumber, paymentMethod, availableAmount, refundMethod }[]`.
Both global payment capacity and the original order's allocated share subtract pending/completed refunds;
creation rechecks under the payment lock. Omitting the id is accepted only when one eligible source covers the amount.
Bank-transfer completion requires an HTTPS uploaded `proofFileUrl`; `externalReference` is optional. Staff transfer money
outside the system; this endpoint only records it. Legacy pending refunds without a source must be cancelled and
recreated with one. Debt is reduced first; only the already-paid excess is refunded, never added to a new wallet.

- Σ refunds not CANCELLED/FAILED ≤ `total_refund_amount`; a FAILED refund is retried with a new one.
- Completing the last refund completes the return (COMPLETED rule, §35.9).

### 7.2 Refunds of a cancelled order

L1's cancellation (`IOrderPaymentCancellation`, F1.6) **requests** one PENDING refund per paid payment; F4.5
completes them (decision F-D4).

| Method | Route | Body | Response |
|---|---|---|---|
| GET | `/api/orders/{id}/refunds` | — | `200 RefundResponse[]` |
| POST | `/api/orders/{id}/refunds` | `{ originalPaymentId, refundMethod, amount, note? }` | `201 RefundResponse` (retry after a FAILED/CANCELLED one) |
| POST | `/api/orders/{id}/refunds/{refundId}/complete` | `{ externalReference?, proofFileUrl?, note? }` | `200 RefundResponse` |
| POST | `/api/orders/{id}/refunds/{refundId}/fail` | `{ note? }` | `200 RefundResponse` |
| POST | `/api/orders/{id}/refunds/{refundId}/cancel` | `{ reason }` | `200 RefundResponse` |

- Only for CANCELLED / PARTIALLY_CANCELLED orders (Domain: `Order.RequestCancellationRefund`,
  `CompleteCancellationRefund`, `FailCancellationRefund`, `CancelCancellationRefund`). For one payment, PENDING +
  COMPLETED cancelled-order refunds ≤ the amount reversed from it by the cancellation (Application, under a row lock
  on the payment).
- The Farmer sees the refunds of their own order in L1's `GET /api/me/orders/{id}/payments` (`refunds` field).

### 7.3 Common to both

- Completing refunds with an `originalPaymentId` sets the payment PARTIALLY_REFUNDED / REFUNDED by the completed
  refunded sum (F4.5 adds that `Payment` Domain method).
- `proofFileUrl` (required for a bank-transfer refund of either a sales return or a cancelled order, otherwise optional): an image uploaded with `POST /api/files/delivery-proofs` (decision C-D3); F4.5 extends
  the delete guard of `DELETE /api/files/delivery-proofs` to `refunds.proof_file_url` (F2.6 adds attempts and
  incidents).

---

## 8. F4.6 — Stock card and inventory reports (new)

`GET /api/inventory/stock-card/export` uses the same period, product, lot, and access rules as the
stock card and returns a Vietnamese Excel workbook. The posted ledger includes an original
movement marked REVERSED together with the separately posted reversal. Stock card totals
cover the full period.

| Method | Route | Roles | Query | Response |
|---|---|---|---|---|
| GET | `/api/inventory/stock-card` | Operate | `storeProductId` (required), `inventoryLotId?`, `fromDate`, `toDate` (≤ 366 days) | `200 StockCardResponse` |
| GET | `/api/reports/inventory-movement` | Manage | `fromDate`, `toDate` (≤ 366 days), `categoryId?` | `200 InventoryMovementReportResponse` |
| GET | `/api/reports/inventory-valuation` | Manage | `categoryId?` | `200 InventoryValuationReportResponse` |

`StockCardResponse`:

```json
{
  "storeProductId": "uuid", "sku": "SKU-001", "productName": "…", "baseUnit": "KG",
  "fromDate": "2026-10-01", "toDate": "2026-10-31",
  "openingBaseQuantity": 400,
  "lines": [
    { "postedAt": "…", "movementId": "uuid", "movementNumber": "SM-20261002-0003", "movementType": "SALE",
      "reference": { "type": "ORDER", "id": "uuid", "number": "OD-20261002-0001" },
      "lotNumber": "L01", "inBaseQuantity": 0, "outBaseQuantity": 125, "balanceBaseQuantity": 275,
      "unitCost": 4200.000000 }
  ],
  "closingBaseQuantity": 275
}
```

- Only POSTED movements, ordered by `posted_at`; in/out from the sign of `stock_movement_items.quantity_delta_base`
  (design §27: positive = increase), so every type, REVERSAL included, is handled the same way. Opening = Σ
  `quantity_delta_base` before `fromDate` (Vietnam day); closing = opening + Σ lines and must equal the lot
  balances when `toDate` is today (test).
- `reference` = the source document (goods receipt, order, delivery, stocktake, sales return, or none for a manual
  adjustment).

`InventoryMovementReportResponse` (xuất-nhập-tồn), one row per store product:
`storeProductId, sku, productName, baseUnit, openingQuantity, openingValue, stockIn, returnIn, adjustmentIn,
sale, adjustmentOut, reversal, closingQuantity, closingValue` + `totals` (values only). Quantities in base units
(per movement type, signed); values from `stock_movement_items.total_cost_snapshot` (signed like the quantity),
rounded to 2 decimals in the response.

`InventoryValuationReportResponse`: current picture, `rows [{ storeProductId, sku, productName, category,
onHandBaseQuantity, averageUnitCost, stockValue, expiredValue }]`, `byCategory [{ categoryId, name, stockValue }]`,
`totals { stockValue, expiredValue }` — `stockValue` from the lot balances, `expiredValue` = value of lots past
their expiry.

---

## 9. Tests — must prove

| Task | Must prove |
|---|---|
| F4.1 | sellable vs. on hand (expired/blocked lots excluded), low-stock flag, alert windows on Vietnam days, expire-due marks only ACTIVE lots past expiry and is idempotent |
| F4.2 | adjustment movements and costs, uncounted line blocks completion, stale line blocks completion until refreshed and recounted (only that line), never below reserved |
| F4.3 | template round-trip (download → fill → preview → import), per-row errors with column names, no partial receipt on error, lot/expiry/packaging rules identical to manual entry, size/row limits |
| F4.4 | returnable quantity counts in-flight returns, return value rounding example, RETURN_IN at original COGS into the original lot, debt-first settlement (design §XXII: 8M → debt 8M; 15M → debt 10M + refund 5M) |
| F4.5 | refund total cap per return and per payment, failed refund retried, return COMPLETED only when refunds cover the total, payment (PARTIALLY_)REFUNDED, proof photo of a refund cannot be deleted |
| F4.6 | opening + lines = closing = lot balances; report totals match the stock card; valuation equals Σ lot values |

---

## 10. Decisions that apply to L4

| # | Decision |
|---|---|
| C-D2 | Cancelling an order reverses the unconsumed ORDER allocations and requests one PENDING refund per payment through the Order aggregate; staff pay back in cash or by bank transfer and complete it (schema: `refunds.order_id`, design §35.18) |
| C-D3 | Refund proof images use `POST /api/files/delivery-proofs`; a referenced photo cannot be deleted (422) |
| C-D5 | Stocktake create/count/refresh/submit = Operate; stocktake approval and recount request = Owner/Admin; owner may approve own counts, staff cannot approve. Other return/adjustment/refund role rules remain as specified. |
| C-D6 | Each stocktake line stores `snapshot_at` and, since 2026-11-16, `snapshot_movement_count`; a stale line blocks completion; only stale lines are refreshed and recounted, with no waiting time (design §35.19, §35.24) |
| D5 | Delivery incidents that move stock are posted through `POST /api/inventory/adjustments` and linked by L2 |
| F-D4 | Every refund endpoint belongs to L4 |
| F-D5 | Reports are Manage-only and owned by the flow whose data they read |
| F-D6 | OperationsWorker automatically marks ACTIVE lots EXPIRED when expiry < today (Vietnam business date), at startup and every 600 seconds. The UI has no manual expiry action. Sale/reservation checks use the expiry date immediately; the existing `POST /api/inventory/lots/expire-due` remains available for compatibility. |
| F-D7 | Excel import uses ClosedXML 0.105.1 (MIT, approved 2026-10-03), only inside `Infrastructure/Spreadsheets`; F4.3 was done by the lead |


## Exchange corrections (2026-12-01)

### Inspection compensation policy (user/team, 2026-12-06)

Inspection accepts `STORE_FAULT` in addition to the existing conditions. It means unsellable goods whose fault the
store accepts; `inspectionNote` is required. Only staff set the condition; the Farmer's reason is not proof of fault.
`RESELLABLE` is accepted and RESTOCK; `STORE_FAULT` is accepted and WRITE_OFF. `DAMAGED`, `EXPIRED`, `UNUSABLE`
are refused (NONE), with zero `returnValue` and zero `returnInventoryCostValue`; no debt reduction, refund or exchange
credit is granted for them. Display these as refused, not as accepted goods to dispose of. Selling price and cost
snapshots are preserved. Reinspection before posting recomputes values from the snapshots.
`totalReturnAmount` is recomputed after inspection and only accepted value enters debt-first settlement.
An all-refused request becomes REJECTED when inspection is closed, without any stock/debt/refund/replacement posting.
Mixed requests settle accepted lines only; refused lines stop consuming return capacity after inspection closes.
The same rules apply to exchanges, including negative-difference cash refunds and replacement credit.
Historical settled records are not recalculated. Migration `20261206050926_ReturnInspectionCompensationPolicy`
only expands the condition CHECK to allow STORE_FAULT; it adds no columns and rewrites no history.
Legacy RECEIVED lines marked DAMAGED/EXPIRED/UNUSABLE + WRITE_OFF require explicit reinspection before
closing inspection; no inventory or financial posting happens until staff confirms the new outcome.

- Exchange approve, complete-inspection and complete routes use Operate roles and their existing
  EXCHANGES.APPROVE / COMPLETE_INSPECTION / COMPLETE permission checks. SALES_STAFF receives these
  defaults; explicit permission denials still apply. Reject remains Manage-only.
- Exchangeable responses include optional exchangeBlockedReason. A completed exchange blocks any new
  exchange against that original order, including a partial exchange. Create checks this under the
  original order lock, after the idempotency lookup so retries of the same request remain valid.
- Ordinary returns retain their remaining-quantity rules and ownership checks.

- Apply `20261201090000_ExchangeStaffDefaults` on existing installations to add the three missing
  SALES_STAFF role grants. Existing role denials and member overrides remain effective. No schema changes.
- GET `/api/me/returns` accepts optional `orderId`; it is intersected with the authenticated farmer scope.

- Staff order summaries now include `products: [{ productName, packagingName, quantity }]` for identifying
  the purchased goods in the exchange order selector. Full order lines still come from order detail.

### Approved extension: farmer return collection (2026-12-01)

Approved by the user on 2026-12-01. It adds collection to the existing return lifecycle; stock,
inspection, debt settlement and refunds still use the existing return use cases.

- `CreateReturnRequest` accepts `STORE_DROP_OFF` for a staff-recorded counter return. Customer-created requests
  (updated 2026-12-07) require `STAFF_PICKUP`; staff cannot switch these to drop-off. Historical collection snapshots
  are preserved. For `STAFF_PICKUP`, accept exactly one of `pickupAddressId` or
  `pickupAddress` (same recipient, phone, address and optional coordinate fields as order delivery).
  Resolve saved addresses using the authenticated farmer's user id, then persist an immutable address
  snapshot. A later address-book edit/deletion must not move an existing pickup.
- Append `collection` to `SalesReturnResponse`: `{ method, address, assignedTo, assignedAt }`.
  `assignedTo` is null until assigned; otherwise `{ storeMemberId, fullName, phoneNumber }`.
  It identifies the pickup assignee, not `receivedBy` (the user who receives goods at the store).
  Both farmer and staff detail routes return these fields under existing ownership/store checks.
- Add `GET /api/returns/pickup-staff` (`Manage`, `RETURNS.APPROVE`) returning active delivery staff
  as `[{ storeMemberId, fullName, phoneNumber }]` in the active store for the assignee selector.
- Add `POST /api/returns/{id}/assign-pickup` (`Manage`, existing `RETURNS.APPROVE` permission), body
  `{ storeMemberId }`, response `200 SalesReturnResponse`. Only an approved `STAFF_PICKUP` return
  can be assigned/reassigned, before receipt. The member must be active in the return's store and
  have role `DELIVERY_STAFF`. Assignment uses the same order/return locks as other mutations and
  records an audit event. Cancellation/rejection prevents further assignment.
- No extra return status is required. Farmer detail says "Chờ cửa hàng phân công người đến lấy"
  until assigned, then displays the assignee's name and callable phone. Existing approval/receipt
  do not themselves confirm a physical pickup. Driver mobile pickup execution is a separate scope.
- Management web detail shows the immutable pickup address and an assignee selector after approval.
  Farmer web create supports address-book selection and manual entry, validates address/phone, and
  submits the address with the existing per-lot base-quantity lines and actual reason codes.

Persistence change (database design §52): append
`collection_method` (varchar(30), non-null, default `STORE_DROP_OFF`), nullable pickup recipient/address
snapshot columns matching order delivery fields, `pickup_assigned_store_member_id` (FK store_members,
NoAction), `pickup_assigned_by` (FK users, NoAction), and `pickup_assigned_at` (timestamptz) to
`sales_returns`. Require complete pickup contact/address for `STAFF_PICKUP`, and all assignment fields
either null or populated. Existing returns remain drop-offs; do not infer a pickup or driver from the
original order/delivery. One reviewed migration, coordinated with the lead, is needed; no database
change is applied automatically by the client.

Acceptance checks: saved address ownership; manual address validation; immutable snapshot; assignment
role/store/state guards; farmer can only read own pickup contact; concurrent assignment/cancellation;
old clients and old returns remain usable; original order delivery assignee never appears as the
return collector unless explicitly assigned; create/list/detail/cancel still use per-order scope.

### Approved extension: pickup attempts (2026-12-01)

Approved by the user on 2026-12-01, on top of the collection extension above. The Farmer still chooses
`STORE_DROP_OFF` or `STAFF_PICKUP`. What was missing: the staff member's side, the progress of each trip, the
appointment, notifications and the rules that tie the trip to receipt. Schema: DATABASE_DESIGN §35.28
(`sales_return_pickups`, migration `ReturnPickupAttempts`).

**Attempts.** Every `assign-pickup` call is one attempt (`ASSIGNED` → `PICKED_UP` / `FAILED` / `CANCELLED`), kept as
history. The same staff member again only changes `scheduledAt` and `note`; another one cancels the ASSIGNED attempt
("Đổi nhân viên đi lấy hàng.") and opens a new one. After `FAILED`, the store assigns again. `collection.assignedTo` /
`assignedAt` name the staff member of the open attempt and are null after a failure or cancellation.

**Store routes** (additions to `/api/returns`):

| Route | Roles / permission | Body → result |
|---|---|---|
| `POST /{id}/assign-pickup` | `Manage`, `RETURNS.APPROVE` | `{ storeMemberId, scheduledAt?, note? }` (note ≤ 1000) → `SalesReturnResponse`. A past `scheduledAt` (5 min tolerance) → 400. |
| `POST /{id}/cancel-pickup` | `Manage`, `RETURNS.APPROVE` | `{ reason }` → `SalesReturnResponse`; the ASSIGNED attempt becomes CANCELLED. |
| `POST /{id}/collection-method` | `Operate`, `RETURNS.RECEIVE` | `{ collectionMethod, pickupAddressId?, pickupAddress? }` → `SalesReturnResponse`. While REQUESTED or APPROVED. To `STAFF_PICKUP`: exactly one address, as at create (the Farmer's own saved address or a typed one). To `STORE_DROP_OFF`: no address; the open attempt is cancelled ("Khách tự mang hàng đến cửa hàng.") and the snapshot cleared. |
| `GET /?pickupStatus=` | as list | filter by the latest attempt's status |

`SalesReturnListItem` gains `collectionMethod` and `pickupStatus` (latest attempt, null when none).
`ReturnCollectionResponse` gains `pickups`: newest first,
`{ id, status, assignedTo { storeMemberId, fullName, phoneNumber }, scheduledAt, note, pickedUpAt, proofImageUrl,
failedAt, failureReason, cancelledAt, cancelReason, createdAt }`. The Farmer's view has `proofImageUrl = null`.

**Staff member routes** `/api/return-pickups` (`Read` roles; DELIVERY_STAFF see only their own attempts, Admin /
Owner / Sales all of the store's):

| Route | Permission | Result |
|---|---|---|
| `GET /?status=&page=&pageSize=` | `RETURN_PICKUPS.READ` | paged `ReturnPickupListItem { id, salesReturnId, returnNumber, orderNumber, status, customerName, contactName, contactPhone, addressLine, ward, district, province, scheduledAt, itemCount, assignedToName, createdAt }`; ASSIGNED first by appointment, then the rest newest first |
| `GET /{id}` | `RETURN_PICKUPS.READ` | `ReturnPickupDetailResponse`: the list fields + `note, pickedUpAt, proofImageUrl, failedAt, failureReason, returnStatus, latitude, longitude, items[{ productName, sku, packagingName, returnedBaseQuantity, conversionToBase }]` (no prices) |
| `POST /{id}/picked-up` | `RETURN_PICKUPS.COMPLETE` | `{ proofImageUrl }`: required, an upload from `POST /api/files/delivery-proofs` (another URL → 422) |
| `POST /{id}/fail` | `RETURN_PICKUPS.COMPLETE` | `{ reason }` (≤ 1000) |

Contact and address come from the return's pickup snapshot.

**Rules.**
- `receive` of a `STAFF_PICKUP` return needs its open attempt `PICKED_UP` (422 otherwise). A `STORE_DROP_OFF` return
  is received as before.
- Cancelling a return calls off an ASSIGNED attempt. It is refused (422) while an attempt is PICKED_UP and the return
  is not received.
- The collection method cannot change once the goods are picked up.
- A pickup moves no stock, debt or money.
- Mutations lock order → return, one transaction each.

**Notifications** (audit → outbox):
- `RETURN_PICKUP_ASSIGNED` and `RETURN_PICKUP_CANCELLED` go to that staff member only, from the `assignedToMemberId`
  of the event.
- `RETURN_PICKUP_SCHEDULED` goes to the Farmer.
- `RETURN_PICKUP_COMPLETED` and `RETURN_PICKUP_FAILED` go to the Store Owner, Sales staff and the Farmer.
- `RETURN_COLLECTION_METHOD_CHANGED` is audit only.

**Permissions.** `RETURN_PICKUPS.READ` and `RETURN_PICKUPS.COMPLETE`, granted by default to Admin, Store Owner, Sales
Staff and Delivery Staff.

Out of scope: live location of pickup trips, pickup fees, pickups for exchanges (added separately on 2026-12-02:
EXCHANGES.md, "exchange at home").
# Packaging display metadata (2026-12-05)

Inventory quantity responses may include `displayPackaging.levels` (active configured
packagings: unit code, conversion to the original base unit, packaging name) and
`displayPackaging.basePackagingName`. This additive read metadata is shared by stock,
alerts, lots, movement details, replenishment, stocktakes and inventory reports.
It does not change base quantities, purchase units, costs, reservations or eligibility.
For count-based products, carton/box breakdowns are labelled as equivalents: they do
not assert an observed number of sealed cartons. For measured products, physical
bag/loose counts still require the existing packaging confirmation. Content such as
20 g/pack or 100 ml/bottle is shown only when explicitly present in catalog packaging
names; missing levels or content are not invented.

Demand-based configuration (2026-12-05): `autoSafetyStock` is an optional persisted boolean (false for existing records). When enabled, effective safety = ceil(average daily net sales × leadTimeDays), recalculated for each planning run. Manual safety is retained when switching modes. Sparse history uses fallback minimum, not an invented sales rate. Preview accepts `autoSafetyStock` and returns `effectiveSafetyStockBase`; preview and saved planning use the same domain calculation.

### Disposal confirmation (2026-12-06, user-requested extension)

The inventory alerts page includes disposal requests (Phiếu xuất hủy). Sending a request
does not change physical stock or reserve inventory. Only an Owner/Admin confirmation
that the goods have physically been disposed posts the decrease. Requests use existing
`stock_movements` / items: ADJUSTMENT_OUT, DRAFT → POSTED (or CANCELLED), with a
`DISPOSAL_` reason-code prefix. No schema change. Pending item after-balances are null;
cost and after-balances are finalized from locked current lot balances on confirmation.

| Method | Route | Role / permission | Result |
|---|---|---|---|
| POST | `/api/inventory/disposals` | Operate / STOCK_DISPOSALS.CREATE | 201 StockDisposalView + Location |
| GET | `/api/inventory/disposals` | Operate / INVENTORY.READ | PagedResult<StockDisposalView> |
| GET | `/api/inventory/disposals/{id}` | Operate / INVENTORY.READ | StockDisposalView |
| POST | `/api/inventory/disposals/{id}/confirm` | Manage / STOCK_ADJUSTMENTS.CREATE | StockDisposalView |
| POST | `/api/inventory/disposals/{id}/cancel` | Operate / STOCK_DISPOSALS.CREATE | StockDisposalView |

Create accepts `{inventoryLotId, quantityBase, reasonCode, note?, operationKey, wholePackageCount?, looseBaseQuantity?}`.
For a counted lot (whole/loose counts confirmed) the last two name what is thrown away; they come together and must add up to
`quantityBase` (422 otherwise). The view returns them with `packageUnit`; null for older requests and uncounted lots.
Confirmation takes exactly those packages, so the lot stays counted and sellable; 409 when the lot no longer has them free.
Without them the loose stock goes first, then packages are opened (2026-12-25).
Reason is EXPIRED, DAMAGED, LOST or OTHER; note is optional (max 1000). The server
owns quantity/value snapshots, document number, status, timestamps and identity.
List accepts search, status, page and pageSize. View status is PENDING_CONFIRMATION,
COMPLETED or CANCELLED, with lot/product/unit, quantityBase, current stock/reserved,
value, reason/note, creator and confirmer details. Pending value is an estimate;
confirmed value is the actual WAC issue value. A lot may have only one pending
disposal; pending requests can be cancelled by their creator or a manager. STOCK_DISPOSALS.CREATE is granted by default to SALES_STAFF, STORE_OWNER and ADMIN and permits submitting requests only; confirmation remains manager-only and requires STOCK_ADJUSTMENTS.CREATE.
Create is idempotent by actor/operationKey, and confirmation/cancellation by locked
document state. Confirmation rechecks current unreserved stock and is atomic with
the physical decrease, finalized movement item, audit and POSTED transition. Stale
or conflicting quantities leave the request pending and do not change stock.


### Shared crop-season calendar (user request, 2026-12-06)

Crop-season responses add `startsOn`, `endsOn`, `region`. Create/update accept these optional fields;
legacy create defaults to order-window start and harvest end. The harvest must fit inside the calendar.
Create accepts omitted/null/blank `code`: the server generates initials from the season name and harvest year
(e.g. DX-2027), adding a numeric suffix on collision under the store lock. Existing explicit codes remain supported.
Seasonal-rule write/response add optional `cropSeasonId`. When selected, the server takes crop, region and
calendar dates from that store's open crop season, linking via its existing `seasonalRuleId` in the same transaction.
Only one rule may be linked to a season; closed seasons cannot be linked or detached. Legacy unlinked rules remain editable.
Updating a crop season synchronizes the calendar of its linked inventory rule; debt windows and due-date policy remain independent.

Purchase-plan cancellation (`POST /api/inventory/purchase-plans/{id}/cancel`) requires a JSON
`{ "reason": "..." }` body with a nonblank reason of at most 1000 characters. It records
`PURCHASE_PLAN_CANCELLED` with the reason in the approval history; cancelled plans cannot receive more goods.

### Chuẩn hóa giá kế hoạch và ưu tiên mở thùng theo FEFO (2026-12-10)

- Giá nhập dự kiến trong gợi ý và kế hoạch được làm tròn đến 1.000 đồng gần nhất, mốc 500 làm tròn lên; số dương tối thiểu 1.000 đồng. Giá vốn bình quân và sổ kho giữ nguyên độ chính xác.
- Hàng đếm (chai/gói) có cơ cấu thùng đã xác nhận được quản lý thùng nguyên và hàng lẻ như hàng đo lường. Hàng đếm chưa xác nhận tiếp tục theo đơn vị cơ sở.
- Khi bán lẻ, ưu tiên hàng lẻ trong lô hạn gần nhất, rồi đề xuất mở thùng của chính lô đó trước khi chuyển sang hàng lẻ ở lô hạn xa hơn. Không tự mở thùng; nhân viên xác nhận thao tác thực tế.
- Số thùng bán nguyên trong cùng giỏ được giữ lại trước khi tính số thùng cần mở.
