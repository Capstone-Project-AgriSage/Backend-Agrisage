# Flow L2 — Online Order, payOS and Delivery (owner: Teammate 2)

Version 2.0 — 2026-10-03. Conventions, shared shapes, interfaces and ownership rules: [README.md](README.md).
Sources: `DATABASE_DESIGN.md` §3–4, §32–43, §36, §7.3–7.4, §XVII, §35.4–35.5, §35.18; `BUSINESS_RULES.md`.

L2 covers the Farmer side (profile, addresses, cart, online order, payOS) and the delivery side (delivery notes,
assignment, trips, failures and incidents). It reuses L1's `OrderBuilder`, `PaymentAllocator`, `OrderCanceller` and
`FulfillmentPostingService` (README §4.9).

---

## 1. Demo script

| # | Step (screen) | API | Effect |
|---|---|---|---|
| 1 | Farmer fills the profile and adds a farm address | `PUT /api/me/profile`, `POST /api/me/addresses` | first address = default |
| 2 | Farmer fills the cart | `POST /api/me/cart/items` | prices recalculated on every read |
| 3 | Farmer checks out for delivery | `POST /api/me/orders` (`DELIVERY`, `addressId`) | order `PENDING_CONFIRMATION`, cart CONVERTED |
| 4 | Farmer pays online | `POST /api/me/payments/payos` → payOS page → webhook | payment PAID + ORDER allocation |
| 5 | Sales confirms (L1) | `POST /api/orders/{id}/confirm` | stock reserved FEFO |
| 6 | Sales creates two delivery notes (two trips) and assigns a driver | `POST /api/deliveries`, `POST /{id}/assign` | `DL-…` notes, lot allocations from the reservation |
| 7 | Driver leaves and delivers part of trip 1 (customer absent for the rest) | `POST /{id}/dispatch`, `POST /{id}/attempts`, `POST /api/files/delivery-proofs`, `POST /{id}/attempts/{attemptId}/complete` | SALE movement for the delivered part only, delivery `RETRY_PENDING` |
| 8 | Driver reports a damaged bag | `POST /{id}/incidents`, later `POST /{id}/incidents/{incidentId}/resolve` | incident linked to an L4 stock adjustment |
| 9 | Second attempt succeeds; trip 2 delivered | attempts again | order `COMPLETED` |
| 10 | Farmer follows the deliveries; owner reads the delivery report | `GET /api/me/orders/{id}/deliveries`, `GET /api/reports/deliveries` | |

---

## 2. Tasks

| Task | Content | Depends on | Delivers to |
|---|---|---|---|
| F2.1 | Farmer profile, addresses, staff customer views, store-managed Farmer accounts | — | L1 (`addressId`, REGISTERED customers), L3 |
| F2.2 | Farmer cart | F1.1 resolver (tests may fake it) | F2.3 |
| F2.3 | Online checkout, my orders, Farmer cancel | M1 (`OrderBuilder`), F1.6 for cancel | — |
| F2.4 | payOS adapter, links, cancel, sync, webhook | F1.3 (`PaymentAllocator`) for the allocation part | F1.6 (cancel links), L3 (online debt repayment) |
| F2.5 | Delivery notes | F1.4 (reservation) | F2.6 |
| F2.6 | Delivery attempts and incidents | M2 (`FulfillmentPostingService`), F4.2 for incident adjustments | — |
| F2.7 | **New** Farmer delivery tracking, delivery report | F2.6 | — |
| F2.8 | **New** Live delivery location: the driver's position and route while an attempt is in progress (§9a) | F2.6 | — |

---

## 3. F2.1 — Farmer profile, addresses and customers

### 3.1 Farmer (`FARMER`)

| Method | Route | Body | Response |
|---|---|---|---|
| GET | `/api/me/profile` | — | `200 FarmerProfileResponse` |
| PUT | `/api/me/profile` | `{ fullName, dateOfBirth?, gender? }` | `200 FarmerProfileResponse` |
| GET | `/api/me/addresses` | — | `200 AddressResponse[]` |
| POST | `/api/me/addresses` | `AddressRequest` | `201 AddressResponse` |
| PUT | `/api/me/addresses/{id}` | `AddressRequest` | `200 AddressResponse` |
| DELETE | `/api/me/addresses/{id}` | — | `204` (soft delete) |
| POST | `/api/me/addresses/{id}/set-default` | — | `200 AddressResponse` |

`AddressRequest` = `DeliveryAddressRequest` (README §2) plus `addressType: "HOME | FARM | OTHER"` and
`isDefault: boolean`.

`AddressResponse`: `id, recipientName, recipientPhone, addressLine, ward, district, province, latitude,
longitude, addressType, isDefault, createdAt`.

`FarmerProfileResponse`:

```json
{
  "farmerProfileId": "uuid", "userId": "uuid",
  "fullName": "Nguyễn Văn A", "phoneNumber": "0901234567", "email": null,
  "dateOfBirth": "1980-05-01", "gender": "MALE",
  "customerGroup": { "id": "uuid", "code": "REGULAR", "name": "Khách quen" },
  "createdAt": "…"
}
```

Rules:
- `gender`: `MALE | FEMALE | OTHER | null`. Phone and email are not changed here (Auth concern).
- At most one default address (design §4). The first address becomes default; `set-default` or
  `isDefault: true` moves the flag in the same transaction; deleting the default leaves no default.
- At most 10 active addresses per Farmer (422 beyond).
- Another user's address id → 404.
- `farmer_profiles.notes` is a staff note: not visible or editable by the Farmer.
- `customerGroup` = current assignment, or the default group (decision B-D2).

### 3.2 Staff

| Method | Route | Roles | Body | Response |
|---|---|---|---|---|
| POST | `/api/customers` | Operate | `CreateCustomerRequest` | `201 CustomerResponse` |
| GET | `/api/customers` | Operate | query: `search` (name, phone, email), `customerGroupId`, `hasOutstandingDebt`, `page`, `pageSize` | `200 PagedResult<CustomerListItem>` |
| GET | `/api/customers/{farmerProfileId}` | Operate | — | `200 CustomerResponse` |
| PUT | `/api/customers/{farmerProfileId}` | Operate | `{ dateOfBirth?, gender?, notes? }` | `200 CustomerResponse` |
| GET | `/api/customers/{farmerProfileId}/addresses` | Operate | — | `200 AddressResponse[]` |

**Customer id = `farmerProfileId`** everywhere, because orders, credit and debt all reference
`farmer_profiles.id`. The `userId` is returned for information only.

`CustomerListItem`: `farmerProfileId, userId, fullName, phoneNumber, email, accountStatus,
customerGroup {id, code, name}, creditStatus (null if no profile), creditLimit, outstandingBalance, createdAt`.

`CustomerResponse` = `FarmerProfileResponse` + `notes`, `accountStatus`, `addresses[]`,
`credit` (L3's `CreditSummaryResponse` or `null`), `debt` (L3's `DebtAccountResponse` or `null`).

Cross-flow fields: `creditStatus`, `creditLimit`, `outstandingBalance` and `hasOutstandingDebt` are plain reads of
`farmer_credit_profiles` / `debt_accounts` (null when absent). `credit` and `debt` are returned as `null` by F2.1;
L3 fills them when F3.2 / F3.4 exist (a small PR on L2's customer query, agreed between the two owners).

**Store-managed Farmer account (decision B-D1)** — for farmers who cannot register in the app themselves
but must be REGISTERED customers (customer group prices, credit, debt):

`CreateCustomerRequest`:

```json
{
  "fullName": "string, required, ≤150",
  "phoneNumber": "string, required (normalized like registration)",
  "email": "string ≤255 | null",
  "dateOfBirth": "date | null",
  "gender": "MALE | FEMALE | OTHER | null",
  "notes": "string ≤1000 | null",
  "customerGroupId": "uuid | null",
  "address": "AddressRequest | null"
}
```

- One transaction: `User` (role FARMER, status ACTIVE, `phone_verified = false`) + `FarmerProfile`
  (+ group assignment when `customerGroupId` is given, + first address when `address` is given).
- The phone number is required (the farmer's identifier at the counter); phone / email already used → 409,
  exactly like self-registration (same normalization, same unique indexes).
- **No usable password:** `password_hash` is the hash of a random 32-byte secret that is never stored in
  clear, shown or logged. Nobody — staff included — can sign in to this account yet; the counter flows use
  the `farmerProfileId`.
- The farmer takes over the account later by verifying the phone number and setting a password, through the
  OTP / forgot-password flow that is still waiting for the mentor's decision on Auth. Until that flow exists,
  self-registering with the same phone answers 409 ("this phone already has a store account, ask the store").
- The action is written to `audit_logs` (actor, new user id; never the secret).

---

## 4. F2.2 — Farmer cart (`FARMER`) — done

The cart never stores prices: every response recalculates them through `IPriceResolver` (README §4.1).
One ACTIVE cart per Farmer per store; it is created on first use. Walk-in customers have no cart.

| Method | Route | Body | Response |
|---|---|---|---|
| GET | `/api/me/cart` | — | `200 CartResponse` (empty cart if none) |
| POST | `/api/me/cart/items` | `{ storeProductId, productPackagingId, quantity }` | `200 CartResponse` |
| PUT | `/api/me/cart/items/{itemId}` | `{ quantity }` | `200 CartResponse` |
| DELETE | `/api/me/cart/items/{itemId}` | — | `200 CartResponse` |
| DELETE | `/api/me/cart` | — | `204` (cart → ABANDONED) |

- POST with a product+packaging already in the cart **adds** to its quantity (one line per pair).
- `quantity` > 0, integer packaging units.
- Only sellable store products of ACTIVE products and ACTIVE **sale** packagings (`isSaleUnit`), else 422.

`CartResponse`:

```json
{
  "id": "uuid | null",
  "items": [
    {
      "id": "uuid", "storeProductId": "uuid", "productPackagingId": "uuid",
      "sku": "SKU-001", "productName": "…", "packagingName": "Bao 25kg", "imageUrl": "… | null",
      "quantity": 2,
      "unitPrice": 250000.00, "lineTotalAmount": 500000.00,
      "isAvailable": true, "unavailableReason": null,
      "stockStatus": "ENOUGH | NOT_ENOUGH | OUT_OF_STOCK | null", "stockNote": "string | null"
    }
  ],
  "subtotalAmount": 500000.00,
  "priceListId": "uuid | null"
}
```

`isAvailable = false` (with a reason such as `NOT_SELLABLE`, `NO_PRICE`) when the line can no longer be
ordered; checkout then fails with 422 until the line is removed. Available stock is **not** promised by
the cart (it is only reserved at confirmation, F1.4), but every available line carries `stockStatus` (2026-12-06):
the FEFO allocation of all cart lines, respecting eligible lots and whole/loose packaging, determines that status.
`stockNote` is the Vietnamese text to show under a line that is not `ENOUGH`
("Quy cách này hiện đã hết hàng sẵn bán.", "Cửa hàng chỉ còn đủ 2 Hộp 6 chai.", or, for several packagings of one product, that
together they exceed the stock). Unavailable lines have `null`.

Farmer purchase availability (2026-12-11): catalog detail `packagings[].availableQuantity` and cart
`items[].availableQuantity` report the maximum purchasable quantity in that selling packaging, after reservations,
lot eligibility and the same FEFO/whole-package/loose-unit rules as confirmation. No lot, cost or reservation details
are public. A zero count disables purchase; the cart must refresh stock when reopened/resumed and before checkout,
show "Hết hàng" for an exhausted line, and block its payment. Adding/increasing a cart line beyond stock returns 422;
existing lines stay in the cart if stock later runs out. Checkout and payOS creation recheck the complete demand on
the server, including mixed packaging variants of one product. The cart itself does not reserve stock.

---

## 5. F2.3 — Online checkout and my orders (`FARMER`) — done

| Method | Route | Body | Response |
|---|---|---|---|
| POST | `/api/me/orders` | `CheckoutRequest` | `201 OrderResponse` |
| GET | `/api/me/orders` | query: `status`, `fromDate`, `toDate`, `page`, `pageSize` | `200 PagedResult<OrderListItem>` |
| GET | `/api/me/orders/{id}` | — | `200 OrderResponse` |
| POST | `/api/me/orders/{id}/cancel` | `{ reason? }` | `200 OrderResponse` |

`CheckoutRequest`:

```json
{
  "source": "FARMER_WEB | FARMER_MOBILE",
  "settlementType": "FULL_PAYMENT | CREDIT",
  "fulfillmentType": "PICKUP | DELIVERY",
  "addressId": "uuid | null",
  "deliveryAddress": "DeliveryAddressRequest | null",
  "note": "string ≤1000 | null"
}
```

- Lines come from the ACTIVE cart; empty cart → 422. The order is built with L1's `OrderBuilder` (no price
  overrides: `unitPrice` = suggested). The cart becomes CONVERTED with `convertedOrderId`, in the same transaction.
- **Stock is checked, not reserved (2026-12-06).** The Farmer pays before the store confirms, so checkout refuses
  (422, `errors["items[i]"]` per short line, the cart unchanged) when a line is not `ENOUGH` under the cart's rule
  above, for `FULL_PAYMENT` and `CREDIT` alike. The message names the lines and asks to lower the quantity or remove
  the line. Two Farmers can still race for the last units; the store then refuses the confirmation and cancels.
- DELIVERY needs exactly one of `addressId` (one of the Farmer's own addresses, copied as a snapshot) or
  `deliveryAddress`.
- Snapshot at creation: customer group, price list, customer name and phone, address, and per line SKU,
  name, packaging name, conversion, suggested price.
- A Farmer only sees and cancels their own orders (someone else's id → 404, not 403, to avoid leaking ids).
- Cancel only while `PENDING_CONFIRMATION`, otherwise 422; it runs L1's `OrderCanceller` (a PENDING payOS link is
  cancelled, a PAID payment gets a PENDING refund request).
- **Unpaid online orders expire (P3, 2026-12-05).** A `FARMER_WEB` / `FARMER_MOBILE` order with `FULL_PAYMENT` that stays
  `PENDING_CONFIRMATION` for 24 hours after it was placed and after its last payment attempt, with no PAID,
  PARTIALLY_REFUNDED or REFUNDED payment, is cancelled by the background task `ExpireUnpaidOrders` (hourly;
  `BackgroundJobs:ExpireUnpaidOrders`, default on) through `OrderCanceller`. A payment still PENDING is closed by the
  canceller, which asks payOS first: a link payOS reports PAID stops the cancellation until the payment is synced. The order
  keeps `cancelledBy` = the Farmer who placed it (there is no system user) and the reason
  `Tự động hủy: đơn chưa được thanh toán sau 24 giờ.`; the audit row `ORDER_CANCELLED` has no actor and
  `{ automatic: true, unpaidHours: 24, orderNumber }`, and tells the Farmer ("Đơn hàng đã tự hủy") and the store team.
  CREDIT orders, counter orders and exchange replacements are never expired.
- `GET /api/me/orders/{id}/payments` (with refunds) is L1's route (FLOW_1 §5).

---

## 6. F2.4 — payOS — done

Verified against the payOS .NET SDK `payOS` 2.1.0 and its earlier use in the team's NutriPlan project
(2026-10-02). Items marked *(verify)* come from the payOS documentation and must be checked against the
store's payOS account before go-live.

| Method | Route | Roles | Body | Response |
|---|---|---|---|---|
| POST | `/api/me/payments/payos` | FARMER | `PayOsPaymentRequest` | `201 PayOsPaymentResponse` |
| POST | `/api/payments/payos` | Operate | `PayOsPaymentRequest` (+ `farmerProfileId` for debt) | `201 PayOsPaymentResponse` |
| POST | `/api/me/payments/{id}/cancel` | FARMER | — | `200 PaymentResponse` (own PENDING) |
| POST | `/api/payments/{id}/sync` | Operate; FARMER own | — | `200 PaymentResponse` |
| POST | `/api/payments/payos/webhook` | anonymous | payOS payload | `200` / `400` |

`PayOsPaymentRequest`:

```json
{
  "paymentContext": "ORDER_PAYMENT | DEBT_REPAYMENT",
  "orderId": "uuid | null",
  "amount": "number | null"
}
```

A payOS debt repayment has no entry selection: it is allocated oldest due date first when PAID (decision C-D1;
the app shows the split with L3's `allocation-preview`). Choosing specific debt entries is done in cash at the
counter (F1.3).

`PayOsPaymentResponse`: `{ paymentId, paymentNumber, amount, checkoutUrl, qrCode, providerOrderCode,
expiresAt, status }`. `qrCode` is the VietQR payload string (the client renders it as a QR image).

### 6.1 Facts about payOS that shape the rules

| Fact | Consequence |
|---|---|
| `amount` is an integer (VND, `long`) for links, webhooks and status queries | a payOS payment amount must be whole VND (rule below) |
| `orderCode` is a positive `long`, unique per merchant; the SDK refuses values > 9007199254740991 | server-generated, never reused, unique index on `provider_order_code` |
| Create-link signature = HMAC-SHA256(checksum key, `amount=…&cancelUrl=…&description=…&orderCode=…&returnUrl=…`) | computed by the SDK, never by clients |
| Webhook body = `{ code, desc, success, data { orderCode, amount, description, reference, transactionDateTime, paymentLinkId, code, desc, counterAccount… }, signature }`; signature = HMAC-SHA256 over the `data` fields sorted by name | verified with the SDK (`Webhooks.VerifyAsync`); paid = `success` and `data.code == "00"` |
| Links can expire (`expiredAt`, unix seconds); link statuses PENDING, PROCESSING, PAID, UNDERPAID, CANCELLED, EXPIRED, FAILED | every link gets an expiry; the status query (`PaymentRequests.GetAsync(orderCode)`) is used for reconciliation |
| A link can be cancelled by order code with a reason (`PaymentRequests.CancelAsync`) | cancellation goes to payOS first, then locally |
| `returnUrl` / `cancelUrl` receive query parameters (`code`, `id`, `cancel`, `status`, `orderCode`) from a browser redirect | never trusted: the frontend only reads `orderCode` and asks our API |
| The webhook URL is registered once per payment channel (payOS dashboard or `Webhooks.ConfirmAsync(url)`); payOS calls it with a test payload and expects 2xx | the endpoint answers 200 to the test call; it needs a public HTTPS URL (a tunnel such as ngrok or cloudflared in development) |
| `description` at most 25 characters, at most 9 when the receiving bank account is not linked through payOS *(verify)* | description = payment number without dashes, e.g. `PM202610020001` (14 chars); if the account needs ≤ 9, use the last 9 digits of `orderCode` |
| No separate sandbox *(verify)*: tests use real small transfers | real payOS tests are opt-in (like `RealStorageFact`) and never run in CI |

### 6.2 Rules

- ORDER: `amount` defaults to the order's remaining amount to pay; a Farmer only pays their own orders.
  DEBT: `amount` required (≤ balance); a Farmer only pays their own debt.
- **Whole VND only (decision C-D9):** a payOS amount with a fractional part is refused (422); the fraction
  is paid in cash.
- Creates a PENDING PAYOS payment with a new `providerOrderCode` (time-based + random suffix, retried on a
  unique clash), the description of §6.1, `expiredAt = now + PayOS:LinkExpiryMinutes` (default 30), then
  `IPaymentGateway.CreatePaymentLinkAsync`. The target order is stored in `payments.order_id`; a debt
  repayment is allocated oldest due date first when PAID (decision C-D1). If payOS refuses, the payment is
  marked FAILED and the API answers 503 without provider details.
- At most one PENDING payOS payment per order: a new request cancels the previous link first.
- **Stock re-check (2026-12-06).** For a `FARMER_WEB` / `FARMER_MOBILE` order still `PENDING_CONFIRMATION` (nothing
  reserved yet), a new ORDER link is refused (422, per-line `errors`, no payment created) when the remaining
  quantities are no longer covered by sellable stock; the message asks the Farmer to cancel and order again or to call
  the store. A confirmed order has its stock reserved and is not re-checked.
- Cancel: `PaymentRequests.CancelAsync(orderCode, reason)` at payOS, then `Payment.Cancel`. If payOS reports
  the link as already PAID, nothing is cancelled and the payment is synced instead.
- `POST /{id}/sync` queries `GetAsync(orderCode)`: EXPIRED / CANCELLED / FAILED → payment FAILED / CANCELLED;
  PAID → decision C-D8; PENDING / PROCESSING → unchanged. After the redirect the client polls
  `GET /api/me/payments/{id}` and may call `sync` once the link has expired.
- Secrets `PayOS:ClientId`, `PayOS:ApiKey`, `PayOS:ChecksumKey` only in User Secrets / environment /
  `appsettings.Local.json`, never in committed `appsettings*.json`, never logged; `PayOS:ReturnUrl`,
  `PayOS:CancelUrl`, `PayOS:LinkExpiryMinutes` are not secret. Missing configuration → 503 on payOS endpoints only
  (like Storage).
- Adapter (decision C-D7): `Infrastructure/Payments/PayOsPaymentGateway` wraps the SDK `PayOSClient`
  (shared `HttpClient`; `MaxRetries = 0` for link creation so a timeout never creates two links; an
  uncertain result is resolved with `GetAsync(orderCode)`).
- `IPaymentGateway` changes in F2.4 (nobody implements it yet): `VerifyWebhookAsync` (the SDK verification is
  async; no `.Result`), `GetPaymentLinkAsync(orderCode)`, `CancelPaymentLinkAsync(orderCode, reason)`,
  `ExpiresAt` and `QrCode` in the create request/result, `long` amounts at the adapter boundary.

### 6.3 Webhook (one transaction, idempotent, design §36)

1. Body without `data` or `signature` (registration test, health check) → `200`, nothing changes.
2. `VerifyWebhookAsync`: invalid signature → `400` and a warning log (no payload values).
3. Lock the payment by `providerOrderCode` (`IRowLockService.LockPaymentAsync`, added by F2.4).
   Unknown code (including the registration test order) → `200` + information log.
4. Already PAID (duplicate delivery) → `200`, nothing changes.
5. `data.amount` ≠ payment amount → `200`, payment stays PENDING, error log for staff follow-up. An
   overpayment is not accepted as paid. A status query answering `UNDERPAID` with money received is treated the same.
   **Once the link has expired (P2, 2026-12-05)** — `expiresAt` kept in `provider_metadata` when the link was made — the
   payment is closed as FAILED instead (audit `PAYMENT_FAILED` with `{ reason: AMOUNT_MISMATCH, expectedAmount,
   paidAmount, linkStatus }`, which tells the Farmer and sales staff): the reconciler stops asking payOS and the Farmer can
   start a new payment. The money is never applied; the store handles it by hand from the step 9 alert. A webhook that
   arrives before expiry leaves the payment PENDING; the status query (sync, or the reconciler when
   `BackgroundJobs:ReconcilePayments` is on — needed with real payOS) closes it after expiry.
6. Paid (`success` and `data.code == "00"`) → `MarkPaid(PAYOS_WEBHOOK, providerTransactionId = data.reference)`,
   raw `data` stored in `provider_metadata`, then L1's `PaymentAllocator` (ORDER allocation to `payments.order_id`
   + `ICreditReservationAdjuster`, or `IDebtRepaymentPosting` with no explicit allocations = oldest due first).
   Not paid → `MarkFailed`.
7. Paid for a payment cancelled locally → `200`, critical log (money received on a cancelled payment) for
   manual handling; nothing is allocated automatically.
8. Unexpected exception → `500` so payOS retries; business rejections after a valid signature never answer
   4xx, so payOS does not retry them forever.
9. **Money to check by hand (2026-12-04).** Steps 5 and 7, and money paid that the allocation refuses (nothing of the
   settlement is kept), also write the audit action `PAYMENT_NEEDS_REVIEW` on the payment with `{ kind: AMOUNT_MISMATCH |
   PAID_AFTER_CLOSE | NOT_APPLIED, paymentNumber, expectedAmount, paidAmount, providerOrderCode, reference, status,
   orderId }`, once per payment and kind (webhook retries and the reconciler add no second one). It notifies the store
   owners and sales staff (notification type `PAYMENT_NEEDS_REVIEW`), never the Farmer. The same applies when the
   status query (sync, reconciler) finds the money.

### 6.4 Simulated payments (test environment only)

Real payOS needs keys and a public webhook URL, so the whole online flow can also be run with a simulated gateway:
`PayOS:Mode = Simulated` (default `Real`; user secrets, `appsettings.Local.json` or the environment variable `PayOS__Mode`).

- Only the gateway changes: `SimulatedPaymentGateway` replaces the payOS adapter and moves no money. A paid link is applied by
  `PayOsPaymentService` through the normal status-query path (`SettleAsync`, `confirmedVia = STATUS_QUERY`), so the allocation,
  the audit rows and the order rules are the real ones. Nothing in the business code knows about the simulation.
- `POST /api/payments/{id}/simulate-paid` (Operate, or a Farmer for their own payment, others 404) marks the payment's simulated link
  paid and settles it; `200 PaymentResponse`. An already PAID payment is returned unchanged. It exists only in this mode: otherwise
  **404** for every role. A payment that is not PENDING → `422`; a payment whose link the API no longer knows (state is in memory,
  so a restart forgets it) → `422`, start the payment again.
- The `checkoutUrl` of a simulated link is the `PayOS:ReturnUrl` with `?simulated=1&orderCode=…` added, `qrCode` is `SIMULATED`, and
  `providerPaymentLinkId` starts with `sim-`: the web app shows its test button when `simulated=1` is in the URL, and a simulated
  payment is recognisable in the database.
- The API **refuses to start** with `Simulated` outside Development unless the demo server explicitly sets
  `PayOS:AllowSimulatedOutsideDevelopment=true` (lead request, 2026-12-01). This keeps the server in Production while allowing
  payments without money; it does not expose Development pages or change roles/ownership. Real payment deployments keep
  `PayOS:Mode=Real` (default). An unknown `PayOS:Mode` is still a startup error.

Kept from NutriPlan: SDK verification, `success && code == "00"`, a link expiry, 200 for the registration
test. Not repeated: cancelling a payment because the return URL says `cancel=true` (only payOS's own cancel or
status API changes a payment here), accepting `amount ≥` as paid, no row lock against duplicate concurrent
webhooks, returning raw exception messages to clients.

---

## 7. F2.5 — Delivery notes — done

| Method | Route | Roles | Body | Response |
|---|---|---|---|---|
| POST | `/api/deliveries` | Operate | `CreateDeliveryRequest` | `201 DeliveryResponse` |
| GET | `/api/deliveries` | Read* | `DeliveryListRequest` (query) | `200 PagedResult<DeliveryListItem>` |
| GET | `/api/deliveries/{id}` | Read* | — | `200 DeliveryResponse` |
| GET | `/api/orders/{id}/deliveries` | Operate | — | `200 DeliveryListItem[]` |
| POST | `/api/deliveries/{id}/assign` | Operate | `{ assignedToUserId }` | `200 DeliveryResponse` |
| PUT | `/api/deliveries/{id}/items/{itemId}/lots` | Operate | `ChangeLotsRequest` | `200 DeliveryResponse` |
| POST | `/api/deliveries/{id}/dispatch` | Operate | — | `200 DeliveryResponse` |
| POST | `/api/deliveries/{id}/cancel` | Operate | `{ reason }` | `200 DeliveryResponse` |

\* DELIVERY_STAFF only see deliveries assigned to them (others → 404); the other roles see all (decision D8).

`CreateDeliveryRequest`:

```json
{
  "orderId": "uuid",
  "items": [ { "orderItemId": "uuid", "plannedQuantity": 3 } ],
  "deliveryAddress": "DeliveryAddressRequest | null",
  "scheduledAt": "timestamp | null",
  "note": "string ≤1000 | null"
}
```

- `scheduledAt` (optional) is an appointment for later: a time more than 5 minutes before the server's clock → `400` with the key `scheduledAt` and nothing saved (2026-11-30; the management web also blocks it).
- Order must be DELIVERY and confirmed (`CONFIRMED`, `PREPARING`, `READY_FOR_FULFILLMENT`,
  `PARTIALLY_FULFILLED`).
- `plannedQuantity` in packaging units; across all active deliveries of an order item ≤ its remaining
  quantity (else 422). Several delivery notes per order = several trips.
- Address: snapshot of `deliveryAddress` if given, otherwise of the order's address.
- Lot allocations are created from the order's reservation items (FEFO order) at creation.
- `assignedToUserId` = a staff user id from `GET /api/staff?role=DELIVERY_STAFF&status=ACTIVE` (Admin, Store Owner and Sales may call it; Sales
  see delivery staff only, another `role` is 403) with an ACTIVE store
  membership; the server resolves the store member (the client never sends `storeMemberId`, decision D2).

`ChangeLotsRequest` — replaces the allocations of one delivery item before dispatch:

```json
{ "lots": [ { "inventoryLotId": "uuid", "baseQuantity": 50 } ] }
```

The old allocations are released (kept as history) and new ones created; the inventory reservation is
released on the old lot and made on the new lot in the same transaction. Total must equal the item's
planned base quantity not yet delivered.

Status flow: `DRAFT → ASSIGNED → OUT_FOR_DELIVERY`, then derived after attempts (§35.5). Cancel only when
no attempt is IN_PROGRESS; it releases the undelivered remainder.

- **Paid before it leaves (D1, 2026-12-05).** `POST /{id}/dispatch` of a `FULL_PAYMENT` order is refused (422) while the
  money paid and not yet used on the order (`IOrderPrepaymentLedger.GetAvailableAsync`: payOS, cash or transfer recorded
  at the counter, exchange credit) is less than the value of everything still to hand over (per line
  `round2(remaining base quantity × unit price ÷ conversion)`, as the fulfillment posting values it). The message is in
  Vietnamese and names the amount missing, e.g. `Đơn DH-… chưa thanh toán đủ: còn thiếu 55.000 đ …`. Without this the
  driver would be stuck at the customer: a full-payment handover with unpaid value is refused. CREDIT orders are not
  checked (the unpaid part becomes debt).
- **Follow-up after a cancel (D6, 2026-12-05).** When a cancelled note leaves its order (CONFIRMED … PARTIALLY_FULFILLED)
  with goods still to hand over and no other open note (not DELIVERED / CANCELLED), the audit action
  `DELIVERY_FOLLOW_UP_REQUIRED` `{ deliveryNumber, orderNumber, orderId, paidAvailable }` notifies the store owners and
  sales staff (notification type `DELIVERY_FOLLOW_UP`, never the Farmer): create a new note, or cancel the rest of the
  order and refund what was paid.

`DeliveryListRequest` (query): `status`, `orderId`, `assignedToUserId`, `fromDate`, `toDate`
(on `scheduledAt` or `createdAt`), `search` (delivery or order number, recipient), `page`, `pageSize`.

`DeliveryListItem`: `id, deliveryNumber, orderId, orderNumber, status, assignedTo {userId, fullName},
recipientName, province, scheduledAt, dispatchedAt, completedAt, itemCount, createdAt`.

`DeliveryResponse`:

```json
{
  "id": "uuid", "deliveryNumber": "DL-20261002-0001",
  "orderId": "uuid", "orderNumber": "OD-20261002-0001",
  "status": "ASSIGNED",
  "assignedTo": { "userId": "uuid", "fullName": "…", "phoneNumber": "…" },
  "deliveryAddress": { },
  "scheduledAt": null, "dispatchedAt": null, "completedAt": null,
  "note": null, "createdBy": "uuid", "createdAt": "…",
  "cancelledBy": null, "cancelledAt": null, "cancelReason": null,
  "items": [
    {
      "id": "uuid", "orderItemId": "uuid", "sku": "…", "productName": "…", "packagingName": "…",
      "unitPrice": 120000,
      "plannedQuantity": 3, "plannedBaseQuantity": 75, "deliveredBaseQuantity": 0,
      "cancelledBaseQuantity": 0, "remainingBaseQuantity": 75, "status": "PENDING",
      "allocations": [
        { "id": "uuid", "inventoryLotId": "uuid", "lotNumber": "L01", "expiryDate": "2027-01-31",
          "allocatedBaseQuantity": 75, "deliveredBaseQuantity": 0, "releasedBaseQuantity": 0,
          "status": "ALLOCATED" }
      ]
    }
  ],
  "attempts": [ DeliveryAttemptResponse ]
}
```

`items[].unitPrice` is the order's price of one sales pack (`plannedQuantity` counts packs). The driver app uses it to
show the cash of a partial COD delivery; the server still computes the amount due when the attempt is completed.

---

## 8. F2.6 — Delivery attempts and incidents — done

| Method | Route | Roles | Body | Response |
|---|---|---|---|---|
| POST | `/api/deliveries/{id}/attempts` | Assigned DELIVERY_STAFF, Operate | `StartAttemptRequest` | `201 DeliveryAttemptResponse` |
| POST | `/api/deliveries/{id}/attempts/{attemptId}/complete` | Assigned DELIVERY_STAFF, Operate | `CompleteAttemptRequest` | `200 DeliveryResponse` |
| POST | `/api/deliveries/{id}/attempts/{attemptId}/cancel` | Operate | `{ reason }` | `200 DeliveryResponse` |
| GET | `/api/deliveries/{id}/attempts` | Read* | — | `200 DeliveryAttemptResponse[]` |
| POST | `/api/deliveries/{id}/incidents` | Assigned DELIVERY_STAFF, Operate | `ReportIncidentRequest` | `201 DeliveryIncidentResponse` |
| GET | `/api/deliveries/{id}/incidents` | Read* | — | `200 DeliveryIncidentResponse[]` |
| POST | `/api/deliveries/{id}/incidents/{incidentId}/resolve` | Operate | `ResolveIncidentRequest` | `200 DeliveryIncidentResponse` |
| POST | `/api/deliveries/{id}/incidents/{incidentId}/write-off` | Operate + `STOCK_ADJUSTMENTS.CREATE` | `WriteOffIncidentRequest` | `200 DeliveryIncidentResponse` |

Photos are uploaded first with `POST /api/files/delivery-proofs` (exists); the returned `url` goes in the
bodies below. The server accepts only URLs of the `delivery-proofs` bucket.

`StartAttemptRequest` — omit `items` to take everything still undelivered:

```json
{ "items": [ { "allocationId": "uuid", "attemptedBaseQuantity": 75 } ] }
```

- Delivery must be `OUT_FOR_DELIVERY`; only one attempt IN_PROGRESS (else 422). The attempting member is
  the current user's store membership.

`CompleteAttemptRequest`:

```json
{
  "items": [ { "allocationId": "uuid", "deliveredBaseQuantity": 70 } ],
  "receiverName": "string ≤150 | null",
  "proofImageUrl": "string ≤1000 | null",
  "failureReasonCode": "CUSTOMER_ABSENT | UNREACHABLE | CUSTOMER_REFUSED | DAMAGED | WEATHER | VEHICLE_ISSUE | ADDRESS_ISSUE | OTHER | null",
  "note": "string ≤1000 | null"
}
```

- Missing allocation = delivered 0. `deliveredBaseQuantity` ≤ attempted, whole packages only.
- Result is derived: all delivered → SUCCESS, some → PARTIAL_SUCCESS, none → FAILED.
- Anything delivered → `proofImageUrl` and `receiverName` required (else 400/422).
- Nothing delivered → `failureReasonCode` required; no stock movement, no debt; delivery → RETRY_PENDING.
- Something delivered → one transaction (`DeliveryAttemptCompleter`): L1's `FulfillmentPostingService` →
  SALE movement linked to the attempt → delivery and order statuses (§XVII).
- A photo saved on an attempt or incident can no longer be deleted through `DELETE /api/files/delivery-proofs`
  (F2.6 adds this check to that endpoint; F4.5 extends it to refund proof photos, decision C-D3).

`DeliveryAttemptResponse`:

```json
{
  "id": "uuid", "attemptNumber": 1, "status": "PARTIAL_SUCCESS",
  "attemptedBy": { "userId": "uuid", "fullName": "…" },
  "startedAt": "…", "completedAt": "…",
  "receiverName": "…", "proofImageUrl": "https://…/delivery-proofs/…",
  "failureReasonCode": null, "note": null, "saleStockMovementId": "uuid | null",
  "items": [ { "allocationId": "uuid", "inventoryLotId": "uuid", "lotNumber": "L01",
               "attemptedBaseQuantity": 75, "deliveredBaseQuantity": 70, "failedBaseQuantity": 5 } ]
}
```

`ReportIncidentRequest`:

```json
{
  "incidentType": "CUSTOMER_ABSENT | UNREACHABLE | CUSTOMER_REFUSED | DAMAGED | WEATHER | VEHICLE_ISSUE | ADDRESS_ISSUE | OTHER",
  "description": "string, required, ≤1000",
  "deliveryAttemptId": "uuid | null",
  "allocationId": "uuid | null",
  "affectedBaseQuantity": "integer > 0 | null",
  "evidenceImageUrl": "string ≤1000 | null"
}
```

`ResolveIncidentRequest`:

```json
{
  "resolutionType": "RETRY_DELIVERY | REPLACE_GOODS | RETURN_TO_STORE | WRITE_OFF | CANCEL_REMAINDER | NO_ACTION | OTHER",
  "resolutionNote": "string ≤1000 | null",
  "relatedStockMovementId": "uuid | null"
}
```

`DeliveryIncidentResponse`: `id, deliveryId, deliveryAttemptId, allocationId, incidentType,
affectedBaseQuantity, description, status (OPEN | RESOLVED), resolutionType, resolutionNote,
evidenceImageUrl, relatedStockMovementId, reportedBy, reportedAt, resolvedBy, resolvedAt`.

- `relatedStockMovementId` must be a posted ADJUSTMENT movement of the store (L4's `POST /api/inventory/adjustments`, or
  the write-off below) that no other incident uses.
- A customer refusing goods **before** handover is an incident (`CUSTOMER_REFUSED`), not a sales return.

**Strict failure and incident handling (2026-12-04).** Every rule answers 422.

- *Reporting.* `affectedBaseQuantity` ≤ what of that lot allocation is still undelivered (handed-over goods are a return).
- *An open incident is a decision the store owes.* `POST /{id}/dispatch` is refused while any incident of the delivery is
  OPEN. Goods reported damaged by an OPEN incident cannot be handed over: on that allocation, delivered ≤ undelivered −
  affected quantity.
- *Incidents opened by the system* when an attempt leaves goods undelivered (FAILED or PARTIAL_SUCCESS), reported by the
  driver, `deliveryAttemptId` set, description in Vietnamese, audit `automatic = true`:
  - at once for `failureReasonCode` DAMAGED, CUSTOMER_REFUSED or ADDRESS_ISSUE (type = the reason), unless an OPEN incident
    of that type exists;
  - at every 3rd unsuccessful attempt of the delivery (`DeliveryAttemptService.MaxUnsuccessfulAttempts`), unless an incident
    is already OPEN: the store calls the customer, then resolves it RETRY_DELIVERY or cancels.
  - CUSTOMER_ABSENT, UNREACHABLE, WEATHER, VEHICLE_ISSUE, OTHER are otherwise retried without a decision.
- *Resolution rules.*

  | Resolution | Allowed when |
  |---|---|
  | RETRY_DELIVERY | not for DAMAGED; the delivery still has goods to deliver and is neither DELIVERED nor CANCELLED |
  | REPLACE_GOODS, WRITE_OFF | DAMAGED or OTHER incident; with `relatedStockMovementId` = a posted ADJUSTMENT_OUT taking at least the affected quantity out of the incident's lot (or use write-off) |
  | CANCEL_REMAINDER | the delivery was cancelled first (`POST /{id}/cancel`) |
  | RETURN_TO_STORE | the delivery is not OUT_FOR_DELIVERY; for DAMAGED, not while issued goods are still with the driver: `receive-remainder` first (2026-12-24) |
  | NO_ACTION, OTHER | `resolutionNote` required (for DAMAGED: the store found the goods sound, so they may leave again); OTHER may link any posted adjustment |

  Any other resolution with a `relatedStockMovementId` is refused.
- *Dispatch* is also refused while an item has fewer base units allocated than it still has to deliver (after a write-off):
  change the lots (`PUT /{id}/items/{itemId}/lots`) or cancel.
- *Damaged goods already issued* (2026-12-24), in this order: finish the attempt → `POST /{id}/receive-remainder` (all goods
  still with the driver come back, the note closes) → `write-off` on the incident, which must name its lot allocation and
  quantity → a new delivery note for what the order still needs. *Dispatch* is refused when a DAMAGED incident was resolved
  RETURN_TO_STORE while its goods are still with the driver.

`WriteOffIncidentRequest` — damaged goods leave stock in one step:

```json
{ "allocationId": "uuid | null", "baseQuantity": "integer > 0 | null", "replacementLotId": "uuid | null", "note": "string ≤1000 | null" }
```

- Only an OPEN DAMAGED or OTHER incident; not while the delivery is OUT_FOR_DELIVERY (finish the attempt first), nor before
  issued goods are received back (`receive-remainder`). The lot allocation and quantity come from the incident; the body names them only when the incident did not
  (a different value → 422).
- One transaction (locks: order → delivery → lots): an ADJUSTMENT_OUT with reason `DAMAGED` (L4's `StockAdjustmentPosting`
  step, audit `INVENTORY_ADJUSTED`) is linked to the incident, which is resolved:
  - `replacementLotId` (same product, sellable, another lot): that lot is reserved and allocated on the delivery for the
    damaged quantity; the damaged quantity leaves the old allocation and the order's reservation → `REPLACE_GOODS`;
  - else, when the damaged lot itself has that much free sellable stock: sound goods of the same lot go instead, the
    delivery and reservation stay as they are → `REPLACE_GOODS`;
  - else the damaged quantity leaves the delivery and the order's reservation → `WRITE_OFF`, and the delivery is short
    until its lots are changed or it is cancelled. Refused when the order would keep no reserved goods at all: choose a
    replacement lot, or cancel the delivery and the rest of the order first.
- *Counted lots* (2026-12-24): the goods leave stock in the kind they were reserved in (whole packages or loose units), and
  a replacement lot is reserved in that kind, so the whole/loose counts of a counted lot stay confirmed. Part of a whole
  package is damaged: that package is opened and the rest of it becomes loose stock; this is only possible when the lot has
  another free whole package (otherwise 422, write off whole packages).

**Cash refund handed over at delivery (2026-12-02, EXCHANGES.md "exchange at home").** `DeliveryResponse` appends
`cashRefund: { refundId, refundNumber, amount, status } | null`, set when the delivery's order is the replacement of an
`AT_HOME` exchange whose difference is refunded `CASH_ON_DELIVERY`. `CompleteAttemptRequest` appends
`cashHandedOver` (bool | null) and `signatureImageUrl` (string ≤1000 | null, a `delivery-proofs` upload). An attempt
that delivers goods while that refund is `PENDING` needs `cashHandedOver = true` and a signature (422 otherwise); the
refund (reference = delivery number, proof = the signature) and, when its refunds are complete, the return complete in
the attempt's transaction (locks: order → return). Other deliveries ignore both fields.

**One-trip exchange at home (2026-12-07, EXCHANGES.md "settle by the original order's payment").** `DeliveryResponse`
appends `exchange` (old goods to take back, `cashAtDoor`, `deciders`) on the delivery of a one-trip replacement.
`CompleteAttemptRequest` appends `exchangeDecidedBy` (STORE_OWNER / SALES_STAFF user who checked the old goods on a video
call). Exchange done = every allocation delivered in full; then the exchange's return is received, accepted, restocked
and settled in the attempt's transaction. `failureReasonCode` gains `EXCHANGE_REFUSED` (only for these deliveries, with a
note and a photo): the attempt fails and the delivery note, the replacement order and the exchange are cancelled in the
same transaction (no incident is opened). Locks: replacement order → delivery → original order → return.

---

## 9. F2.7 — Delivery tracking and delivery report (new) — done

| Method | Route | Roles | Query | Response |
|---|---|---|---|---|
| GET | `/api/me/orders/{id}/deliveries` | FARMER (own order) | — | `200 MyDeliveryResponse[]` |
| GET | `/api/reports/deliveries` | Manage | `fromDate`, `toDate` (≤ 366 days), `groupBy` = `DAY` (default) \| `STAFF` | `200 DeliveryReportResponse` |

`MyDeliveryResponse` — no lots, costs or internal notes:

```json
{
  "id": "uuid", "deliveryNumber": "DL-20261002-0001", "status": "RETRY_PENDING",
  "scheduledAt": "…", "dispatchedAt": "…", "completedAt": null,
  "assignedTo": { "fullName": "…", "phoneNumber": "…" },
  "items": [ { "orderItemId": "uuid", "productName": "…", "packagingName": "Bao 25kg",
               "plannedQuantity": 3, "deliveredQuantity": 2, "remainingQuantity": 1 } ],
  "attempts": [ { "attemptNumber": 1, "status": "PARTIAL_SUCCESS", "startedAt": "…", "completedAt": "…",
                  "receiverName": "…", "proofImageUrl": "…", "failureReasonCode": "CUSTOMER_ABSENT" } ]
}
```

Quantities are packaging units (deliveries are whole packages). Someone else's order → 404.

`DeliveryReportResponse`:

```json
{
  "fromDate": "2026-10-01", "toDate": "2026-10-31", "groupBy": "STAFF",
  "rows": [ { "key": "uuid", "label": "Trần Văn B", "deliveries": 20, "attempts": 24,
              "successful": 18, "partial": 3, "failed": 3, "successRate": 0.75 } ],
  "failureReasons": [ { "code": "CUSTOMER_ABSENT", "count": 2 } ],
  "incidents": [ { "incidentType": "DAMAGED", "open": 1, "resolved": 3 } ],
  "totals": { "deliveries": 20, "attempts": 24, "successful": 18, "partial": 3, "failed": 3, "successRate": 0.75 }
}
```

Attempts are counted on their completion day; `successRate` = successful ÷ completed attempts.

---

## 9a. F2.8 — Live delivery location (new, 2026-11-27)

Chosen by the user on 2026-11-27. While a delivery attempt is `IN_PROGRESS`, the driver's phone shares its position,
also with the screen off (Android shows a permanent "sharing location" notification). The store sees every running trip
on a map, and the Farmer sees the driver of their own order. Positions are kept as a route per attempt (table
`delivery_location_points`, `DATABASE_DESIGN.md` §35.26).

There is no route planning: the map link of the delivery slip stays. Maps use OpenStreetMap tiles, with no key. Screens
refresh by polling every 15 seconds; there is no SignalR event.

**Maps stay in the store's region (2026-11-27, user).** Every map (Management web, Farmer web, Farmer app) is locked to
the Mekong Delta and Ho Chi Minh City (latitude 8.3–11.8, longitude 103.8–107.2, Phu Quoc and Con Dao included). The
minimum zoom is 9 (a province), and tiles outside the region are not loaded. OpenStreetMap labels the Paracel and Spratly
islands in a way Vietnam does not recognise, so the maps never show the open sea or the islands.

**Driver app cadence.** The app asks Android for a position every 20 s with no distance filter, so a driver standing still
still reports. Indoors Android holds high-accuracy updates while it waits for satellites. When no position has come for
40 s, the app sends the phone's last known position instead, if that position is at most 2 minutes old (often Wi-Fi,
about ±15 m).

| Method | Route | Roles | Permission | Body | Response |
|---|---|---|---|---|---|
| POST | `/api/deliveries/{id}/attempts/{attemptId}/locations` | Read (DELIVERY_STAFF included) | `DELIVERY_ATTEMPTS.START` | `RecordLocationsRequest` | `200 RecordLocationsResponse` |
| GET | `/api/deliveries/{id}/attempts/{attemptId}/locations` | Read | `DELIVERY_ATTEMPTS.READ` | — | `200 LocationPointResponse[]` |
| GET | `/api/deliveries/live` | Read | `DELIVERIES.READ` | — | `200 LiveDeliveryResponse[]` |
| GET | `/api/me/orders/{orderId}/deliveries/{deliveryId}/tracking` | FARMER (own order) | `MY_DELIVERIES.READ` | — | `200 MyDeliveryTrackingResponse` |

```json
// RecordLocationsRequest: 1-100 points, in any order
{ "points": [ { "latitude": 10.0452101, "longitude": 105.7469201, "accuracyMeters": 12.5,
                "recordedAt": "2026-11-27T03:10:20Z" } ] }

// RecordLocationsResponse
{ "accepted": 9, "ignored": 1 }

// LocationPointResponse
{ "latitude": 10.0452101, "longitude": 105.7469201, "accuracyMeters": 12.5, "recordedAt": "2026-11-27T03:10:20Z" }

// LiveDeliveryResponse: one per IN_PROGRESS attempt in the caller's scope, oldest start first
{ "deliveryId": "uuid", "deliveryNumber": "DL-20261127-0001", "orderId": "uuid", "orderNumber": "…",
  "recipientName": "…", "addressLine": "…", "destination": { "latitude": 10.04, "longitude": 105.74 },
  "attemptId": "uuid", "attemptNumber": 1, "startedAt": "…",
  "driver": { "userId": "uuid", "fullName": "…", "phoneNumber": "…" },
  "lastPoint": { "latitude": 10.0452101, "longitude": 105.7469201, "accuracyMeters": 12.5, "recordedAt": "…" } }

// MyDeliveryTrackingResponse
{ "deliveryId": "uuid", "deliveryNumber": "DL-20261127-0001", "status": "OUT_FOR_DELIVERY", "inProgress": true,
  "attemptNumber": 1, "startedAt": "…", "driver": { "fullName": "…", "phoneNumber": "…" },
  "destination": { "latitude": 10.04, "longitude": 105.74 }, "lastPoint": { … }, "trail": [ LocationPointResponse ] }
```

`destination` is the delivery's address snapshot (`latitude_snapshot`, `longitude_snapshot`). It is null when the
address has no coordinates. `lastPoint` is null until the first point arrives.

Rules:

1. **When points are recorded.** Points are recorded only while the attempt is `IN_PROGRESS`. Otherwise the API answers
   422, and the app stops sharing.
2. **Who may send them.** Only the store member who started the attempt (`attempted_by_member_id`) sends points. Anyone
   else who can see the delivery gets 403.
3. **Scope.** The delivery must be in the caller's scope (D8; DELIVERY_STAFF: only deliveries assigned to them), or the
   API answers 404. An attempt that belongs to another delivery is also 404.
4. **Valid input.** The rules below are checked; anything else is 400:
   - 1-100 points per request;
   - latitude between -90 and 90;
   - longitude between -180 and 180;
   - `accuracyMeters` between 0 and 10000, or null;
   - `recordedAt` is required.
5. **Ignored points.** These points are counted in `ignored`; they are not errors:
   - `recordedAt` earlier than the attempt's `startedAt` minus 5 minutes (phone clock drift);
   - `recordedAt` later than now plus 2 minutes;
   - a `recordedAt` the attempt already has, so a resent batch adds nothing (within one batch the first point with a
     given time is kept). Times are compared in UTC whole milliseconds. If two copies of a batch arrive at the same
     moment, the second may answer 409 (unique index); the app treats that as sent.
6. **No side effects.** Recording a location changes nothing else: no status, stock, debt, notification or audit log.
   Sharing is never required: an attempt starts and completes with or without points.
7. **Staff reads.**
   - The route is the attempt's points in `recordedAt` order, at most the latest 2000.
   - `live` lists the IN_PROGRESS attempts in the caller's scope; DELIVERY_STAFF see only their own.
   - Finished attempts keep their route for staff.
8. **Farmer reads.**
   - The tracking route answers only for a delivery of the Farmer's own order (404 otherwise, as for F2.7).
   - `inProgress` is true while the delivery has an IN_PROGRESS attempt. The response then carries:
     - the driver of that attempt (the store member who started it);
     - the destination;
     - the last point;
     - the route of that attempt.
   - Otherwise `lastPoint` is null and `trail` is empty: the Farmer does not see finished trips.
9. **Freshness on screens.** Clients decide freshness: a last point older than 3 minutes shows as "Mất tín hiệu từ HH:mm".
10. **Storage.** Points are append-only. There is no update or delete API, and no automatic clean-up in this version.

---

## 10. Tests — must prove

| Task | Must prove |
|---|---|
| F2.1 | one default address, Farmer isolation (404 on others' ids), 10-address limit; staff-created Farmer: user + profile in one transaction, duplicate phone 409, the account cannot sign in (no known password), no secret in logs or responses |
| F2.2 | one ACTIVE cart, price recalculated, Farmer isolation; stock status per line, lines of one product short together |
| F2.3 | checkout snapshots and converts the cart in one transaction; a line the sellable stock cannot cover is refused per line and the cart stays; Farmer cancel only while PENDING_CONFIRMATION; isolation |
| F2.4 | webhook idempotent (same payload twice = one PAID, also concurrently), bad signature 400, registration test and unknown code 200, amount mismatch and overpayment stay PENDING while the link is open and become FAILED after it expired (P2), an unpaid online order is cancelled after 24 hours but never one paid or paid at payOS (P3), fractional amount 422, expired link synced to FAILED, no new link for an unconfirmed online order whose stock ran out; adapter tested with a fake gateway, real payOS only opt-in |
| F2.5 | planned quantity limit, lot change keeps history and moves the reservation, delivery-staff scope; an unpaid or part-paid FULL_PAYMENT order is not dispatched (D1); cancelling the last open note tells the store (D6) |
| F2.6 | design example 20 → 18 + 2, proof required, one attempt in progress, failed attempt posts nothing, two trips complete the order |
| F2.7 | Farmer sees only own deliveries without lots/costs; report counts per staff and failure reasons |
| F2.8 | only the attempt's driver records points (other staff 403, other driver 404), only while IN_PROGRESS (422 after completion); a resent batch adds no row, out-of-window points are ignored; `live` lists only running attempts in scope; the Farmer sees only their own order's running trip and nothing after it ends; DB checks and the unique (attempt, recorded_at) index |

---

## 11. Decisions that apply to L2

| # | Decision |
|---|---|
| D1 | Farmer addresses come from F2.1; until F2.1 is merged, checkout and counter orders accept only an inline `deliveryAddress`; `addressId` is added to the same request once F2.1 exists (no route change) |
| D2 | A delivery is assigned with the staff **user id** (`assignedToUserId`); the server resolves the ACTIVE store member |
| D5 | F2.6 records every incident resolution; when a resolution must move stock, the movement is made through L4's stock adjustment and linked with `relatedStockMovementId`. Since 2026-12-04 the write-off route makes that ADJUSTMENT_OUT itself, through L4's `StockAdjustmentPosting` step in the same transaction (§8) |
| D8 | DELIVERY_STAFF use `/api/deliveries`, scoped to deliveries assigned to them |
| D9 | Delivery notes `DL-yyyyMMdd-NNNN` |
| B-D1 | Staff create store-managed Farmer accounts with `POST /api/customers` (phone required, no usable password); Farmers can still self-register; unregistered buyers stay WALK_IN |
| C-D1 | `payments.order_id` set from creation for ORDER payments; payOS debt repayments are allocated oldest due date first |
| C-D3 | Proof photos referenced by attempts, incidents or refunds cannot be deleted through `DELETE /api/files/delivery-proofs` (422) |
| C-D7 | The official payOS .NET SDK (`payOS` 2.1.0) is used only inside `Infrastructure/Payments/PayOsPaymentGateway`; adding the package is approved |
| C-D8 | Missed webhook: when `sync` finds the link PAID, the payment is applied exactly like a webhook (`confirmation_source = PAYOS_WEBHOOK`, `provider_metadata.confirmedVia = "STATUS_QUERY"`) |
| C-D9 | payOS amounts are whole VND; a fractional amount is refused (422) and that part is paid in cash |
| F-D5 | Reports are Manage-only and owned by the flow whose data they read |
| T-D1 | Live delivery location (F2.8, 2026-11-27, user): shared only during an IN_PROGRESS attempt, by its driver, also with the screen off; store staff and the order's Farmer see it (the Farmer only while the trip runs); the whole route is kept; no route planning; OpenStreetMap maps; polling every 15 s; existing permissions are reused, so the migration adds one table and no permission |


### WF-05 and BM04 local clarification, 18 December 2026

A CREDIT order requires creditPlan with explicit termsAccepted and the opaque termsKey from the current quote. Persist accepted rates, tier ID and schedule rules on creation. Reserve credit on confirmation. CREDIT remains one receipt only. Successful receipt posts principal and starts the schedule. A failed delivery does not post principal. Never move a posted due date to the date of another trip. See [alternatives and test cases](../../audits/credit-20261218.md).
