# Exchanges (2026-11-25 user-requested extension)

Exchange owns one existing SalesReturn and replacement snapshots. The original order and invoice remain immutable.
Only COMPLETED orders are eligible. The store return policy (FLOW_4 §6, 2026-12-03) applies to the exchange's return
lines: within 30 days of receipt and in whole selling units; `exchangeBlockedReason` carries the closed window when
nothing can be exchanged any more. Returns and exchanges lock each other (FLOW_4 §6, `AfterSalesLock`): an order with a
return or an earlier exchange (not rejected/cancelled) cannot be exchanged. After one completed exchange, both the
original and replacement orders are permanently ineligible for further returns or exchanges (user, 2026-12-06).
Return quantities include all active returns and exchanges, serialized on the original order.

Inspection compensation follows FLOW_4 (team decision, 2026-12-06): RESELLABLE and STORE_FAULT (employee note
required) carry credit; DAMAGED/EXPIRED/UNUSABLE carry zero credit and are refused. An all-refused inspection ends
both the exchange and its linked return as REJECTED, with no replacement or financial posting. Mixed inspections
settle accepted value only. A customer's selected return reason never grants STORE_FAULT automatically.

Staff routes (`ApiRoles.Operate`, dynamic EXCHANGES permissions):
- GET/POST `/api/exchanges`; GET `/api/exchanges/{id}`.
- POST `/{id}/approve`, `/reject`, `/cancel`, `/receive`, `/complete-inspection`, `/complete`.
- PUT `/{id}/items/{itemId}/inspection` uses the existing ReturnInspectionRequest.
- GET `/api/orders/{id}/exchangeable` uses ReturnableResponse.

Farmer routes (FARMER, JWT ownership, MY_EXCHANGES permissions):
- GET/POST `/api/me/exchanges`; GET `/{id}`; POST `/{id}/cancel`.
- GET `/api/me/orders/{id}/exchangeable`.

Create: `{ orderId, requestKey: uuid, reason, evidenceImageUrl?, items: ReturnItemRequest[], replacements: [{ storeProductId, productPackagingId, quantity }] }`.
Farmer creation requires `evidenceImageUrl`, uploaded through `/api/files/return-evidence`, exactly as for returns. This shared upload accepts either `MY_RETURNS.CREATE` or `MY_EXCHANGES.CREATE`. The linked return exposes this photo to the store before approval.
Order pickers for returns/exchanges use `GET /api/orders?excludeExchangeReplacements=true`. This optional filter excludes orders referenced as a replacement by an exchange before counting/pagination; the ordinary orders list still shows them. Direct return/exchange links use the existing `returnBlockedReason` / `exchangeBlockedReason` and cannot submit a blocked order.
`POST /api/exchanges/check-replacements` and `/api/me/exchanges/check-replacements` take `{ orderId, replacements }` and return 204 when the complete proposed selection fits sellable stock; 422 otherwise. Check ownership and CREATE permission, aggregate all packaging variants in base units, and do not reserve stock. Clients call this before adding a replacement row; creation and approval recheck stock.
Bank-transfer refunds require an uploaded transfer screenshot. `settlementReference` / `externalReference` is optional; a photo alone is sufficient. This applies to both return and exchange refunds.

Product selection policy (2026-12-08): an exchange may contain only some products/quantities from the original order.
Each exchangeable item includes `storeProductId`. Exclude only products selected in `items` from replacement choices,
across all packaging variants; products kept from the original order remain eligible replacements. Changing the selected
return lines must remove any replacement that becomes excluded. Creation enforces the same rule for Farmer and staff
requests before saving or posting stock/money; choosing the same product returns 422.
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
Positive = cash received; negative = cash refunded; zero = equal exchange. Staff confirms the exact signed amount
and actual lots in Complete: `{ confirmedDifference, settlementReference?, lots: [{ replacementItemId, inventoryLotId, baseQuantity }] }`.
The counter UI does not ask for a receipt code; an omitted reference uses the generated replacement order number.
The exchanged value is paired EXCHANGE_CREDIT Refund/Payment records (noncash), with separate CASH difference records.
Cashflow reports exclude EXCHANGE_CREDIT. Generic return/refund mutations cannot change an exchange's return.
Each mutation owns one transaction and one SaveChanges; locks original order → return → farmer → lot balances.
Repeated completion returns the completed result and never posts again.

Documents: RT return, RF offset/refund, PM offset/payment, SM RETURN_IN/SALE, OD replacement order.
The existing invoice API can issue an invoice for the completed replacement order. The original invoice is preserved;
this extension does not send or issue a legal adjustment invoice automatically.
Errors follow existing 400/401/403/404/409/422 contracts. New schema is additive and applied through reviewed EF migration.


## Counter workflow (2026-12-11)

Staff may create an IN_STORE request with `replacements: []`. Approval/receipt precede inspection; completion of
inspection records the disposition decision and moves the exchange to READY_TO_COMPLETE without posting stock or
money. Rejected goods carry no exchange value. Actual RETURN_IN, debt adjustment and replacement SALE are posted
atomically when the exchange completes, so a failed stock check cannot leave a half-completed counter exchange.

`PUT /api/exchanges/{id}/replacements` (`EXCHANGES.COMPLETE`) takes `{ replacements: [...] }` after this inspection.
It prices and validates replacement stock using current packaging availability, excludes returned products and
returns the updated exchange and signed difference. An empty selection is allowed while editing, never at completion.
This endpoint applies only to the new counter workflow; existing farmer/AT_HOME requests keep their current flow.

Counter completion does not record a cash receipt or refund. Exchange credit is noncash; the positive difference
remains payable on the completed replacement order and can be collected through ordinary payments afterwards.
Only such a linked counter replacement may be handed over with an unpaid balance. A negative difference remains
unresolved on the linked return and is handled through the Refunds page after exchange completion. Bank refunds
still require proof; partial refunds, source-payment limits and permissions remain enforced. No receipt code is entered.
`GET /api/orders/{id}/payments` appends `canCollectExchangeDifference` for the completed FULL_PAYMENT counter
replacement only. `GET /api/returns?includeExchangeRefunds=true` includes completed counter exchanges with a negative
difference; that list's `totalRefundAmount` excludes completed EXCHANGE_CREDIT offsets so the Refunds page shows cash
still to return. Return detail retains the complete noncash/cash ledger. The ordinary return list remains unchanged.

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
Cash collection/refund is confirmed by staff; the system links it to the generated replacement order number. No payOS link or automatic external transfer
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

## Approved extension: exchange at home (2026-12-02)

Requested and decided by the user on 2026-12-02 after testing an in-store exchange: a Farmer far from the store can
exchange without coming in. Delivered as this docs PR, then backend, then clients. Schema: DATABASE_DESIGN, Exchange
extension (migration `ExchangeAtHome`).

**Today (`IN_STORE`, unchanged).** The Farmer brings the goods to the counter, staff receive and inspect them, and
`complete` builds a COUNTER / PICKUP replacement order, records the money and fulfils it from staff-picked lots in one
transaction.

**`AT_HOME`, two trips.** A delivery staff member collects the old goods (the FLOW_4 pickup attempts), the store
receives and inspects them as today, the exchange is settled, and the new goods go out as an ordinary delivery note.

| Step | `AT_HOME` | Reused from |
|---|---|---|
| Request | `method: AT_HOME`, pickup address (saved or typed), refund method | return collection (address snapshot) |
| Approve | stock check, as today | — |
| Collect old goods | assign → driver `PICKED_UP` with a photo, or `FAILED` → assign again | `sales_return_pickups`, `/api/return-pickups` |
| Receive, inspect | staff; receive needs the open attempt `PICKED_UP` | `SalesReturn.MarkReceived` rule |
| Complete (settle) | replacement order DELIVERY to the pickup address; money per the table below; no lot picks | `OrderBuilder`, `OrderConfirmer` |
| Deliver new goods | staff confirm the order when paid and create the delivery note; SALE on a successful attempt; failure → retry | FLOW_2 F2.5 / F2.6 |

**Money** (difference = replacement value − exchange credit, as today):

| Difference | Who pays | How |
|---|---|---|
| > 0 | Farmer | **payOS**, like an online order: the replacement order stays `PENDING_CONFIRMATION` with `remainingToPay` = difference; the Farmer pays it from the order (existing `POST /api/me/payments/payos`). Staff may instead record a payment through the existing staff payment route. Rule D3 holds: the order is confirmed only once paid. |
| = 0 | — | the order is paid by exchange credit and confirmed at once (FEFO reservation) |
| < 0, `CASH_ON_DELIVERY` | store | a CASH refund is created `PENDING`; the store gives the cash to the driver; at delivery the driver hands it over, takes the usual proof photo and the **recipient's signature**, and the refund completes in the same transaction as the delivery attempt |
| < 0, `BANK_TRANSFER` | store | the Farmer entered bank name, account number and account holder; staff transfer the money and attach the **transfer screenshot** and an optional reference at completion; the BANK_TRANSFER refund completes at once |

### Contract changes

**Create** (`POST /api/exchanges`, `POST /api/me/exchanges`), appended fields:
- `method`: `IN_STORE` (default) or `AT_HOME`. `AT_HOME` needs an order with a Farmer profile (walk-in → 422).
- For `AT_HOME`: exactly one of `pickupAddressId` / `pickupAddress` (same fields and validation as return
  collection; a Farmer's saved address resolves through their own user id). The exchange's return is created with
  `collectionMethod = STAFF_PICKUP` and that immutable snapshot.
- For `AT_HOME`: `refundMethod` `CASH_ON_DELIVERY` (default) or `BANK_TRANSFER`, used only if the store owes money.
  `BANK_TRANSFER` requires `refundBank: { bankName ≤ 100, accountNumber 6–30 digits, accountHolder ≤ 150 }`.
- All new fields are part of the request hash (a retry with other values conflicts, as today).

**Staff routes** (additions to `/api/exchanges/{id}`):

| Route | Roles / permission | Body → result |
|---|---|---|
| `POST /assign-pickup` | `Manage`, `EXCHANGES.APPROVE` | `{ storeMemberId, scheduledAt?, note? }` → `ExchangeResponse`; approved `AT_HOME`, before receipt; same rules as return `assign-pickup` |
| `POST /cancel-pickup` | `Manage`, `EXCHANGES.APPROVE` | `{ reason }` → `ExchangeResponse` |
| `POST /method` | `Operate`, `EXCHANGES.RECEIVE` | `{ method, pickupAddressId?, pickupAddress?, refundMethod?, refundBank? }` → `ExchangeResponse`; while REQUESTED / APPROVED and nothing picked up. To `IN_STORE`: the open attempt is cancelled, the snapshot and refund fields are cleared. Staying `AT_HOME` changes only the refund choice; to move the pickup address, switch to `IN_STORE` and back |

**Driver side**: `/api/return-pickups` also lists the pickups of exchange returns; list and detail append
`kind: RETURN | EXCHANGE`.

**Complete** (`POST /api/exchanges/{id}/complete`): `lots` is required for `IN_STORE` only and ignored for `AT_HOME`;
`settlementReference` is optional for both `IN_STORE` and `AT_HOME`, including `BANK_TRANSFER` (default: the
replacement order number); a reference sent blank or a `lots` list sent empty is still a 400; append `refundProofUrl` (required for `AT_HOME` + `BANK_TRANSFER` with a negative difference,
a `delivery-proofs` upload). For `AT_HOME`, in the one transaction owned by Complete:
1. Build the replacement order: FULL_PAYMENT, **DELIVERY**, recipient and address from the return's pickup snapshot;
   EXCHANGE_CREDIT payment and refund as today.
2. Difference ≤ 0: `OrderConfirmer` confirms it now with FEFO lots. Difference > 0: it stays `PENDING_CONFIRMATION`;
   the Farmer is notified (`EXCHANGE_PAYMENT_REQUIRED`).
3. Difference < 0: the refund of the difference as in the money table.
4. The exchange becomes COMPLETED. Its return becomes COMPLETED when its refunds are complete (existing rule), so with
   `CASH_ON_DELIVERY` only after the driver's handover.
   If the accepted return value was entirely applied to debt, inspection already completed the return. Exchange
   settlement preserves that completion and creates the replacement normally; it does not complete the return twice.

**Delivery** (FLOW_2 F2.6): `DeliveryResponse` appends `cashRefund: { refundId, refundNumber, amount, status } | null`
(set for the replacement order of an `AT_HOME` exchange with a CASH refund). `CompleteAttemptRequest` appends
`cashHandedOver` (bool) and `signatureImageUrl` (a `delivery-proofs` upload). An attempt that delivers goods while that
refund is `PENDING` needs both (422 otherwise); it then locks the return (order → return), completes the refund with
reference = delivery number and proof = the signature, completes the return when its refunds are complete, and records
`REFUND_COMPLETED`.

**Response** (`ExchangeResponse`): append `method`, `refundMethod`, `refundBank` (detail only: the owning Farmer and staff
with `EXCHANGES.READ`; never in lists, notifications or audit values), and `replacement: { orderId, orderNumber,
orderStatus, fulfillmentType, remainingToPay } | null`. `return.collection` already carries the pickups. Staff history
items append `actorName`; the Farmer's view keeps actors hidden. Clients derive the label of a COMPLETED `AT_HOME`
exchange: `remainingToPay > 0` → "Chờ thanh toán chênh lệch", order not COMPLETED → "Đang giao hàng mới", else
"Hoàn thành".

### Rules

- `OrderCanceller` refuses an exchange replacement order (422) for the Farmer and for staff: it holds exchange credit.
  A failed delivery attempt leaves the note RETRY_PENDING and is attempted again (existing flow).
- The method cannot change once the goods are picked up or after completion.
- Cancelling or rejecting an `AT_HOME` exchange calls off an ASSIGNED attempt; refused while an attempt is
  `PICKED_UP` and the goods are not received (as for returns).
- Pickups move no stock, debt or money; the delivery note moves stock only on a successful attempt (SALE).
- Locks: original order → return → farmer → lot balances; replacement order → return for the cash handover. One
  transaction and one SaveChanges per mutation.
- The cash the store gives the driver before the trip is not ledgered (out of scope); the refund counts when the Farmer
  receives it.
- Signature and transfer screenshots live in the `delivery-proofs` bucket like other refund proofs.

**Notifications.** Pickup events reuse `RETURN_PICKUP_*` (texts name the exchange when the return belongs to one);
`EXCHANGE_PAYMENT_REQUIRED` goes to the Farmer when a replacement order waits for the difference; the replacement
delivery and the refund reuse the existing `DELIVERY_*` and `REFUND_COMPLETED` notifications.

**Permissions.** No new codes: `EXCHANGES.APPROVE` / `EXCHANGES.RECEIVE` for the new staff routes; drivers already hold
`RETURN_PICKUPS.*` and the delivery permissions.

**Clients.**
- Farmer app and web: the request form offers "Mang hàng đến cửa hàng" or "Đổi tại nhà" with the address picker of the
  return form, and "Nhận tiền hoàn" (cash via the driver or bank transfer + the three bank fields). The detail shows the
  pickup trips, the derived label, a "Thanh toán chênh lệch" button that opens payOS for the replacement order, and the
  refund. The Farmer web policy page states that bank details are kept only for an exchange refund by transfer.
- Management web: method, address and refund choice on the exchange detail; assign / cancel pickup (the return detail's
  block); the completion dialog per money case (no lot picks for `AT_HOME`; bank details with copy buttons, screenshot
  upload and reference for a transfer); the replacement order block with a link to confirm it and create the delivery
  note; "giao kèm tiền mặt" on the delivery note; the driver web asks for the cash handover and a signature.
- Delivery app: the exchange label on pickups; on a delivery with a pending cash refund, the amount to hand over, a
  confirmation and a signature pad.

**Acceptance checks.** Create `AT_HOME` with a saved and a typed address, refused for a walk-in order, bank fields
validated; receive refused before `PICKED_UP`; method change guards; complete with difference > 0 leaves the order
pending with the right `remainingToPay`, a (simulated) payOS payment then confirm, delivery and SALE; = 0 confirms at once;
< 0 cash creates a PENDING refund, an attempt without signature is refused, with it the refund and the return complete;
< 0 transfer needs screenshot (reference optional) and completes at once; replacement order cancel refused; repeated
completion returns the completed result; `IN_STORE` and old clients unchanged.

## Approved extension: settle by the original order's payment, exchange at home in one trip (2026-12-07)

Decided by the user on 2026-12-07 (docs PR #78); implemented in the backend with migration `ExchangeOneTrip`. Where this
section conflicts with the sections above, this section wins. Exchanges created before it (`originalSettlement` null)
keep the earlier rules; two-trip `AT_HOME` exchanges already in progress finish on the old flow.

### Why

Today the money of an exchange depends only on the method: `IN_STORE` is always cash at the counter, `AT_HOME` is
payOS / bank transfer / cash via the driver, and the replacement order is always `FULL_PAYMENT`. A Farmer who bought on
credit therefore has to pay cash for a more expensive replacement, and an exchange at home needs two trips plus a wait
for payment after the old goods are already at the store.

### Terms

- **Return value** = value of the old goods accepted for the exchange (snapshot prices, as today).
- **Difference** = replacement value − return value. `> 0` the Farmer owes; `= 0` equal exchange; `< 0` the store owes.
- **Original settlement** = how the original order was settled: `CREDIT`, `FULL_PAYMENT` paid by payOS (online), or
  `FULL_PAYMENT` paid in cash at the counter (walk-in included).

### Money rules (both methods)

| Original settlement | Difference > 0 | Difference < 0 |
|---|---|---|
| `CREDIT`, debt outstanding | Added to the Farmer's debt | Reduces the debt; any part above the outstanding debt is refunded by bank transfer (screenshot + optional reference) |
| `CREDIT`, debt fully paid | Added as new debt | Refunded by bank transfer (screenshot + optional reference) |
| payOS (online) | Paid by payOS **before** the goods go out | Store transfers the money itself and records the screenshot + optional reference |
| Cash at the counter | At home: payOS before the goods go out. At the counter: cash | At home: cash through the driver (recipient signs) or bank transfer, Farmer's choice. At the counter: cash |

At the counter every non-debt difference is cash, whatever the original (the Farmer is there).

Difference = 0: the replacement is paid by exchange credit, for every settlement.

For every exchange under these rules the **exchange credit pays the replacement first** (`EXCHANGE_CREDIT`, up to the
return value); only the return value the replacement does not use is posted to the original order's debt
(`DebtReturnPosting`, capped), and what that debt cannot take is refunded. This replaces "debt first" for exchanges; plain
returns keep it. For a `CREDIT` original with difference > 0 the replacement is a `CREDIT` order and the unpaid rest
becomes a new debt on successful fulfillment (existing debt rule); otherwise the replacement is `FULL_PAYMENT`.
Examples, return value 300k:

| Debt before | Replacement | Result |
|---|---|---|
| 500k | 350k | debt 550k |
| 500k | 200k | debt 400k |
| 50k | 200k | debt 0, store transfers 50k |

**Credit limit.** A difference added to debt must fit the available credit (limit − outstanding debt − active credit
reservations); otherwise the exchange is **refused** (422, `errors.credit`). Checked on create and approval, and again
under the customer lock when the `CREDIT` replacement is confirmed (credit reservation).

### Exchange at home in one trip (Farmer app)

The Farmer app offers only exchange at home. The driver brings the new goods and takes the old ones in the same visit.

1. **Request** (Farmer app): old lines (all of them go back: all or nothing), replacement lines, the address, and the
   refund choice. The difference is known now and returned as `difference`. When the store will owe money on an
   `ONLINE` original, or on a `CREDIT` original whose outstanding debt cannot take it, the refund must be
   `BANK_TRANSFER` with the bank details (422 `errors.refundMethod` otherwise).
2. **Approve** (owner/admin): stock check and credit-limit check. The replacement DELIVERY order is created.
3. **Pay first** if difference > 0 and the original is not `CREDIT`: the Farmer pays the difference by payOS from the
   order. The order is confirmed (FEFO reservation) only once paid (rule D3). Unpaid after **3 days** → the exchange and
   the replacement order are cancelled automatically; nothing has moved, so there is no refund.
   `CREDIT` originals and difference ≤ 0 are confirmed at approval.
4. **Delivery note** and assignment as for any delivery (FLOW_2 F2.5).
5. **At the door** — the check happens **outside the system**: the driver video-calls a store staff member, who looks at
   the old goods and decides on the spot. The driver then records one of:
   - **Exchange done**: hands over the new goods, takes the old ones, proof photo; for a cash refund also the cash
     handover + recipient's signature. In one transaction: SALE for the replacement, the exchange's return becomes
     RECEIVED with every line accepted at the snapshot value, debt/payment/refund posted per the money rules, exchange
     COMPLETED.
   - **Not exchanged** (option A — all or nothing): any old item fails → no exchange this trip. Reason + photo required.
     The driver brings the new goods back; the replacement order and the exchange are cancelled, the reservation is
     released, and a payOS payment already made is refunded by bank transfer (screenshot + optional reference).
6. **Old goods into stock**: on "exchange done" the old goods are restocked (RETURN_IN, RESELLABLE at the original cost)
   in the same transaction. Goods accepted at the door are accepted: the value is not changed afterwards. A defect found
   back at the store is the store's loss and is handled as a stock write-off, not by reopening the exchange.
7. **Transfer owed by the store** (`ONLINE`, or `CREDIT` above the debt): a PENDING bank-transfer refund; staff transfer
   it and record the reference and screenshot with `POST /api/exchanges/{id}/complete-refund`. The return completes then.

### At the counter (staff)

The Farmer comes to the store without an app request: staff create the exchange on the management web and approve,
inspect and complete it in one sitting (as `IN_STORE` today). Money per the table above; a refund is cash at the counter.
Farmer-Web keeps its current `IN_STORE` / `AT_HOME` choice for now (focus on the mobile app).

### Contract

- **Exchange create / method change**: unchanged fields; `AT_HOME` now means one trip. Pickup routes
  (`assign-pickup`, `cancel-pickup`), `receive`, inspection and `complete` are refused for a one-trip exchange (422).
- **Approve** (one trip): creates the replacement DELIVERY order (`replacement` in the response): `CONFIRMED`, or
  `PENDING_CONFIRMATION` with `remainingToPay` = difference and `settlement.paymentDueAt` (payOS from the order; staff
  confirm it once paid, as before). `EXCHANGE_PAYMENT_REQUIRED` tells the Farmer, again after 1 day.
- **Cancel** (staff, approved one trip): voids the replacement order first; refused while a delivery note of it is open.
- `ExchangeResponse.settlement`: `{ oneTrip, originalSettlement (CREDIT | ONLINE | CASH | null), paymentDueAt,
  doorDecidedByName, doorFailureReason, doorProofUrl (staff only), transferDue, cashAtDoor }`.
- `POST /api/exchanges/{id}/complete-refund` (`EXCHANGES.COMPLETE`): `{ settlementReference?, refundProofUrl }` → completes
  the pending bank-transfer refund of a completed exchange.
- **Delivery** (FLOW_2 F2.6): `DeliveryResponse.exchange` = `{ exchangeId, returnNumber, oldItems: [{ productName,
  packagingName, quantity }], cashAtDoor, deciders: [{ userId, fullName, role }] }` on the delivery of a one-trip
  replacement, null otherwise. `CompleteAttemptRequest.exchangeDecidedBy` (a STORE_OWNER / SALES_STAFF user of the
  store) is required for both outcomes:
  - exchange done: every allocation delivered in full (422 otherwise), receiver + proof photo as usual, and
    `cashHandedOver` + `signatureImageUrl` when `cashAtDoor` > 0;
  - not exchanged: nothing delivered, `failureReasonCode` `EXCHANGE_REFUSED` (new code, only for these deliveries),
    `note` (why) and `proofImageUrl` (photo of the old goods). The attempt fails and the exchange becomes `REJECTED`
    (its return `CANCELLED`). Issued replacement goods remain with the driver; restarting or redispatching is blocked.
    Store staff confirm physical receipt with `POST /api/deliveries/{id}/receive-remainder` before the delivery and
    replacement order are cancelled. That transaction posts RETURN_IN, releases credit and returns exchange credit
    noncash (payOS funds become a PENDING bank-transfer cancellation refund). Historical notes without issued stock
    can still be cancelled at refusal without a physical stock return.
- **Auto-cancel**: background task `ExpireUnpaidExchanges` (hourly; `BackgroundJobs:ExpireUnpaidExchanges`, default on)
  cancels a one-trip exchange whose replacement is still unpaid 3 days after approval (`ORDER_CANCELLED` automatic).

### Schema

Migration `ExchangeOneTrip` (additive): `sales_exchanges.one_trip` (bool, default false), `original_settlement`
(varchar 20, CHECK CREDIT/ONLINE/CASH), `payment_due_at`, `payment_reminded_at`, `door_decided_by` (FK users),
`door_failure_reason`, `door_proof_url`; CHECKs `one_trip_method` and `door_refusal`; the `completion` CHECK lets a
one-trip exchange hold its replacement before completion. The downgrade refuses once such exchanges exist.

### Still to do in the clients
- Farmer app: remove the "bring to store" choice; show "pay the difference" before delivery and the door result.
- Delivery app: on an exchange delivery, "Exchange done" / "Not exchanged" with reason and photo, cash handover +
  signature when a cash refund is due.
- Management web: counter exchange in one sitting; credit-limit message; exchange deliveries and their door results.

### Decided details (user, 2026-12-07)

1. The Farmer has **3 days** to pay the difference (N = 3), with a reminder after 1 day; then auto-cancel.
2. The decision on the video call is made by the **store owner or a sales staff member**.
3. The driver records who decided by picking that staff member from a list; this is the record of the decision.
