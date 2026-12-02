# Exchanges (2026-11-25 user-requested extension)

Exchange owns one existing SalesReturn and replacement snapshots. The original order and invoice remain immutable.
Only COMPLETED orders are eligible. There is no additional time window in the current return policy.
Return quantities include all active returns and exchanges, serialized on the original order.

Staff routes (`ApiRoles.Operate`, dynamic EXCHANGES permissions):
- GET/POST `/api/exchanges`; GET `/api/exchanges/{id}`.
- POST `/{id}/approve`, `/reject`, `/cancel`, `/receive`, `/complete-inspection`, `/complete`.
- PUT `/{id}/items/{itemId}/inspection` uses the existing ReturnInspectionRequest.
- GET `/api/orders/{id}/exchangeable` uses ReturnableResponse.

Farmer routes (FARMER, JWT ownership, MY_EXCHANGES permissions):
- GET/POST `/api/me/exchanges`; GET `/{id}`; POST `/{id}/cancel`.
- GET `/api/me/orders/{id}/exchangeable`.

Create: `{ orderId, requestKey: uuid, reason, items: ReturnItemRequest[], replacements: [{ storeProductId, productPackagingId, quantity }] }`.
requestKey is unique per store and requester; retries return the existing exchange; a different payload conflicts.
Prices and conversion are resolved and snapshotted by the server, with no client price override.
Lists use pagination, optional orderId/status/search. List responses retain the existing pagination fields and add
`summary: { receivedAmount, refundedAmount, netReceivedAmount }`. This summary covers all records matching the
same store, ownership and search/status/order filters, before pagination. Only COMPLETED exchanges contribute:
positive difference = cash received, negative difference = cash refunded, net = received − refunded.
Pending settlement and EXCHANGE_CREDIT offsets are excluded. Empty results have zero totals.
 Details include linked return, replacement lines,
replacement order id, signed difference and append-only audit history. Farmer views redact internal costs and history actor identifiers.

States: REQUESTED → APPROVED → RECEIVED → READY_TO_COMPLETE → COMPLETED.
REQUESTED → REJECTED or CANCELLED; APPROVED → CANCELLED. Farmers cancel only REQUESTED.
Approval, rejection, inspection completion and settlement default to owner/admin; sales staff may receive/inspect.
Approval checks replacement availability without reserving. Completion requires staff-confirmed physical lots,
revalidates availability under locks, creates and fulfills the replacement order atomically.

Inspection posts the whole return value once to the existing idempotent debt step, including multi-line requests.
Inspection reuses Return processing: RESELLABLE restocks at original cost; DAMAGED/EXPIRED/UNUSABLE
are recorded as WRITE_OFF and never enter sellable stock. Original unpaid debt is reduced first.
Available exchange credit = totalRefundAmount. Difference = replacement value − exchange credit.
Positive = cash received; negative = cash refunded; zero = equal exchange. Staff confirms exact signed amount
and a settlement reference in Complete: `{ confirmedDifference, settlementReference, lots: [{ replacementItemId, inventoryLotId, baseQuantity }] }`.
The exchanged value is paired EXCHANGE_CREDIT Refund/Payment records (noncash), with separate CASH difference records.
Cashflow reports exclude EXCHANGE_CREDIT. Generic return/refund mutations cannot change an exchange's return.
Each mutation owns one transaction and one SaveChanges; locks original order → return → farmer → lot balances.
Repeated completion returns the completed result and never posts again.

Documents: RT return, RF offset/refund, PM offset/payment, SM RETURN_IN/SALE, OD replacement order.
The existing invoice API can issue an invoice for the completed replacement order. The original invoice is preserved;
this extension does not send or issue a legal adjustment invoice automatically.
Errors follow existing 400/401/403/404/409/422 contracts. New schema is additive and applied through reviewed EF migration.


## Implementation and rollout

- Migration: `20261125060116_SalesExchanges`, following the local SalesInvoices migration.
- Adds `sales_exchanges`, `exchange_items`, 12 permissions and their role defaults; expands only the two method CHECKs.
  No original-order or existing invoice rows are rewritten. Downgrade refuses to delete recorded exchanges or their financial records.
- Applied to the configured Supabase development DB on 2026-11-25 at 13:33 (Asia/Saigon), following the user's
  explicit migration request. EF Core applied only `20261125060116_SalesExchanges` in a transaction.
- The database's existing `20261124232200_DebtFollowUps` history entry is absent from this checkout and was preserved.
  Preflight confirmed that only Exchange was pending locally, the new tables/permissions did not already exist,
  and both method CHECKs matched the reviewed baseline. Do not regenerate or erase the database-only history.
- Post-apply checks passed: both Exchange tables query through EF, all 12 permissions are active, default grants
  are ADMIN 9 / STORE_OWNER 9 / SALES_STAFF 5 / FARMER 3, the unique indexes and EXCHANGE_CREDIT CHECKs exist,
  and no local migration remains pending. Existing business rows were not rewritten by this migration.
- The reviewed SQL and deployment verification report are in the workspace `outputs/exchange-deploy` directory.
  Other environments still use the existing EF migration workflow after their own preflight checks.
  Deploy the API and both clients together so the new permissions and EXCHANGE_CREDIT values are understood.
- The API process currently running from the default bin directory is preserved. Verification uses the ignored
  `tests/AgriSage.IntegrationTests/bin/exchange-artifacts` directory to avoid its DLL locks.

Management entry: `/agent/exchanges` (Admin/Owner) or `/sales/exchanges` (Sales); completed orders also have
an Exchange row action. Farmer entry: the Exchange panel under the details of a completed order.
Cash collection/refund is confirmed by staff with a receipt reference; no payOS link or automatic external transfer
is created by this workflow. Replacement invoices use the existing invoice modal/API. Legal adjustment-invoice
submission is not automated by the existing invoice integration.

## Verification

```powershell
dotnet test --artifacts-path tests/AgriSage.IntegrationTests/bin/exchange-artifacts
# PostgreSQL test: new transaction-local schema, all migrations, all fixture data rolled back.
$env:AGRISAGE_DB_TESTS = '1'
dotnet test tests/AgriSage.IntegrationTests --no-build --artifacts-path tests/AgriSage.IntegrationTests/bin/exchange-artifacts --filter FullyQualifiedName~ExchangeDatabaseTests
Remove-Item Env:AGRISAGE_DB_TESTS
```

Both clients: TypeScript build, Vite build and oxlint. Browser regression:
`node scripts/run-browser-tests.mjs scripts/test-exchanges.mjs` in Management-Webs, with Playwright available
(or UI_PLAYWRIGHT_MODULE pointing to its index.mjs). The test starts a separate Farmer Vite instance on port 5287,
intercepts every API call, checks owner lifecycle, retry key, permission gating and Farmer create/cancel.
Screenshots go to the workspace outputs/exchange-ui folder. No browser test posts to the real backend.

Verified results for this change: 859 unit tests passed, 1,208 offline integration tests passed
(493 opt-in tests skipped); the isolated PostgreSQL exchange test passed separately with the real connection.
The latter covers multi-line debt settlement, additional cash, equal exchange, cash refund, stock disposition,
quarantined-lot refusal, ownership, rejected/cancelled quantity release, repeated requests/completion,
rollback on invalid picks and cashflow-report exclusion of exchange credit.
Both client builds/type checks passed; repository lint has existing warnings, and the new Exchange files pass targeted lint.
The mocked browser workflow passes with no page errors. Screenshot fixtures contain test data only.

## Proposed extension: exchange at home (2026-12-02, awaiting approval)

Requested by the user on 2026-12-02 after testing an in-store exchange: a Farmer far from the store should be able to
exchange without coming in. **Proposal only.** Nothing here is implemented until the team approves this section
(docs PR); then backend, then clients. Decisions to take are listed at the end.

**Today.** An exchange happens at the counter. The Farmer brings the goods, staff receive and inspect them, and
`complete` builds a COUNTER / PICKUP replacement order, records the money (cash) and fulfils it from the
staff-picked lots in one transaction. The pickup trips of FLOW_4 ("pickup attempts") serve plain returns only.

**Goal.** A second method, `AT_HOME`: a delivery staff member collects the old goods at the Farmer's address, the store
inspects them as today, then the new goods go out as an ordinary delivery note to the same address. Drivers never
handle money.

### Recommended design: two trips that reuse finished flows

| Step | `IN_STORE` (today, unchanged) | `AT_HOME` | Reused from |
|---|---|---|---|
| Request | Farmer or staff | + `method: AT_HOME` + address (saved address id or typed) | return collection (address snapshot) |
| Approve | stock check | same | — |
| Collect old goods | Farmer brings them | pickup attempts: assign → driver `PICKED_UP` with a photo, or `FAILED` → assign again | `sales_return_pickups`, `/api/return-pickups`, Delivery app |
| Receive | staff | staff, only once the open attempt is `PICKED_UP` | return receive rule |
| Inspect | staff | same | — |
| Complete (settle) | money at the counter, fulfil now | money settled (cash at the store or bank transfer, with a reference); order confirmed and lots reserved; a draft delivery note is created; no stock leaves yet | `OrderConfirmer`, delivery-note core |
| Hand over new goods | at completion | delivery note: assign, dispatch, attempt with proof photo; SALE movement on success; failure → retry | FLOW_2 F2.5 / F2.6, F2.8 map |

Why two trips: "collect and inspect before issuing the replacement" stays true, inspection stays at the store, and
both trips are flows that already exist (no combined-trip model, no on-site inspection by the driver).

### Contract changes

**Create** (`POST /api/exchanges`, `POST /api/me/exchanges`): append optional `method` (`IN_STORE` default, `AT_HOME`).
For `AT_HOME`, exactly one of `pickupAddressId` / `pickupAddress`, with the same fields and validation as return
collection (a Farmer's saved address resolves through their own user id). The exchange's return is created with
`collectionMethod = STAFF_PICKUP` and that immutable address snapshot. `method` and the address are part of the
request hash, so a retry with another method conflicts as today.

**Staff routes** (additions to `/api/exchanges/{id}`), same rules as the return routes of FLOW_4:

| Route | Roles / permission | Body → result |
|---|---|---|
| `POST /assign-pickup` | `Manage`, `EXCHANGES.APPROVE` | `{ storeMemberId, scheduledAt?, note? }` → `ExchangeResponse`; approved `AT_HOME` exchange, before receipt |
| `POST /cancel-pickup` | `Manage`, `EXCHANGES.APPROVE` | `{ reason }` → `ExchangeResponse` |
| `POST /method` | `Operate`, `EXCHANGES.RECEIVE` | `{ method, pickupAddressId?, pickupAddress? }` → `ExchangeResponse`; while REQUESTED / APPROVED and nothing picked up. To `IN_STORE`: the open attempt is cancelled and the snapshot cleared |

**Driver side** is unchanged: `/api/return-pickups` also lists the pickups of exchange returns; list and detail add
`kind: RETURN | EXCHANGE` so the app can label them "Đổi hàng".

**Receive**: an `AT_HOME` exchange needs its open attempt `PICKED_UP` (422 otherwise), like a `STAFF_PICKUP` return.

**Complete** (`POST /api/exchanges/{id}/complete`): append `settlementMethod` (`CASH` default, `BANK_TRANSFER`) and,
for `AT_HOME`, optional `scheduledAt` for the delivery. For `AT_HOME`, in the one transaction owned by Complete:
- the replacement order is `FulfillmentType.Delivery`, recipient and address copied from the return's pickup snapshot;
- EXCHANGE_CREDIT records as today; the cash part uses `settlementMethod` (`PaymentMethod` / `RefundMethod`
  `BANK_TRANSFER` already exist). Staff confirm only money actually received or paid back, with the bank or receipt
  reference;
- `OrderConfirmer` reserves the staff-confirmed lots; **no fulfillment is posted**;
- one delivery note for all replacement lines is created (unassigned, `scheduledAt` if given) through a core extracted
  from `DeliveryService.CreateAsync` that does not save on its own; its lot allocations come from the reservation;
- the exchange and its return become COMPLETED as today (the money is settled).

`IN_STORE` completion is unchanged apart from `settlementMethod`.

**Response** (`ExchangeResponse`, staff and Farmer): append `method`; `return.collection` with its `pickups`
(as for returns; the Farmer's view hides the proof photo); `replacement: { orderId, orderNumber, fulfillmentType,
orderStatus, deliveries: [{ id, deliveryNumber, status, assignedToName, scheduledAt, completedAt }] }`.
Clients show "Đã quyết toán – đang giao hàng mới" while the method is `AT_HOME` and the replacement order is not
COMPLETED. Staff history items append `actorName` (who did each step); the Farmer's view keeps actors hidden.

### Rules

- The order cancel route refuses an exchange replacement order (422): it is paid with exchange credit. A failed
  delivery attempt leaves the note RETRY_PENDING and is attempted again (existing flow).
- The method cannot change once the goods are picked up or after completion.
- Cancelling or rejecting an `AT_HOME` exchange calls off an ASSIGNED attempt; refused while an attempt is
  `PICKED_UP` and the goods are not received (as for returns).
- Pickups move no stock, debt or money. The delivery note moves stock only on a successful attempt (SALE), as today.
- Locks: original order → return → farmer → lot balances, as today; one transaction and one SaveChanges per mutation.

**Notifications.** Pickup events reuse `RETURN_PICKUP_*` (texts say "đổi hàng" when the return belongs to an
exchange); the replacement delivery reuses the existing `DELIVERY_*` notifications to the Farmer.

**Permissions.** No new codes. Drivers already hold `RETURN_PICKUPS.*` and the delivery permissions.

**Schema** (DATABASE_DESIGN, Exchange extension): one migration `ExchangeAtHome` appends
`sales_exchanges.method varchar(20) NOT NULL DEFAULT 'IN_STORE'` with a CHECK (`IN_STORE`, `AT_HOME`). The address
and pickups live on the exchange's return (`sales_returns` / `sales_return_pickups`), the delivery on the replacement
order (`orders` / `deliveries`). Existing exchanges stay `IN_STORE`. Announce the migration to the lead first.

**Clients.**
- Farmer app and web: the request form offers "Mang hàng đến cửa hàng" or "Đổi tại nhà" with the address picker of
  the return form; the detail shows the pickup trips (the return's pickup progress view) and links to the replacement
  order, which already shows delivery progress and the driver's map.
- Management web: exchange detail shows method and address, assigns or cancels the pickup (the return detail's block),
  and the completion dialog asks for CASH / BANK_TRANSFER, the reference and an optional delivery appointment, then
  links to the delivery note.
- Delivery app: a "Đổi hàng" label on exchange pickups; the replacement is an ordinary delivery note.

**Acceptance checks.** Create AT_HOME with a saved and a typed address (ownership, validation, immutable snapshot);
receive refused before PICKED_UP; method change guards; complete AT_HOME reserves without fulfilling, creates one
draft delivery note and records CASH or BANK_TRANSFER; successful delivery posts SALE from the reserved lots; failed
attempt leaves stock and money unchanged; order cancel refused for a replacement; IN_STORE behaviour and old clients
unchanged; repeated completion returns the completed result.

### Decisions for the team (recommendation first)

1. **Trips**: two trips as above, or one combined trip (the driver brings the new goods and takes the old ones in
   one visit: fewer trips, but goods are issued before inspection and it needs a combined-trip model and an on-site
   condition check by the driver).
2. **Money**: drivers never handle money; cash at the store or bank transfer confirmed by staff with a reference.
   Alternatives: a payOS link for a positive difference (later); collect on delivery (no COD today, needs driver cash
   reconciliation); put a positive difference on credit (registered Farmers only).
3. **Exchange status**: keep COMPLETED at settlement and derive "đang giao" from the replacement order, or add a
   DELIVERING status (touches every client label and the list summary).
4. **Replacement that cannot be delivered**: retry only for now, or a staff action that hands the reserved lots over
   at the store.
5. **Fee**: no fee for an at-home exchange, or a fee line.

Out of scope: the combined trip, collect on delivery, live location of pickup trips, fees, payOS for the difference.

Rough effort: backend about 2 days with tests; Management web 1 day; Farmer app 1 day; Farmer web 0.5–1 day;
Delivery app 0.5 day. Order: this docs PR → backend (migration announced to the lead) → clients.
