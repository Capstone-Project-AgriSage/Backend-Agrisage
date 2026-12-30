# AgriSage – Detailed Database Design v4 – Migration Candidate

Extension approved by the current user request (2026-10-07):
[Auth and operations schema](AUTH_OPERATIONS_SCHEMA.md), tables 68–71, user security version and
notification deduplication. InitialCreate remains the historical 67-table baseline.

> **Database:** PostgreSQL (Supabase)  
> **ORM:** Entity Framework Core + Npgsql  
> **Design approach:** Detailed Database Design First → EF Core Code First → Migrations → Supabase  
> **Current baseline:** 67 tables (`promotions` removed; `delivery_attempt_items` added); later migrations add tables, e.g. the three advisory tables of section XXIV-A (2026-11-02) and `ai_provider_settings` (§63a, 2026-11-20)  
> **Review status:** Relationship + FK + Constraint + Index review applied.  
> **Candidate status:** Ready for final approval before EF Core entities / Initial Migration.  
> **This document currently details tables 1–31.**  
> **Confirmed inventory costing method:** Weighted Average Cost **per logical Inventory Lot**.

---

# 0. GLOBAL DATABASE CONVENTIONS

User-requested lot packaging extension (2026-12-04): [lot packaging inventory](LOT_PACKAGING_INVENTORY.md).
Nullable physical package counts preserve unknown legacy packaging; total stock and WAC remain lot-level.

User-requested sales invoice extension (2026-11-23): [invoice schema and contract](api-flows/INVOICES.md#schema-salesinvoices-migration). Adds immutable `sales_invoices` and `invoice_emails`; the historical baseline is unchanged.

## 0.1 Primary keys

All main tables use:

```sql
id uuid PRIMARY KEY DEFAULT gen_random_uuid()
```

## 0.2 Date and time

Use `timestamptz` for timestamps and `date` for business dates such as manufacturing, expiry, and due dates.

## 0.3 Money and cost

Normal monetary values:

```sql
numeric(18,2)
```

Internal base-unit costs:

```sql
numeric(20,6)
```

## 0.4 Quantity

The system does **not** sell fractions smaller than the base unit.

Use:

```sql
bigint
```

for all quantity/base-quantity fields.

## 0.5 Status values

Use `varchar(...)` with application enums and appropriate `CHECK` constraints.

## 0.6 Soft delete

All API DELETE operations use **soft delete**.

Typical fields:

```text
deleted_at      timestamptz NULL
deleted_by      uuid NULL FK users.id
```

For transaction records, use business states such as:

```text
CANCELLED
VOIDED
REVERSED
```

instead of physical deletion.

## 0.7 Audit fields

Most mutable tables include:

```text
created_at
updated_at
deleted_at
deleted_by
```

Transaction records may additionally include business actors such as:

```text
created_by
confirmed_by
cancelled_by
completed_by
```

## 0.8 Inventory concurrency

Inventory confirmation, reservation, stock-out and stocktake adjustment must execute inside database transactions.

`inventory_lot_balances` includes:

```text
version bigint NOT NULL DEFAULT 0
```

to support optimistic concurrency and prevent overselling / double reservation.

---

# I. AUTHENTICATION & STORE

## 1. `roles`

```text
roles
-----
id                  uuid PK
code                varchar(30) NOT NULL
name                varchar(100) NOT NULL
description         varchar(500) NULL
is_active           boolean NOT NULL DEFAULT true

created_at          timestamptz NOT NULL
updated_at          timestamptz NOT NULL
deleted_at          timestamptz NULL
deleted_by          uuid NULL FK users.id
```

Allowed codes:

```text
FARMER
STORE_OWNER
SALES_STAFF
DELIVERY_STAFF
ADMIN
```

Constraint:

```text
UNIQUE(code) for active records
```

---

## 2. `users`

```text
users
-----
id                  uuid PK
role_id             uuid NOT NULL FK roles.id

email               varchar(255) NULL
phone_number        varchar(20) NULL
password_hash       varchar(500) NOT NULL

full_name           varchar(150) NOT NULL
avatar_url          varchar(1000) NULL

status              varchar(30) NOT NULL
email_verified      boolean NOT NULL DEFAULT false
phone_verified      boolean NOT NULL DEFAULT false

last_login_at       timestamptz NULL

created_at          timestamptz NOT NULL
updated_at          timestamptz NOT NULL
deleted_at          timestamptz NULL
deleted_by          uuid NULL FK users.id
```

Statuses:

```text
ACTIVE
INACTIVE
SUSPENDED
LOCKED
```

Rules:

```text
At least one of email / phone_number must exist.
Each user has exactly one primary role.
```

Recommended indexes:

```text
UNIQUE LOWER(email)
WHERE deleted_at IS NULL AND email IS NOT NULL

UNIQUE phone_number
WHERE deleted_at IS NULL AND phone_number IS NOT NULL
```

---

## 3. `farmer_profiles`

```text
farmer_profiles
---------------
id                  uuid PK
user_id             uuid NOT NULL FK users.id

date_of_birth       date NULL
gender              varchar(20) NULL
notes               varchar(1000) NULL

created_at          timestamptz NOT NULL
updated_at          timestamptz NOT NULL
deleted_at          timestamptz NULL
deleted_by          uuid NULL FK users.id
```

Constraint:

```text
UNIQUE(user_id)
```

Application rule:

```text
users.role = FARMER
```

Walk-in customers do not require Farmer Profile records.

---

## 4. `user_addresses`

```text
user_addresses
--------------
id                  uuid PK
user_id             uuid NOT NULL FK users.id

recipient_name      varchar(150) NOT NULL
recipient_phone     varchar(20) NOT NULL

address_line        varchar(500) NOT NULL
ward                varchar(150) NULL
district            varchar(150) NULL
province            varchar(150) NOT NULL

latitude            numeric(10,7) NULL
longitude           numeric(10,7) NULL

address_type        varchar(20) NOT NULL
is_default          boolean NOT NULL DEFAULT false

created_at          timestamptz NOT NULL
updated_at          timestamptz NOT NULL
deleted_at          timestamptz NULL
deleted_by          uuid NULL FK users.id
```

Address types:

```text
HOME
FARM
OTHER
```

Rule:

```text
Maximum one active default address per user.
```

---

## 5. `stores`

POS discount extension (2026-12-10): `staff_max_discount_percent numeric(5,2) NOT NULL DEFAULT 5`,
CHECK between 0 and 100. Only STORE_OWNER may configure this ceiling. Staff discounts are calculated
from the server-resolved listed price; the original listed price is never modified.

```text
stores
------
id                  uuid PK
code                varchar(30) NOT NULL
name                varchar(200) NOT NULL

phone_number        varchar(20) NULL
email               varchar(255) NULL
tax_code            varchar(50) NULL

address_line        varchar(500) NOT NULL
ward                varchar(150) NULL
district            varchar(150) NULL
province            varchar(150) NOT NULL

status              varchar(20) NOT NULL

created_at          timestamptz NOT NULL
updated_at          timestamptz NOT NULL
deleted_at          timestamptz NULL
deleted_by          uuid NULL FK users.id
```

Statuses:

```text
ACTIVE
INACTIVE
```

Constraint:

```text
UNIQUE(code)
```

Current application rule:

```text
Only one Store may be ACTIVE.
```

---

## 6. `store_members`

```text
store_members
-------------
id                  uuid PK
store_id            uuid NOT NULL FK stores.id
user_id             uuid NOT NULL FK users.id

employee_code       varchar(50) NULL
joined_at           date NULL
left_at             date NULL

status              varchar(20) NOT NULL
can_review_ai       boolean NOT NULL DEFAULT false

created_at          timestamptz NOT NULL
updated_at          timestamptz NOT NULL
deleted_at          timestamptz NULL
deleted_by          uuid NULL FK users.id
```

Statuses:

```text
ACTIVE
INACTIVE
LEFT
```

Constraint:

```text
UNIQUE(store_id, user_id)
```

Applicable roles:

```text
STORE_OWNER
SALES_STAFF
DELIVERY_STAFF
```

---

# II. CUSTOMER MANAGEMENT

## 7. `customer_groups`

```text
customer_groups
---------------
id                  uuid PK
store_id            uuid NOT NULL FK stores.id

code                varchar(30) NOT NULL
name                varchar(100) NOT NULL
description         varchar(500) NULL

priority            integer NOT NULL DEFAULT 0
is_default          boolean NOT NULL DEFAULT false
is_active           boolean NOT NULL DEFAULT true

default_credit_tier_id uuid NULL FK credit_tiers.id   -- §35.20 (migration CustomerGroupDefaultCreditTier)

created_at          timestamptz NOT NULL
updated_at          timestamptz NOT NULL
deleted_at          timestamptz NULL
deleted_by          uuid NULL FK users.id
```

Example:

```text
NEW
REGULAR
LOYAL
VIP
```

`default_credit_tier_id` gives the debt term of the group's customers (the tier's
`default_payment_term_days`) and the default tier of their new credit profiles (§35.20).

Constraint:

```text
UNIQUE(store_id, code)
```

Only one active default group per Store.

---

## 8. `customer_group_assignments`

```text
customer_group_assignments
--------------------------
id                      uuid PK
farmer_profile_id       uuid NOT NULL FK farmer_profiles.id
customer_group_id       uuid NOT NULL FK customer_groups.id

effective_from          timestamptz NOT NULL
effective_to            timestamptz NULL

assigned_by             uuid NOT NULL FK users.id
reason                  varchar(500) NULL

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Rules:

```text
One Farmer may have only one active Customer Group at a time.
effective_to IS NULL means current assignment.
```

---

# III. CATALOG & PRODUCT PACKAGING

## 9. `categories`

```text
categories
----------
id                  uuid PK
parent_id           uuid NULL FK categories.id

code                varchar(50) NOT NULL
name                varchar(150) NOT NULL
description         varchar(500) NULL

display_order       integer NOT NULL DEFAULT 0
is_active           boolean NOT NULL DEFAULT true

created_at          timestamptz NOT NULL
updated_at          timestamptz NOT NULL
deleted_at          timestamptz NULL
deleted_by          uuid NULL FK users.id
```

---

## 10. `brands`

```text
brands
------
id                  uuid PK

code                varchar(50) NULL
name                varchar(150) NOT NULL
description         varchar(500) NULL
logo_url            varchar(1000) NULL

is_active           boolean NOT NULL DEFAULT true

created_at          timestamptz NOT NULL
updated_at          timestamptz NOT NULL
deleted_at          timestamptz NULL
deleted_by          uuid NULL FK users.id
```

Recommended unique active brand name.

---

## 11. `products`

```text
products
--------
id                      uuid PK
category_id             uuid NOT NULL FK categories.id
brand_id                uuid NULL FK brands.id

sku                     varchar(50) NOT NULL
name                    varchar(255) NOT NULL

description             text NULL
usage_instructions      text NULL

requires_lot_tracking   boolean NOT NULL DEFAULT true
requires_expiry_date    boolean NOT NULL DEFAULT true

image_url               varchar(1000) NULL
status                  varchar(20) NOT NULL

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Statuses:

```text
ACTIVE
INACTIVE
DISCONTINUED
```

Constraint:

```text
UNIQUE(sku)
```

---

## 12. `units`

```text
units
-----
id                  uuid PK
code                varchar(30) NOT NULL
name                varchar(100) NOT NULL
symbol              varchar(20) NULL

is_active           boolean NOT NULL DEFAULT true

created_at          timestamptz NOT NULL
updated_at          timestamptz NOT NULL
deleted_at          timestamptz NULL
deleted_by          uuid NULL FK users.id
```

Examples:

```text
BOTTLE
BOX
CARTON
BAG
PACK
CAN
PIECE
```

Constraint:

```text
UNIQUE(code)
```

---

## 13. `product_packagings`

```text
product_packagings
------------------
id                      uuid PK
product_id              uuid NOT NULL FK products.id
unit_id                 uuid NOT NULL FK units.id

packaging_name          varchar(150) NULL
conversion_to_base      bigint NOT NULL

is_base_unit            boolean NOT NULL DEFAULT false
is_purchase_unit        boolean NOT NULL DEFAULT false
is_sale_unit            boolean NOT NULL DEFAULT false

barcode                 varchar(100) NULL
status                  varchar(20) NOT NULL

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Rules:

```text
conversion_to_base > 0
One active base packaging per Product.
Base packaging must have conversion_to_base = 1.
```

Example:

```text
Bottle → 1
Box    → 6
Carton → 24
```

All conversions point directly to the base unit.

---

## 14. `active_ingredients`

```text
active_ingredients
------------------
id                  uuid PK

code                varchar(50) NULL
name                varchar(200) NOT NULL
description         text NULL

is_active           boolean NOT NULL DEFAULT true

created_at          timestamptz NOT NULL
updated_at          timestamptz NOT NULL
deleted_at          timestamptz NULL
deleted_by          uuid NULL FK users.id
```

---

## 15. `product_active_ingredients`

```text
product_active_ingredients
--------------------------
id                      uuid PK
product_id              uuid NOT NULL FK products.id
active_ingredient_id    uuid NOT NULL FK active_ingredients.id

concentration           varchar(100) NULL
note                    varchar(500) NULL

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Constraint:

```text
UNIQUE(product_id, active_ingredient_id)
```

---

## 16. `store_products`

```text
store_products
--------------
id                      uuid PK
store_id                uuid NOT NULL FK stores.id
product_id              uuid NOT NULL FK products.id

store_sku               varchar(50) NULL
min_stock_level_base    bigint NULL
replenishment_enabled  boolean NOT NULL DEFAULT true
target_stock_level_base bigint NULL
lead_time_days         integer NOT NULL DEFAULT 7
safety_stock_base      bigint NOT NULL DEFAULT 0
auto_safety_stock      boolean NOT NULL DEFAULT false -- ceil(daily demand * lead days) when DEMAND_BASED
target_coverage_days   integer NOT NULL DEFAULT 14
replenishment_method   varchar(12) NOT NULL DEFAULT 'MIN_MAX' -- MIN_MAX or DEMAND_BASED
minimum_order_quantity_base bigint NULL -- positive, base units
order_multiple_base    bigint NULL -- positive, base units
fallback_min_stock_level_base bigint NULL -- nonnegative, demand-based without sufficient history
preferred_supplier_id  uuid NULL FK suppliers(id)

is_sellable             boolean NOT NULL DEFAULT true
is_active               boolean NOT NULL DEFAULT true

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Constraint:

```text
UNIQUE(store_id, product_id)
```

---

Inventory replenishment extension (2026-11-02): store-product targets/minimum/safety are nonnegative
base quantities, target >= minimum when both exist; lead time 0–365, coverage 1–90.
`inventory_seasonal_rules`: uuid PK, store_id FK stores, name varchar(150), crop_type varchar(50),
region varchar(150) NULL, starts_on/ends_on date, prepare_days integer (0–90), demand_factor
numeric(6,3) (0.1–5), is_active boolean default true, version bigint default 0 (concurrency),
standard audit and soft-delete columns. Check ends_on >= starts_on; index (store_id,is_active,starts_on).
`inventory_seasonal_rule_items`: uuid PK, seasonal_rule_id FK inventory_seasonal_rules,
store_product_id FK store_products, target_stock_level_base bigint NULL CHECK >=0,
priority varchar(6) NOT NULL DEFAULT 'MEDIUM' CHECK (priority IN ('HIGH','MEDIUM','LOW')), standard audit
and soft-delete columns. Unique (seasonal_rule_id,store_product_id) WHERE deleted_at IS NULL.
All FKs use Restrict/NoAction. Overlapping rules use the highest applicable stock target. The legacy
`demand_factor` column is retained for compatibility, with a neutral value of 1 for new rules.
The new migration is additive, preserving historical inventory/financial ledgers and existing settings.

## 17. `product_reviews`

```text
product_reviews
---------------
id                  uuid PK
farmer_profile_id   uuid NOT NULL FK farmer_profiles.id
store_product_id    uuid NOT NULL FK store_products.id
order_item_id       uuid NOT NULL FK order_items.id

rating              smallint NOT NULL
comment             text NULL
status              varchar(20) NOT NULL

created_at          timestamptz NOT NULL
updated_at          timestamptz NOT NULL
deleted_at          timestamptz NULL
deleted_by          uuid NULL FK users.id
```

Constraints:

```text
rating BETWEEN 1 AND 5
UNIQUE(farmer_profile_id, order_item_id)
```

Review requires fulfilled quantity > 0.

---

# IV. PRICING

## 18. `price_lists`

```text
price_lists
-----------
id                      uuid PK
store_id                uuid NOT NULL FK stores.id

code                    varchar(50) NOT NULL
name                    varchar(150) NOT NULL
description             varchar(500) NULL

effective_from          timestamptz NOT NULL
effective_to            timestamptz NULL

is_walk_in_default      boolean NOT NULL DEFAULT false
status                  varchar(20) NOT NULL

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Statuses:

```text
DRAFT
ACTIVE
INACTIVE
```

---

## 19. `price_list_items`

```text
price_list_items
----------------
id                      uuid PK
price_list_id           uuid NOT NULL FK price_lists.id
store_product_id        uuid NOT NULL FK store_products.id
product_packaging_id    uuid NOT NULL FK product_packagings.id

selling_price           numeric(18,2) NOT NULL

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Constraints:

```text
selling_price >= 0

UNIQUE(
    price_list_id,
    store_product_id,
    product_packaging_id
)
```

---

## 20. `customer_group_price_lists`

```text
customer_group_price_lists
--------------------------
id                      uuid PK
customer_group_id       uuid NOT NULL FK customer_groups.id
price_list_id           uuid NOT NULL FK price_lists.id

effective_from          timestamptz NOT NULL
effective_to            timestamptz NULL

assigned_by             uuid NOT NULL FK users.id

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Rule:

```text
One Customer Group has only one active Price List at a time.
```

---

# V. SUPPLIER & STOCK RECEIVING

## 21. `suppliers`

```text
suppliers
---------
id                  uuid PK
store_id            uuid NOT NULL FK stores.id

code                varchar(50) NULL
name                varchar(255) NOT NULL

tax_code            varchar(50) NULL
phone_number        varchar(20) NULL
email               varchar(255) NULL

contact_person      varchar(150) NULL

address_line        varchar(500) NULL
ward                varchar(150) NULL
district            varchar(150) NULL
province            varchar(150) NULL

note                varchar(1000) NULL
is_active           boolean NOT NULL DEFAULT true

created_at          timestamptz NOT NULL
updated_at          timestamptz NOT NULL
deleted_at          timestamptz NULL
deleted_by          uuid NULL FK users.id
```

Recommended constraint:

```text
UNIQUE(store_id, code)
WHERE code IS NOT NULL AND deleted_at IS NULL
```

Rules:

```text
Supplier != Brand
A Product may historically be received from multiple Suppliers.
No Purchase Order workflow is managed by AgriSage.
```

---

## 22. `goods_receipts`

```text
goods_receipts
--------------
id                      uuid PK
store_id                uuid NOT NULL FK stores.id
supplier_id             uuid NOT NULL FK suppliers.id

receipt_number          varchar(50) NOT NULL

supplier_invoice_number varchar(100) NULL
supplier_invoice_date   date NULL

received_at             timestamptz NOT NULL
received_by             uuid NOT NULL FK users.id
created_by              uuid NULL FK users.id
purchase_plan_id        uuid NULL FK purchase_plans.id

source_type             varchar(20) NOT NULL
source_file_name        varchar(255) NULL
source_file_url         varchar(1000) NULL

status                  varchar(20) NOT NULL

subtotal_amount         numeric(18,2) NOT NULL DEFAULT 0
total_amount            numeric(18,2) NOT NULL DEFAULT 0

note                    varchar(1000) NULL

confirmed_at            timestamptz NULL
confirmed_by            uuid NULL FK users.id

cancelled_at            timestamptz NULL
cancelled_by            uuid NULL FK users.id
cancel_reason           varchar(1000) NULL
rejection_reason        varchar(1000) NULL

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

`source_type`:

```text
MANUAL
EXCEL_TEMPLATE
```

Statuses:

```text
DRAFT
PENDING_APPROVAL
REJECTED
CONFIRMED
CANCELLED
REVERSED
```

Constraints:

```text
UNIQUE(store_id, receipt_number)
subtotal_amount >= 0
total_amount >= 0
```

Business rules:

```text
DRAFT and REJECTED receipts may be edited and submitted. Eligible receipts may post directly.
A linked receipt can be created only while its approved plan is open for receiving.
The creator is captured for new receipts. Legacy receipts can have an unknown creator.

PENDING_APPROVAL receipts are locked for editing. The Store Owner may confirm stock entry
or reject the receipt with a reason. Rejected receipts can be edited and submitted again.

CONFIRMED receipts are immutable with respect to inventory-affecting fields.

Errors after confirmation are corrected through reversal / adjustment.
```

Excel workflow:

```text
AgriSage Excel Template
→ Upload
→ Parse
→ Populate DRAFT Receipt
→ Preview
→ Validate
→ Correct
→ Submit for approval
→ Store Owner decision
```

---

## 23. `goods_receipt_items`

```text
goods_receipt_items
-------------------
id                              uuid PK
goods_receipt_id                uuid NOT NULL FK goods_receipts.id
store_product_id                uuid NOT NULL FK store_products.id
product_packaging_id            uuid NOT NULL FK product_packagings.id

received_quantity               bigint NOT NULL
rejected_quantity               bigint NOT NULL DEFAULT 0
quality_note                    varchar(500) NULL
returned_rejected_quantity      bigint NOT NULL DEFAULT 0
replacement_requested_quantity  bigint NOT NULL DEFAULT 0

conversion_to_base_snapshot     bigint NOT NULL
base_quantity                   bigint NOT NULL

purchase_unit_cost              numeric(18,2) NOT NULL
base_unit_cost                  numeric(20,6) NOT NULL
line_total_amount               numeric(18,2) NOT NULL

supplier_lot_number             varchar(100) NULL
manufacturing_date              date NULL
expiry_date                     date NULL

inventory_lot_id                uuid NULL FK inventory_lots.id

note                            varchar(500) NULL

created_at                      timestamptz NOT NULL
updated_at                      timestamptz NOT NULL
deleted_at                      timestamptz NULL
deleted_by                      uuid NULL FK users.id
```

Constraints:

```text
received_quantity > 0
rejected_quantity >= 0 AND rejected_quantity <= received_quantity
returned_rejected_quantity >= 0 AND returned_rejected_quantity <= rejected_quantity
replacement_requested_quantity >= 0 AND replacement_requested_quantity <= returned_rejected_quantity
conversion_to_base_snapshot > 0
purchase_unit_cost >= 0
base_unit_cost >= 0
line_total_amount >= 0
```

Calculations:

```text
base_quantity
=
(received_quantity - rejected_quantity) × conversion_to_base_snapshot
```

`received_quantity` is physical delivery; `rejected_quantity` is kept separately for pending supplier
handling. Accepted quantity is their difference. Only accepted goods contribute stock, plan progress,
and `line_total_amount = accepted_quantity × purchase_unit_cost`. Existing rows default to zero rejected.

```text
base_unit_cost
=
purchase_unit_cost / conversion_to_base_snapshot
```

Lot validation:

```text
If products.requires_lot_tracking = true
→ supplier_lot_number required

If products.requires_expiry_date = true
→ expiry_date required
```

`inventory_lot_id` remains NULL while DRAFT and is resolved when Receipt is confirmed.

---

# VI. INVENTORY & LOT MANAGEMENT

## 24. `inventory_lots`


Represents one logical inventory lot/batch for a Store Product.

```text
inventory_lots
--------------
id                      uuid PK
store_product_id        uuid NOT NULL FK store_products.id

lot_number              varchar(100) NULL
manufacturing_date      date NULL
expiry_date             date NULL

status                  varchar(30) NOT NULL

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Statuses:

```text
ACTIVE
QUARANTINED
EXPIRED
BLOCKED
DEPLETED
```

Logical-lot rule for lot-tracked products:

```text
same store_product
+
same normalized lot_number
+
same expiry_date
=
same logical Inventory Lot
```

PostgreSQL uniqueness must handle `NULL expiry_date` correctly.

Recommended PostgreSQL 15+ unique index:

```sql
CREATE UNIQUE INDEX ux_inventory_lots_logical_lot
ON inventory_lots (
    store_product_id,
    lower(lot_number),
    expiry_date
) NULLS NOT DISTINCT
WHERE deleted_at IS NULL
  AND lot_number IS NOT NULL;
```

For products that do not require lot tracking, allow exactly one active no-lot bucket per Store Product:

```sql
CREATE UNIQUE INDEX ux_inventory_lots_no_lot_bucket
ON inventory_lots(store_product_id)
WHERE lot_number IS NULL
  AND deleted_at IS NULL;
```

Rules:

```text
expiry_date < current date
→ cannot reserve / allocate / sell

QUARANTINED / BLOCKED / EXPIRED
→ cannot reserve / allocate / sell
```

Near-expiry windows such as 30/60/90 days are calculated by query/report and are not stored as permanent flags.

Recommended indexes:

```text
(store_product_id, expiry_date)
(status, expiry_date)
```

## 25. `inventory_lot_balances`


Stores current quantity and carrying cost for each logical Inventory Lot.

```text
inventory_lot_balances
----------------------
id                      uuid PK
inventory_lot_id        uuid NOT NULL FK inventory_lots.id

quantity_on_hand        bigint NOT NULL DEFAULT 0
quantity_reserved       bigint NOT NULL DEFAULT 0

total_cost_value        numeric(20,6) NOT NULL DEFAULT 0

version                 bigint NOT NULL DEFAULT 0

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Constraints:

```text
UNIQUE(inventory_lot_id)

quantity_on_hand >= 0
quantity_reserved >= 0
quantity_reserved <= quantity_on_hand
total_cost_value >= 0
```

Derived availability:

```text
available_quantity
=
quantity_on_hand - quantity_reserved
```

Derived current Weighted Average Cost:

```text
average_unit_cost
=
total_cost_value / quantity_on_hand
```

when `quantity_on_hand > 0`.

Important invariant:

```text
quantity_on_hand = 0
→ total_cost_value = 0
```

Because decimal arithmetic may leave a tiny remainder, Backend must explicitly set:

```text
total_cost_value = 0
```

when the final physical unit leaves the Lot.

### Confirmed Weighted Average Cost

```text
Existing Lot:
100 Bottles
Total Cost = 10,000,000

Incoming:
100 Bottles × 110,000
Incoming Cost = 11,000,000

New Quantity = 200
New Total Cost = 21,000,000

Weighted Average Cost
= 105,000 / Bottle
```

`version` is incremented on every balance mutation for optimistic concurrency.

## 26. `stock_movements`


Header of every auditable physical inventory movement.

```text
stock_movements
---------------
id                      uuid PK
store_id                uuid NOT NULL FK stores.id

movement_number         varchar(50) NOT NULL
movement_type           varchar(30) NOT NULL
status                  varchar(20) NOT NULL

occurred_at             timestamptz NOT NULL

goods_receipt_id        uuid NULL FK goods_receipts.id
order_id                uuid NULL FK orders.id
delivery_id             uuid NULL FK deliveries.id
stocktake_id            uuid NULL FK stocktakes.id
sales_return_id         uuid NULL FK sales_returns.id

reversal_of_movement_id uuid NULL FK stock_movements.id

reason_code             varchar(50) NULL
reason                  varchar(1000) NULL

created_by              uuid NOT NULL FK users.id

posted_at               timestamptz NULL
posted_by               uuid NULL FK users.id

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Movement types:

```text
STOCK_IN
SALE
RETURN_IN
ADJUSTMENT_IN
ADJUSTMENT_OUT
REVERSAL
```

Statuses:

```text
DRAFT
POSTED
REVERSED
CANCELLED
```

Rules:

```text
Only POSTED movements affect physical inventory.

POSTED movements and items are immutable.

Errors are corrected through REVERSAL / compensating movements.
```

Relationship note:

```text
Stocktake 1 → 0..N Stock Movements
```

`stock_movements.stocktake_id` is the only Stocktake↔Movement FK.  
There is no reverse `stocktakes.adjustment_movement_id`.

Recommended indexes:

```text
(store_id, occurred_at DESC)
(movement_type, occurred_at DESC)
(goods_receipt_id)
(order_id)
(delivery_id)
(stocktake_id)
(sales_return_id)
(reversal_of_movement_id)
```

## 27. `stock_movement_items`


Stores each lot-level quantity and cost movement.

```text
stock_movement_items
--------------------
id                      uuid PK
stock_movement_id       uuid NOT NULL FK stock_movements.id
inventory_lot_id        uuid NOT NULL FK inventory_lots.id

quantity_delta_base     bigint NOT NULL

unit_cost_snapshot      numeric(20,6) NOT NULL
total_cost_snapshot     numeric(20,6) NOT NULL

quantity_on_hand_after  bigint NULL
total_cost_value_after  numeric(20,6) NULL

note                    varchar(500) NULL

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Constraints:

```text
quantity_delta_base <> 0
unit_cost_snapshot >= 0
total_cost_snapshot >= 0
```

Sign convention:

```text
positive quantity_delta_base → stock increase
negative quantity_delta_base → stock decrease
```

Cost rules:

```text
STOCK_IN
→ unit_cost_snapshot = goods_receipt_items.base_unit_cost

SALE
→ unit_cost_snapshot = current Weighted Average Cost of the actual Lot at posting time

RETURN_IN
→ preferably restore using original sale COGS unit cost
```

Recommended indexes:

```text
(stock_movement_id)
(inventory_lot_id)
```

## 28. `stocktakes`


Represents one inventory-count session.

Workflow revision (2026-12-01, BR-01–BR-05): Draft → InProgress → PendingApproval → Approved;
PendingApproval → RecountRequired → InProgress for a fresh count. Only Store Owner/Admin approves or
requests recount; the owner may create, count and approve the same sheet. Staff cannot approve.
Counts are locked while pending and permanently locked after approval. Approval alone posts stock movements
in the same transaction as the terminal status; repeated approval is refused. Completed rows migrate to
Approved without reposting stock. `completed_by/at` retain the approving actor/time for compatibility.
`recount_reason varchar(1000) NULL` stores the latest request reason; audit logs retain previous counts,
counter identities/times, request actor/reason/time and the approval actor/time.

```text
stocktakes
----------
id                      uuid PK
store_id                uuid NOT NULL FK stores.id

stocktake_number        varchar(50) NOT NULL
status                  varchar(30) NOT NULL

started_at              timestamptz NULL
started_by              uuid NULL FK users.id

completed_at            timestamptz NULL
completed_by            uuid NULL FK users.id

note                    varchar(1000) NULL
created_by              uuid NOT NULL FK users.id

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Statuses:

```text
DRAFT
IN_PROGRESS
PENDING_APPROVAL
RECOUNT_REQUIRED
APPROVED
CANCELLED
```

Constraints:

```text
UNIQUE(store_id, stocktake_number)
```

Flow:

```text
Create Stocktake
→ snapshot expected inventory
→ physical count
→ review discrepancies
→ Complete
→ create one or more ADJUSTMENT Stock Movements
```

Relationship:

```text
stocktakes.id
← stock_movements.stocktake_id
```

No redundant reverse movement FK is stored in `stocktakes`.

Stocktake setup persists `scope_product_ids` (nullable uuid array, null = all unless a category
is present), `category_id` and `assigned_to` (optional references), `include_empty_lots`,
`blind_counting` and `reason` (at most 100 characters). Draft rows are a preview of the
scope. Starting refreshes the lot set and stock snapshot under balance locks; active sheets
cannot count the same lot concurrently. Blind counting masks stock and discrepancy data
until all physical counts are recorded.

Recommended indexes:

```text
(store_id, status)
(store_id, created_at DESC)
```

## 29. `stocktake_items`

```text
stocktake_items
---------------
id                          uuid PK
stocktake_id                uuid NOT NULL FK stocktakes.id
inventory_lot_id            uuid NOT NULL FK inventory_lots.id

system_quantity_snapshot    bigint NOT NULL
snapshot_at                 timestamptz NOT NULL         (§35.19)
snapshot_movement_count     integer NOT NULL             (§35.24)
counted_quantity            bigint NULL
difference_quantity         bigint NULL

unit_cost_snapshot          numeric(20,6) NULL
difference_cost_value       numeric(20,6) NULL

counted_by                  uuid NULL FK users.id
counted_at                  timestamptz NULL

reason_code                 varchar(50) NULL
note                        varchar(500) NULL

created_at                  timestamptz NOT NULL
updated_at                  timestamptz NOT NULL
deleted_at                  timestamptz NULL
deleted_by                  uuid NULL FK users.id
```

Constraints:

```text
UNIQUE(stocktake_id, inventory_lot_id)
system_quantity_snapshot >= 0
snapshot_movement_count >= 0
counted_quantity >= 0 when not NULL
```

Calculation:

```text
difference_quantity
=
counted_quantity - system_quantity_snapshot
```

Reason examples:

```text
DAMAGED
EXPIRED
LOST
STOCKTAKE_DIFFERENCE
MANUAL_CORRECTION
OTHER
```

---

## 30. `inventory_reservations`

```text
inventory_reservations
----------------------
id                      uuid PK
store_id                uuid NOT NULL FK stores.id
order_id                uuid NOT NULL FK orders.id

status                  varchar(30) NOT NULL

reserved_at             timestamptz NOT NULL
reserved_by             uuid NOT NULL FK users.id

released_at             timestamptz NULL
released_by             uuid NULL FK users.id
release_reason           varchar(500) NULL

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Statuses:

```text
ACTIVE
PARTIALLY_CONSUMED
CONSUMED
RELEASED
CANCELLED
```

Rule:

```text
One active Inventory Reservation header per Order.
```

Reservation is created only after:

```text
Order confirmed
+
Payment/Credit validation passed
```

Reservation increases `quantity_reserved`, not decrease `quantity_on_hand`.

---

## 31. `inventory_reservation_items`


Lot-level reserved quantities for an Order Item.

```text
inventory_reservation_items
---------------------------
id                          uuid PK
inventory_reservation_id    uuid NOT NULL FK inventory_reservations.id
order_item_id               uuid NOT NULL FK order_items.id
inventory_lot_id            uuid NOT NULL FK inventory_lots.id

base_quantity_reserved      bigint NOT NULL
base_quantity_consumed      bigint NOT NULL DEFAULT 0
base_quantity_released      bigint NOT NULL DEFAULT 0

created_at                  timestamptz NOT NULL
updated_at                  timestamptz NOT NULL
deleted_at                  timestamptz NULL
deleted_by                  uuid NULL FK users.id
```

Constraints:

```text
base_quantity_reserved > 0
base_quantity_consumed >= 0
base_quantity_released >= 0

base_quantity_consumed
+
base_quantity_released
<=
base_quantity_reserved
```

Recommended unique index:

```sql
CREATE UNIQUE INDEX ux_inventory_reservation_item_lot
ON inventory_reservation_items(
    inventory_reservation_id,
    order_item_id,
    inventory_lot_id
)
WHERE deleted_at IS NULL;
```

Remaining reserved amount:

```text
remaining_reserved
=
base_quantity_reserved
-
base_quantity_consumed
-
base_quantity_released
```

Cross-table rule enforced by Backend:

```text
order_item_id must belong to inventory_reservations.order_id
```

Recommended indexes:

```text
(inventory_lot_id)
(order_item_id)
```

# VII. INVENTORY POSTING RULES

## 7.1 Confirm Goods Receipt

Purchase plans keep a unique store-scoped `plan_number`, `committed_at`, and an optional note.
Each plan line can store an estimated cost per purchase package. Committed plans contribute only their remaining
quantities to replenishment. An approved receipt may exceed the planned quantity and the plan retains
its actual quantity received. Approval, reversal and supplier replacement returns update received
quantities alongside the stock movements. Approval decisions and short-close reasons are recorded in the audit log.

Atomic transaction:

```text
Lock the store and receipt
→ Validate receipt lines and lock-protected plan quantities
→ Verify direct-posting eligibility or Store Owner approval of a pending receipt
→ Save PENDING_APPROVAL and exit when owner approval is required
→ Resolve/Create Inventory Lots
→ Create STOCK_IN Movement
→ Post Stock Movement Items
→ Increase quantity_on_hand
→ Increase total_cost_value
→ Increment version
→ Mark Receipt CONFIRMED
```

Weighted-average update:

```text
new_quantity
=
old_quantity + incoming_quantity
```

```text
new_total_cost_value
=
old_total_cost_value
+
(incoming_quantity × incoming_unit_cost)
```

---

## 7.2 Reserve Inventory

Atomic transaction:

```text
Validate Order
→ Select FEFO Lots
→ Lock Lot Balance rows
→ Check available quantity
→ Create Reservation Items
→ Increase quantity_reserved
→ Increment version
```

No Stock Movement is created because reservation does not change physical on-hand quantity.

---

## 7.3 Successful Fulfillment / Delivery

Atomic transaction:

```text
Confirm actual Lots
→ Lock Lot Balance rows
→ Calculate weighted-average cost
→ Create SALE Stock Movement
→ Snapshot COGS
→ Decrease quantity_on_hand
→ Decrease quantity_reserved
→ Mark reserved quantity consumed
→ Increment version
```

---

## 7.4 Release Reservation

```text
Order cancelled
or
remaining fulfillment no longer required

→ decrease quantity_reserved
→ mark reservation quantity released
```

No physical Stock Movement is created.

---

## 7.5 Stocktake Adjustment

```text
Complete physical count
→ calculate discrepancies
→ create ADJUSTMENT_IN / ADJUSTMENT_OUT
→ post movement
→ update Lot Balance
```

---

# VIII. WEIGHTED AVERAGE COST RULE

Costing is maintained **per logical Inventory Lot**, not globally per Product.

```text
Current Average Cost
=
Current Total Cost Value
/
Current Quantity On Hand
```

Incoming goods:

```text
New Total Cost Value
=
Old Total Cost Value
+
Incoming Cost
```

Sale:

```text
COGS
=
Quantity Sold
×
Current Average Cost
```

After sale:

```text
New Total Cost Value
=
Old Total Cost Value
-
COGS
```

`stock_movement_items.unit_cost_snapshot` preserves the exact COGS used at transaction time.

This supports:

```text
Sales Revenue
COGS
Gross Profit
Gross Margin
```

---

# IX. RELATIONSHIPS – TABLES 21–31

```text
suppliers
   ↓ 1:N
goods_receipts
   ↓ 1:N
goods_receipt_items
   ├──────────────→ store_products
   ├──────────────→ product_packagings
   └──────────────→ inventory_lots
                         ↓ 1:1
                  inventory_lot_balances
                         ↓
                  stock_movement_items
                         ↑
                  stock_movements
```

Stocktake:

```text
stocktakes
   ↓ 1:N
stocktake_items
   ↓
inventory_lots

stocktakes
   ↓
Adjustment Stock Movement
```

Reservation:

```text
orders
   ↓
inventory_reservations
   ↓ 1:N
inventory_reservation_items
   ├──→ order_items
   └──→ inventory_lots
```

---

# X. LOCKED DESIGN DECISIONS

1. No Purchase Order workflow.
2. Supplier is retained for receiving traceability.
3. Goods receiving supports Manual Entry and AgriSage Excel Template import.
4. Receipt requires Preview / Validate / Confirm.
5. Confirmed Receipt cannot be silently edited.
6. Inventory is stored in Base Units.
7. Packaging conversion is snapshotted in transactions.
8. One logical Lot may be received multiple times.
9. Inventory Cost uses **Weighted Average Cost per logical Lot**.
10. Inventory availability = `on_hand - reserved`.
11. FEFO is used for lot suggestion/reservation.
12. Expired, blocked, quarantined Lots cannot be sold.
13. Every physical stock change creates a Stock Movement.
14. Reservation does not create a physical Stock Movement.
15. Inventory balance changes require concurrency protection.
16. API DELETE uses Soft Delete only.

---

# XI. SALES

## 32. `carts`

Stores the active online shopping cart of a registered Farmer.

```text
carts
-----
id                  uuid PK
store_id            uuid NOT NULL FK stores.id
farmer_profile_id   uuid NOT NULL FK farmer_profiles.id

status              varchar(20) NOT NULL

converted_order_id  uuid NULL FK orders.id
converted_at        timestamptz NULL

created_at          timestamptz NOT NULL
updated_at          timestamptz NOT NULL
deleted_at          timestamptz NULL
deleted_by          uuid NULL FK users.id
```

Statuses:

```text
ACTIVE
CONVERTED
ABANDONED
```

Rules:

```text
Only registered Farmers have carts.
Walk-in customers do not have Cart records.
Only one ACTIVE Cart per Farmer per Store.
```

Recommended partial unique index:

```text
UNIQUE(store_id, farmer_profile_id)
WHERE status = 'ACTIVE'
  AND deleted_at IS NULL
```

When checkout succeeds:

```text
Cart
→ Order created
→ Cart status = CONVERTED
→ converted_order_id assigned
```

---

## 33. `cart_items`

Stores product packaging and quantity selected in a Farmer Cart.

```text
cart_items
----------
id                      uuid PK
cart_id                 uuid NOT NULL FK carts.id
store_product_id        uuid NOT NULL FK store_products.id
product_packaging_id    uuid NOT NULL FK product_packagings.id

quantity                bigint NOT NULL

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Constraints:

```text
quantity > 0

UNIQUE(
    cart_id,
    store_product_id,
    product_packaging_id
)
for active records
```

Important pricing rule:

```text
Cart Item does NOT become the financial price snapshot.
```

Current customer-group price is recalculated when displaying the cart and again during checkout.

The authoritative selling-price snapshot is created only in:

```text
order_items
```

This prevents stale Cart prices from becoming historical transaction prices.

---

## 34. `orders`

2026-12-09 sales/fulfillment revision (user acceptance criteria): `settlement_type` also accepts `COD`, only with `fulfillment_type = DELIVERY`. COD never uses customer credit or creates a Debt Entry. WALK_IN may use FULL_PAYMENT or COD. `status` additionally accepts `OUT_FOR_DELIVERY` for goods handed to the driver. Existing statuses and stored rows are retained. See `api-flows/SALES_FULFILLMENT.md` and migration `20261209145951_SalesFulfillmentCod`.

The same revision adds nullable `deliveries.issue_stock_movement_id` (FK stock_movements, NoAction) and `deliveries.stock_returned_at`. Null issue marker on an already-dispatched historical note means legacy completion-time posting. New handovers issue once at dispatch; actual delivered quantities control debt and revenue recognition. Returning undelivered stock requires explicit physical receipt and a RETURN_IN movement at its original issued cost.

Two custody tables extend the current 98-table model to 100 tables. `cod_collections`: UUID id; required store_id, delivery_id, delivery_attempt_id, driver_member_id, payment_id, collected_by FKs (Restrict); collected_at; amount numeric(18,2) > 0; remitted_amount numeric(18,2) default 0, between 0 and amount; standard created/updated/soft-delete audit columns. payment_id and delivery_attempt_id each have a unique index. Operational index: (store_id, driver_member_id, collected_at). `cod_remittances`: UUID id; required collection_id FK cod_collections and received_by FK users (Restrict); received_at; amount numeric(18,2) > 0; note varchar(1000); standard audit columns. These are immutable financial history: deletion is refused by the Domain. Remitting money does not add a Payment or Debt Transaction.

Debt fulfillment idempotency now uses unique delivery_attempt_id when present; unique source_stock_movement_id remains for records without an attempt. This permits several successful partial attempts against one physical dispatch movement without posting stock again. No old Debt Entry is rewritten. The migration must be preceded by the read-only checks in `docs/verification/sales-fulfillment-cod-preflight.sql` on a restored backup.


Represents online Farmer orders and Store counter orders.

```text
orders
------
id                          uuid PK
store_id                    uuid NOT NULL FK stores.id

order_number                varchar(50) NOT NULL

source                      varchar(30) NOT NULL
customer_type               varchar(20) NOT NULL
farmer_profile_id           uuid NULL FK farmer_profiles.id

created_by                  uuid NOT NULL FK users.id

customer_group_id_snapshot  uuid NULL FK customer_groups.id
price_list_id_snapshot      uuid NULL FK price_lists.id

customer_name_snapshot      varchar(150) NOT NULL
customer_phone_snapshot     varchar(20) NULL

settlement_type             varchar(20) NOT NULL
credit_term_days_snapshot   integer NULL

fulfillment_type            varchar(20) NOT NULL

source_address_id           uuid NULL FK user_addresses.id

recipient_name_snapshot     varchar(150) NULL
recipient_phone_snapshot    varchar(20) NULL
delivery_address_line       varchar(500) NULL
delivery_ward               varchar(150) NULL
delivery_district           varchar(150) NULL
delivery_province           varchar(150) NULL
delivery_latitude           numeric(10,7) NULL
delivery_longitude          numeric(10,7) NULL

status                      varchar(40) NOT NULL

subtotal_amount             numeric(18,2) NOT NULL DEFAULT 0
total_amount                numeric(18,2) NOT NULL DEFAULT 0

note                        varchar(1000) NULL

confirmed_at                timestamptz NULL
confirmed_by                uuid NULL FK users.id

pickup_completed_at         timestamptz NULL
pickup_completed_by         uuid NULL FK users.id

completed_at                timestamptz NULL

cancelled_at                timestamptz NULL
cancelled_by                uuid NULL FK users.id
cancel_reason               varchar(1000) NULL

version                     bigint NOT NULL DEFAULT 0

created_at                  timestamptz NOT NULL
updated_at                  timestamptz NOT NULL
deleted_at                  timestamptz NULL
deleted_by                  uuid NULL FK users.id
```

`source`:

```text
FARMER_WEB
FARMER_MOBILE
COUNTER
```

`customer_type`:

```text
REGISTERED
WALK_IN
```

`settlement_type`:

```text
FULL_PAYMENT
CREDIT
```

`fulfillment_type`:

```text
PICKUP
DELIVERY
```

Recommended statuses:

```text
PENDING_CONFIRMATION
CONFIRMED
PREPARING
READY_FOR_FULFILLMENT
PARTIALLY_FULFILLED
COMPLETED
CANCELLED
PARTIALLY_CANCELLED
```

Constraints:

```text
UNIQUE(store_id, order_number)

subtotal_amount >= 0
total_amount >= 0

credit_term_days_snapshot >= 0 when not NULL
```

Customer/settlement rules:

```text
REGISTERED
→ farmer_profile_id IS NOT NULL

WALK_IN
→ farmer_profile_id IS NULL
→ settlement_type = FULL_PAYMENT
→ no individual Credit Profile / Debt Account

settlement_type = CREDIT
→ customer_type = REGISTERED
→ ACTIVE Farmer Credit Profile required
→ credit_term_days_snapshot required
```

`credit_term_days_snapshot` is captured when the Credit Order is approved/confirmed.  
Future Credit Tier changes do not alter this Order's payment terms.

Debt due date later uses:

```text
fulfillment date
+
orders.credit_term_days_snapshot
```

Registered Farmer orders snapshot:

```text
Customer Group
Price List
Customer Name
Customer Phone
```

Delivery orders snapshot the destination address so later edits to `user_addresses` do not rewrite history.

Pickup:

```text
PICKUP
→ no Delivery record
→ physical handover triggers SALE stock posting and financial posting
```

Farmer self-cancellation:

```text
only while PENDING_CONFIRMATION
```

Recommended indexes:

```text
(store_id, created_at DESC)
(farmer_profile_id, created_at DESC)
(status, created_at DESC)
(fulfillment_type, status)
(settlement_type, status)
```

## 35. `order_items`


Authoritative commercial snapshot of each ordered Product Packaging.

```text
order_items
-----------
id                              uuid PK
order_id                        uuid NOT NULL FK orders.id
store_product_id                uuid NOT NULL FK store_products.id
product_packaging_id            uuid NOT NULL FK product_packagings.id

product_sku_snapshot            varchar(50) NOT NULL
product_name_snapshot           varchar(255) NOT NULL
packaging_name_snapshot         varchar(150) NOT NULL

quantity                        bigint NOT NULL
conversion_to_base_snapshot     bigint NOT NULL
base_quantity                   bigint NOT NULL

suggested_unit_price            numeric(18,2) NOT NULL
unit_price                      numeric(18,2) NOT NULL
line_total_amount               numeric(18,2) NOT NULL

price_overridden                boolean NOT NULL DEFAULT false
override_reason                 varchar(500) NULL
overridden_by                   uuid NULL FK users.id

fulfilled_base_quantity         bigint NOT NULL DEFAULT 0
cancelled_base_quantity         bigint NOT NULL DEFAULT 0

status                          varchar(30) NOT NULL

created_at                      timestamptz NOT NULL
updated_at                      timestamptz NOT NULL
deleted_at                      timestamptz NULL
deleted_by                      uuid NULL FK users.id
```

Statuses:

```text
PENDING
PARTIALLY_FULFILLED
FULFILLED
CANCELLED
PARTIALLY_CANCELLED
```

Constraints:

```text
quantity > 0
conversion_to_base_snapshot > 0

base_quantity =
quantity × conversion_to_base_snapshot

suggested_unit_price >= 0
unit_price >= 0
line_total_amount >= 0

fulfilled_base_quantity >= 0
cancelled_base_quantity >= 0

fulfilled_base_quantity
+
cancelled_base_quantity
<=
base_quantity
```

Pricing semantics:

```text
suggested_unit_price
=
system suggested price for the selected Packaging from the applicable Price List

unit_price
=
actual final selling price
```

If:

```text
price_overridden = true
```

then:

```text
override_reason required
overridden_by required
```

The name `suggested_unit_price` intentionally avoids confusion with the Inventory term **Base Unit**.

COGS is not stored here.  
COGS is determined when actual Lots are fulfilled.

Recommended indexes:

```text
(order_id)
(store_product_id)
(status)
```

# XII. PAYMENT

## 36. `payments`

Stores every incoming payment transaction.

The same table is used for:

```text
Order upfront/full payment
Debt repayment
Cash payment
payOS online payment
```

```text
payments
--------
id                      uuid PK
store_id                uuid NOT NULL FK stores.id

payment_number          varchar(50) NOT NULL

payer_farmer_profile_id uuid NULL FK farmer_profiles.id
order_id                uuid NULL FK orders.id          (§35.18)

payment_context         varchar(30) NOT NULL
payment_method          varchar(20) NOT NULL

amount                  numeric(18,2) NOT NULL
currency                char(3) NOT NULL DEFAULT 'VND'

status                  varchar(30) NOT NULL

provider                varchar(30) NULL
provider_order_code     bigint NULL
provider_payment_link_id varchar(150) NULL
provider_transaction_id varchar(150) NULL
checkout_url            varchar(1500) NULL
provider_metadata       jsonb NULL

confirmation_source     varchar(30) NULL

initiated_at            timestamptz NOT NULL
confirmed_at            timestamptz NULL
confirmed_by            uuid NULL FK users.id

failed_at               timestamptz NULL
cancelled_at            timestamptz NULL

created_by              uuid NULL FK users.id
note                    varchar(1000) NULL
proof_file_url          varchar(1000) NULL -- uploaded bank-transfer evidence; nullable for legacy receipts

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

`payment_context`:

```text
ORDER_PAYMENT
DEBT_REPAYMENT
```

`payment_method`:

```text
CASH
PAYOS
BANK_TRANSFER
```

2026-10-04 additive receipt policy: BANK_TRANSFER is a manually reviewed debt repayment.
It remains PENDING until Manage staff confirms (PAID, STAFF) or rejects (FAILED, reason in audit_logs).
No pending/rejected money reduces debt. Existing payOS confirmation remains webhook-only.

Statuses:

```text
PENDING
PAID
FAILED
CANCELLED
PARTIALLY_REFUNDED
REFUNDED
```

`confirmation_source`:

```text
STAFF
PAYOS_WEBHOOK
```

Constraints:

```text
UNIQUE(store_id, payment_number)

amount > 0
```

Recommended unique provider index:

```text
UNIQUE(provider_order_code)
WHERE provider_order_code IS NOT NULL
```

Cash flow:

```text
Cash received
→ Staff submits the receipt for approval
→ Store Owner approves stock entry or rejects the receipt with a reason so staff can revise and resubmit
→ status = PAID
→ confirmation_source = STAFF
```

payOS flow:

```text
Backend creates Payment = PENDING
→ Backend creates payOS payment link
→ Farmer opens checkoutUrl
→ payOS webhook reaches backend
→ verify signature + amount + order code
→ idempotently mark Payment = PAID
→ confirmation_source = PAYOS_WEBHOOK
```

The return URL from payOS is not the source of truth.

Provider secrets remain only in Backend configuration.

---

## 37. `payment_allocations`


Allocates one confirmed Payment either to an Order prepayment pool or to one Debt Entry.

```text
payment_allocations
-------------------
id                              uuid PK
payment_id                      uuid NOT NULL FK payments.id

allocation_type                 varchar(20) NOT NULL

order_id                        uuid NULL FK orders.id
debt_entry_id                   uuid NULL FK debt_entries.id

allocated_amount                numeric(18,2) NOT NULL

prepayment_consumed_amount      numeric(18,2) NOT NULL DEFAULT 0

status                          varchar(20) NOT NULL

allocated_at                    timestamptz NOT NULL
allocated_by                    uuid NULL FK users.id

reversed_at                     timestamptz NULL
reversed_by                     uuid NULL FK users.id
reversal_reason                 varchar(500) NULL

created_at                      timestamptz NOT NULL
updated_at                      timestamptz NOT NULL
deleted_at                      timestamptz NULL
deleted_by                      uuid NULL FK users.id
```

`allocation_type`:

```text
ORDER
DEBT
```

Statuses:

```text
ACTIVE
REVERSED
```

Constraints:

```text
allocated_amount > 0

prepayment_consumed_amount >= 0
prepayment_consumed_amount <= allocated_amount
```

Exactly one target:

```text
ORDER
→ order_id IS NOT NULL
→ debt_entry_id IS NULL

DEBT
→ debt_entry_id IS NOT NULL
→ order_id IS NULL
→ prepayment_consumed_amount = 0
```

Total active allocations must satisfy:

```text
SUM(allocated_amount)
<=
payments.amount
```

### ORDER allocation

Represents confirmed money paid against the Order.

Available unapplied prepayment:

```text
allocated_amount - prepayment_consumed_amount
```

### DEBT allocation

Represents the exact share of a Payment applied to one Debt Entry.

Ledger trace:

```text
Payment
→ Payment Allocation
→ Debt Transaction
```

`debt_transactions.payment_allocation_id` references this exact allocation.

Recommended indexes:

```text
(payment_id)
(order_id)
(debt_entry_id)
(status)
```

# XIII. DELIVERY

## 38. `deliveries`

One Order may have multiple Delivery Notes.

```text
deliveries
----------
id                          uuid PK
store_id                    uuid NOT NULL FK stores.id
order_id                    uuid NOT NULL FK orders.id

delivery_number             varchar(50) NOT NULL

assigned_to_member_id       uuid NULL FK store_members.id

recipient_name_snapshot     varchar(150) NOT NULL
recipient_phone_snapshot    varchar(20) NOT NULL

address_line_snapshot       varchar(500) NOT NULL
ward_snapshot               varchar(150) NULL
district_snapshot           varchar(150) NULL
province_snapshot           varchar(150) NOT NULL

latitude_snapshot           numeric(10,7) NULL
longitude_snapshot          numeric(10,7) NULL

scheduled_at                timestamptz NULL
dispatched_at               timestamptz NULL
completed_at                timestamptz NULL

status                      varchar(30) NOT NULL
note                        varchar(1000) NULL

created_by                  uuid NOT NULL FK users.id

cancelled_at                timestamptz NULL
cancelled_by                uuid NULL FK users.id
cancel_reason               varchar(1000) NULL

created_at                  timestamptz NOT NULL
updated_at                  timestamptz NOT NULL
deleted_at                  timestamptz NULL
deleted_by                  uuid NULL FK users.id
```

Statuses:

```text
DRAFT
ASSIGNED
OUT_FOR_DELIVERY
PARTIALLY_DELIVERED
RETRY_PENDING
DELIVERED
CANCELLED
```

Constraint:

```text
UNIQUE(store_id, delivery_number)
```

Rules:

```text
orders.fulfillment_type must be DELIVERY.
One Order may have N Deliveries.
A failed attempt does not automatically cancel a Delivery.
```

Address is snapshotted again at Delivery creation because a later delivery round may intentionally use a changed destination.

---

## 39. `delivery_items`

Stores the Order Item quantity planned for a specific Delivery Note.

```text
delivery_items
--------------
id                          uuid PK
delivery_id                 uuid NOT NULL FK deliveries.id
order_item_id               uuid NOT NULL FK order_items.id

planned_quantity            bigint NOT NULL
conversion_to_base_snapshot bigint NOT NULL
planned_base_quantity       bigint NOT NULL

delivered_base_quantity     bigint NOT NULL DEFAULT 0
cancelled_base_quantity     bigint NOT NULL DEFAULT 0

status                      varchar(30) NOT NULL

created_at                  timestamptz NOT NULL
updated_at                  timestamptz NOT NULL
deleted_at                  timestamptz NULL
deleted_by                  uuid NULL FK users.id
```

Statuses:

```text
PENDING
PARTIALLY_DELIVERED
DELIVERED
CANCELLED
PARTIALLY_CANCELLED
```

Constraints:

```text
planned_quantity > 0
conversion_to_base_snapshot > 0

planned_base_quantity
=
planned_quantity × conversion_to_base_snapshot

delivered_base_quantity >= 0
cancelled_base_quantity >= 0

delivered_base_quantity
+
cancelled_base_quantity
<=
planned_base_quantity
```

Across all active Delivery Items for the same Order Item:

```text
planned quantities must not exceed
Order Item remaining fulfillable quantity.
```

---

## 40. `delivery_item_lot_allocations`

Defines which Inventory Lots are physically prepared for each Delivery Item.

```text
delivery_item_lot_allocations
-----------------------------
id                              uuid PK
delivery_item_id                uuid NOT NULL FK delivery_items.id

inventory_lot_id                uuid NOT NULL FK inventory_lots.id
inventory_reservation_item_id   uuid NULL FK inventory_reservation_items.id

allocated_base_quantity         bigint NOT NULL
delivered_base_quantity         bigint NOT NULL DEFAULT 0
released_base_quantity          bigint NOT NULL DEFAULT 0

status                          varchar(30) NOT NULL

created_at                      timestamptz NOT NULL
updated_at                      timestamptz NOT NULL
deleted_at                      timestamptz NULL
deleted_by                      uuid NULL FK users.id
```

Statuses:

```text
ALLOCATED
PARTIALLY_DELIVERED
DELIVERED
RELEASED
CANCELLED
```

Constraints:

```text
allocated_base_quantity > 0

delivered_base_quantity >= 0
released_base_quantity >= 0

delivered_base_quantity
+
released_base_quantity
<=
allocated_base_quantity
```

Normal flow:

```text
Inventory Reservation Item
→ Delivery Lot Allocation
```

If staff changes the actual Lot before dispatch:

```text
release old reserved Lot
→ reserve replacement Lot
→ update Delivery Lot Allocation
```

so inventory reservation and physical preparation remain consistent.

---

## 41. `delivery_attempts`

Stores each actual delivery attempt.

```text
delivery_attempts
-----------------
id                      uuid PK
delivery_id             uuid NOT NULL FK deliveries.id

attempt_number          integer NOT NULL
attempted_by_member_id  uuid NOT NULL FK store_members.id

status                  varchar(30) NOT NULL

started_at              timestamptz NOT NULL
completed_at            timestamptz NULL

failure_reason_code     varchar(50) NULL
note                    varchar(1000) NULL

receiver_name           varchar(150) NULL
proof_image_url         varchar(1000) NULL

sale_stock_movement_id  uuid NULL FK stock_movements.id

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Statuses:

```text
IN_PROGRESS
SUCCESS
PARTIAL_SUCCESS
FAILED
CANCELLED
```

Constraint:

```text
UNIQUE(delivery_id, attempt_number)
```

Rules:

```text
SUCCESS / PARTIAL_SUCCESS with delivered quantity
→ proof_image_url required
```

For each attempt that successfully transfers goods:

```text
Delivery Attempt
→ SALE Stock Movement
```

The stock movement records the exact Lots physically issued.

A failed attempt without delivered goods:

```text
does NOT create SALE Stock Movement
does NOT create Debt
```

---

## 42. `delivery_attempt_items` — NEW TABLE ADDED DURING DETAILED DESIGN


This table is required because one Delivery may have multiple Attempts and each Attempt may partially deliver specific Lot quantities.

```text
delivery_attempt_items
----------------------
id                              uuid PK
delivery_attempt_id             uuid NOT NULL FK delivery_attempts.id
delivery_item_lot_allocation_id uuid NOT NULL FK delivery_item_lot_allocations.id

attempted_base_quantity         bigint NOT NULL
delivered_base_quantity         bigint NOT NULL DEFAULT 0
failed_base_quantity            bigint NOT NULL DEFAULT 0

note                            varchar(500) NULL

created_at                      timestamptz NOT NULL
updated_at                      timestamptz NOT NULL
deleted_at                      timestamptz NULL
deleted_by                      uuid NULL FK users.id
```

Constraints:

```text
attempted_base_quantity > 0

delivered_base_quantity >= 0
failed_base_quantity >= 0

delivered_base_quantity
+
failed_base_quantity
=
attempted_base_quantity
```

Recommended unique index:

```sql
CREATE UNIQUE INDEX ux_delivery_attempt_allocation
ON delivery_attempt_items(
    delivery_attempt_id,
    delivery_item_lot_allocation_id
)
WHERE deleted_at IS NULL;
```

Across all attempts:

```text
cumulative delivered quantity
<=
delivery_item_lot_allocations.allocated_base_quantity
```

Example:

```text
Allocation Lot A = 20 Bags

Attempt 1:
attempted = 20
delivered = 18
failed = 2

Attempt 2:
attempted = 2
delivered = 2
failed = 0
```

Recommended indexes:

```text
(delivery_attempt_id)
(delivery_item_lot_allocation_id)
```

## 43. `delivery_incidents`

Stores delivery problems and their resolution.

```text
delivery_incidents
------------------
id                              uuid PK
delivery_id                     uuid NOT NULL FK deliveries.id
delivery_attempt_id             uuid NULL FK delivery_attempts.id
delivery_item_lot_allocation_id uuid NULL FK delivery_item_lot_allocations.id

incident_type                   varchar(40) NOT NULL

affected_base_quantity          bigint NULL

description                     varchar(1000) NOT NULL

status                          varchar(20) NOT NULL
resolution_type                 varchar(40) NULL
resolution_note                 varchar(1000) NULL

evidence_image_url              varchar(1000) NULL

related_stock_movement_id       uuid NULL FK stock_movements.id

reported_by                     uuid NOT NULL FK users.id
reported_at                     timestamptz NOT NULL

resolved_by                     uuid NULL FK users.id
resolved_at                     timestamptz NULL

created_at                      timestamptz NOT NULL
updated_at                      timestamptz NOT NULL
deleted_at                      timestamptz NULL
deleted_by                      uuid NULL FK users.id
```

Incident types:

```text
CUSTOMER_ABSENT
UNREACHABLE
CUSTOMER_REFUSED
DAMAGED
WEATHER
VEHICLE_ISSUE
ADDRESS_ISSUE
OTHER
```

Statuses:

```text
OPEN
RESOLVED
```

Resolution types:

```text
RETRY_DELIVERY
REPLACE_GOODS
RETURN_TO_STORE
WRITE_OFF
CANCEL_REMAINDER
NO_ACTION
OTHER
```

Rules:

For damaged goods:

```text
Incident
→ return/quarantine if physically returned
→ adjustment/write-off if unusable
→ optional replacement through later Delivery
```

Any inventory-affecting resolution must create an auditable Stock Movement.

---

# XIV. CREDIT MANAGEMENT

## 44. `credit_tiers`

Stores default credit-policy tiers.

```text
credit_tiers
------------
id                          uuid PK
store_id                    uuid NOT NULL FK stores.id

code                        varchar(30) NOT NULL
name                        varchar(100) NOT NULL
description                 varchar(500) NULL

default_credit_limit        numeric(18,2) NOT NULL DEFAULT 0
default_payment_term_days   integer NOT NULL DEFAULT 0
interest_free_months        integer NOT NULL DEFAULT 1   -- 2026-12-15 (migration CreditInterestPolicy)

is_active                   boolean NOT NULL DEFAULT true

created_at                  timestamptz NOT NULL
updated_at                  timestamptz NOT NULL
deleted_at                  timestamptz NULL
deleted_by                  uuid NULL FK users.id
```

Examples:

```text
STANDARD
SILVER
GOLD
VIP
```

Constraints:

```text
UNIQUE(store_id, code)

default_credit_limit >= 0
default_payment_term_days >= 0
interest_free_months BETWEEN 1 AND 3
```

Credit Tier provides defaults.

The individual Farmer Credit Profile remains authoritative.

No overdue interest/penalty is calculated in MVP.

---

## 45. `farmer_credit_profiles`

Stores the current individual credit policy for a registered Farmer.

```text
farmer_credit_profiles
----------------------
id                      uuid PK
store_id                uuid NOT NULL FK stores.id
farmer_profile_id       uuid NOT NULL FK farmer_profiles.id

credit_tier_id          uuid NULL FK credit_tiers.id

credit_limit            numeric(18,2) NOT NULL DEFAULT 0
status                  varchar(20) NOT NULL

approved_by             uuid NOT NULL FK users.id
approved_at             timestamptz NOT NULL

note                    varchar(1000) NULL

version                 bigint NOT NULL DEFAULT 0

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Statuses:

```text
ACTIVE
SUSPENDED
BLOCKED
```

Constraints:

```text
UNIQUE(store_id, farmer_profile_id)

credit_limit >= 0
```

Do **not** store duplicated:

```text
outstanding_receivable
reserved_credit
available_credit
```

as independent authoritative fields.

They are determined from:

```text
debt_accounts.current_balance
+
active credit_reservations
```

Available credit:

```text
credit_limit
-
outstanding_receivable
-
remaining_reserved_credit
```

Credit is available only when Profile status is:

```text
ACTIVE
```

---

## 46. `credit_limit_histories`

Stores every Credit Tier / Credit Limit change.

```text
credit_limit_histories
----------------------
id                          uuid PK
farmer_credit_profile_id    uuid NOT NULL FK farmer_credit_profiles.id

old_credit_tier_id          uuid NULL FK credit_tiers.id
new_credit_tier_id          uuid NULL FK credit_tiers.id

old_credit_limit            numeric(18,2) NOT NULL
new_credit_limit            numeric(18,2) NOT NULL

reason                      varchar(1000) NOT NULL

changed_by                  uuid NOT NULL FK users.id
changed_at                  timestamptz NOT NULL

created_at                  timestamptz NOT NULL
updated_at                  timestamptz NOT NULL
deleted_at                  timestamptz NULL
deleted_by                  uuid NULL FK users.id
```

Constraints:

```text
old_credit_limit >= 0
new_credit_limit >= 0
```

Store Owner and Sales Staff may change credit limits.

Every change must also be represented in `audit_logs`.

---

## 47. `credit_reservations`

Reserves credit exposure for confirmed credit Orders that are not yet fully fulfilled.

```text
credit_reservations
-------------------
id                          uuid PK
store_id                    uuid NOT NULL FK stores.id
farmer_credit_profile_id    uuid NOT NULL FK farmer_credit_profiles.id
order_id                    uuid NOT NULL FK orders.id

amount_reserved             numeric(18,2) NOT NULL
amount_consumed             numeric(18,2) NOT NULL DEFAULT 0
amount_released             numeric(18,2) NOT NULL DEFAULT 0

status                      varchar(30) NOT NULL

reserved_at                 timestamptz NOT NULL
reserved_by                 uuid NOT NULL FK users.id

released_at                 timestamptz NULL
released_by                 uuid NULL FK users.id
release_reason              varchar(500) NULL

created_at                  timestamptz NOT NULL
updated_at                  timestamptz NOT NULL
deleted_at                  timestamptz NULL
deleted_by                  uuid NULL FK users.id
```

Statuses:

```text
ACTIVE
PARTIALLY_CONSUMED
CONSUMED
RELEASED
CANCELLED
```

Constraints:

```text
amount_reserved >= 0
amount_consumed >= 0
amount_released >= 0

amount_consumed
+
amount_released
<=
amount_reserved
```

Recommended rule:

```text
One active Credit Reservation per Order.
```

Initial reservation:

```text
Required Credit
=
Order Total
-
Confirmed Upfront Payment
```

Before creating reservation:

```text
Required Credit
<=
Available Credit
```

If Farmer makes additional confirmed upfront payment before fulfillment:

```text
reduce/release equivalent unused Credit Reservation
```

At fulfillment:

```text
Fulfilled Value
-
Applicable Remaining Prepayment
=
New Receivable
```

That amount:

```text
Credit Reservation
→ amount_consumed
```

and becomes:

```text
Debt Entry
```

Order cancellation:

```text
unused reservation
→ amount_released
```

---

# XV. ACCOUNTS RECEIVABLE / DEBT

## 48. `debt_accounts`

One Accounts Receivable account per registered Farmer per Store.

```text
debt_accounts
-------------
id                      uuid PK
store_id                uuid NOT NULL FK stores.id
farmer_profile_id       uuid NOT NULL FK farmer_profiles.id

current_balance         numeric(18,2) NOT NULL DEFAULT 0

status                  varchar(20) NOT NULL
last_transaction_at     timestamptz NULL

version                 bigint NOT NULL DEFAULT 0

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Statuses:

```text
ACTIVE
BLOCKED
CLOSED
```

Constraints:

```text
UNIQUE(store_id, farmer_profile_id)

current_balance >= 0
```

`current_balance` is a transactionally maintained aggregate/cache.

The detailed ledger remains:

```text
debt_transactions
```

Whenever a Debt Transaction is posted:

```text
insert Debt Transaction
+
update Debt Account current_balance
+
increment version
```

inside the same database transaction.

This makes credit-limit checks efficient without losing ledger traceability.

---

## 49. `debt_entries`

Manual entries additionally retain nullable `incurred_on` (date), `proof_file_url` (varchar(1000)), and `is_opening_debt` (boolean, default false). Legacy entries keep null dates/evidence. New manual entries require an incurred date; opening balances require evidence. Interest-bearing manual entries use a separate one-payment SeasonEnd plan with explicit monthly rate and start date in `received_on`, zero free months and zero overdue rate; the existing monthly accrual rules apply. Each manual entry is its own interest group. Posting time remains the actual audit/ledger time.



Represents one concrete Accounts Receivable obligation.

Normally one Debt Entry is created per successful credit fulfillment event.

2026-10-04 posting safety: `source_stock_movement_id` is unique when non-null, so retrying the same
fulfillment cannot create duplicate debt. Orders with distinct partial fulfillments retain distinct entries.
Likewise, PAYMENT debt transactions have a unique non-null `payment_allocation_id`.

```text
debt_entries
------------
id                          uuid PK
debt_account_id             uuid NOT NULL FK debt_accounts.id

entry_number                varchar(50) NOT NULL

order_id                    uuid NULL FK orders.id
delivery_id                 uuid NULL FK deliveries.id
delivery_attempt_id         uuid NULL FK delivery_attempts.id
source_stock_movement_id    uuid NULL FK stock_movements.id

source_type                 varchar(30) NOT NULL

fulfillment_value           numeric(18,2) NOT NULL
prepayment_applied_amount   numeric(18,2) NOT NULL DEFAULT 0

original_amount             numeric(18,2) NOT NULL
outstanding_amount          numeric(18,2) NOT NULL

due_date                    date NOT NULL

status                      varchar(30) NOT NULL

created_by                  uuid NOT NULL FK users.id

created_at                  timestamptz NOT NULL
updated_at                  timestamptz NOT NULL
deleted_at                  timestamptz NULL
deleted_by                  uuid NULL FK users.id
```

`source_type`:

```text
DELIVERY
PICKUP
MANUAL_ADJUSTMENT
```

Statuses:

```text
OPEN
PARTIALLY_PAID
PAID
DISPUTED
ADJUSTED
CANCELLED
```

Constraints:

```text
UNIQUE(entry_number)

fulfillment_value >= 0
prepayment_applied_amount >= 0
original_amount >= 0
outstanding_amount >= 0

prepayment_applied_amount <= fulfillment_value

original_amount
=
fulfillment_value - prepayment_applied_amount

outstanding_amount <= original_amount
```

Source requirements:

```text
DELIVERY
→ order_id NOT NULL
→ delivery_id NOT NULL
→ source_stock_movement_id NOT NULL

PICKUP
→ order_id NOT NULL
→ source_stock_movement_id NOT NULL

MANUAL_ADJUSTMENT
→ source_stock_movement_id may be NULL
```

Debt is never created at Order confirmation.

For normal Credit fulfillment:

```text
Successful fulfillment
→ calculate delivered value
→ apply remaining confirmed Order prepayment
→ create Debt Entry for unpaid amount
→ create CREDIT_SALE Debt Transaction
→ consume matching Credit Reservation
```

Due date:

```text
fulfillment date
+
orders.credit_term_days_snapshot
```

Recommended indexes:

```text
(debt_account_id, status, due_date)
(status, due_date)
(order_id)
(delivery_id)
(source_stock_movement_id)
```

## 50. `debt_entry_actions`


Stores disputes and staff decisions affecting a Debt Entry.

```text
debt_entry_actions
------------------
id                           uuid PK
debt_entry_id                uuid NOT NULL FK debt_entries.id

action_type                  varchar(30) NOT NULL

previous_outstanding_amount  numeric(18,2) NULL
adjustment_amount            numeric(18,2) NULL
resulting_outstanding_amount numeric(18,2) NULL

old_due_date                 date NULL
new_due_date                 date NULL

reason                       varchar(1000) NOT NULL

created_by                   uuid NOT NULL FK users.id
created_at                   timestamptz NOT NULL

updated_at                   timestamptz NOT NULL
deleted_at                   timestamptz NULL
deleted_by                   uuid NULL FK users.id
```

Action types:

```text
DISPUTE
KEEP
ADJUST
CANCEL
CHANGE_DUE_DATE
```

Rules:

```text
DISPUTE
→ does not automatically change receivable amount

KEEP
→ amount unchanged

ADJUST
→ one or more Debt Transactions reference this Action

CANCEL
→ negative Debt Transaction removes the remaining valid receivable

CHANGE_DUE_DATE
→ old_due_date + new_due_date recorded
```

Relationship:

```text
Debt Entry Action
1
→ 0..N Debt Transactions
```

The relationship is stored only through:

```text
debt_transactions.debt_entry_action_id
```

There is no reverse `related_debt_transaction_id`, avoiding a circular redundant FK.

Recommended index:

```text
(debt_entry_id, created_at DESC)
```

## 51. `debt_transactions`


Immutable Accounts Receivable ledger.

```text
debt_transactions
-----------------
id                          uuid PK
debt_account_id             uuid NOT NULL FK debt_accounts.id
debt_entry_id               uuid NULL FK debt_entries.id

payment_allocation_id       uuid NULL FK payment_allocations.id
sales_return_id             uuid NULL FK sales_returns.id
debt_entry_action_id        uuid NULL FK debt_entry_actions.id

transaction_type            varchar(30) NOT NULL

amount_delta                numeric(18,2) NOT NULL
balance_after               numeric(18,2) NOT NULL

occurred_at                 timestamptz NOT NULL
status                      varchar(20) NOT NULL

reversal_of_transaction_id  uuid NULL FK debt_transactions.id

created_by                  uuid NULL FK users.id
note                        varchar(1000) NULL

created_at                  timestamptz NOT NULL
updated_at                  timestamptz NOT NULL
deleted_at                  timestamptz NULL
deleted_by                  uuid NULL FK users.id
```

Transaction types:

```text
CREDIT_SALE
PAYMENT
ADJUSTMENT_IN
ADJUSTMENT_OUT
RETURN
REVERSAL
```

Statuses:

```text
POSTED
REVERSED
```

A repayment recorded by mistake (2026-12-30): its `PAYMENT` row and the `REVERSAL` row that undoes it
(`reversal_of_transaction_id`, no `payment_allocation_id`) are both `REVERSED`. Their amounts add up to zero, so the
sum of all rows and the sum of the `POSTED` rows both equal `debt_accounts.current_balance`. This is the only change
made to a ledger row after it is posted.

Sign convention:

```text
positive amount_delta → receivable increases
negative amount_delta → receivable decreases
```

Examples:

```text
Credit Sale       +40M
Debt Payment      -10M
Return Adjustment  -5M
Manual Increase    +2M
```

Constraints:

```text
amount_delta <> 0
balance_after >= 0
```

Source rules:

```text
transaction_type = PAYMENT
→ payment_allocation_id NOT NULL
→ referenced allocation_type = DEBT

transaction_type = RETURN
→ sales_return_id normally NOT NULL

ADJUSTMENT_IN / ADJUSTMENT_OUT
→ debt_entry_action_id normally NOT NULL
```

Posting:

```text
Lock Debt Account
→ validate source
→ calculate new balance
→ insert Debt Transaction
→ update debt_accounts.current_balance
→ update Debt Entry outstanding amount when applicable
→ increment version
→ commit
```

No posted Debt Transaction is physically deleted or silently edited.

Recommended indexes:

```text
(debt_account_id, occurred_at DESC)
(debt_entry_id, occurred_at DESC)
(payment_allocation_id)
(sales_return_id)
(debt_entry_action_id)
(reversal_of_transaction_id)
```

# XVI. END-TO-END ORDER → CREDIT → DELIVERY → DEBT FLOW

## A. Registered Farmer with full upfront payment

```text
Order Total = 50M
Confirmed Payment = 50M

Required Credit = 0

→ no Credit Reservation required
→ Inventory Reservation created
→ goods fulfilled
→ SALE Stock Movement
→ consume Payment prepayment
→ no Debt Entry
→ Order completes
```

---

## B. Registered Farmer with no upfront payment

```text
Order Total = 50M
Confirmed Payment = 0

Required Credit = 50M

→ check Available Credit
→ reserve 50M Credit
→ reserve Inventory
→ Delivery succeeds for 20M
→ consume 20M Credit Reservation
→ create Debt Entry 20M
→ remaining Credit Reservation = 30M
```

Second delivery:

```text
30M delivered
→ consume remaining 30M Credit Reservation
→ create Debt Entry 30M
→ reservation CONSUMED
```

Total outstanding:

```text
50M
```

---

## C. Registered Farmer with partial upfront payment

```text
Order Total = 50M
Confirmed Prepayment = 10M

Required Credit = 40M
```

Delivery 1:

```text
Delivered Value = 20M
Available Prepayment = 10M

Apply Prepayment = 10M
New Debt Entry = 10M

Credit Reservation consumed = 10M
Remaining Credit Reservation = 30M
```

Delivery 2:

```text
Delivered Value = 30M
Available Prepayment = 0

New Debt Entry = 30M

Credit Reservation consumed = 30M
Reservation = CONSUMED
```

Final outstanding:

```text
40M
```

---

## D. Additional payment before delivery

Example:

```text
Order = 50M
Initially prepaid = 0
Credit Reservation = 50M
```

Before delivery Farmer pays:

```text
20M
```

After Payment is confirmed:

```text
Order Prepayment = 20M
Unused Credit Reservation reduced by 20M
Remaining Credit Reservation = 30M
```

This prevents the system from reserving more customer credit than necessary.

---

## E. Debt repayment

```text
Farmer Payment = 30M
```

If Farmer does not select entries:

```text
sort open Debt Entries by due_date ascending
```

Example:

```text
Debt A = 10M
Debt B = 25M
```

Allocation:

```text
10M → Debt A
20M → Debt B
```

Effects:

```text
Debt A → PAID
Debt B outstanding → 5M
Debt Account -30M
```

Each allocation creates its own Debt Transaction.

---

# XVII. DELIVERY + INVENTORY ATOMIC POSTING

For a successful/partially successful Delivery Attempt:

```text
Start DB transaction

→ Validate Delivery Attempt
→ Validate Attempt Item quantities
→ Lock selected Inventory Lot Balances
→ Confirm no expired/blocked/quarantined Lot
→ Calculate current Weighted Average Cost
→ Create SALE Stock Movement
→ Create Stock Movement Items per Lot
→ decrease quantity_on_hand
→ decrease quantity_reserved
→ update Inventory Reservation Items consumed quantities
→ update Delivery Lot Allocation delivered quantities
→ update Delivery Item delivered quantities
→ update Order Item fulfilled quantities
→ apply available Order prepayment
→ consume Credit Reservation for unpaid portion
→ create Debt Entry if unpaid amount > 0
→ create CREDIT_SALE Debt Transaction
→ update Debt Account
→ update Order / Delivery statuses
→ increment concurrency versions

Commit
```

If any required step fails:

```text
ROLLBACK
```

This prevents situations such as:

```text
stock decreased but debt not created
debt created but delivery failed
reservation consumed but stock not decreased
```

---

# XVIII. PICKUP AT STORE

Pickup does not require a Delivery record.

When staff confirms physical handover:

```text
Order fulfillment_type = PICKUP
→ select/confirm actual Lots
→ SALE Stock Movement
→ consume Inventory Reservation
→ update Order Items
→ apply Order Prepayment
→ consume Credit Reservation
→ create Debt Entry if unpaid
→ update Order status
```

The same inventory and financial posting principles used by Delivery must be reused by Pickup.

---

# XIX. CREDIT EXPOSURE RULE

For an ACTIVE Farmer Credit Profile:

```text
Outstanding Receivable
=
debt_accounts.current_balance
```

Remaining Reserved Credit:

```text
SUM(
    amount_reserved
    -
    amount_consumed
    -
    amount_released
)
for active Credit Reservations
```

Available Credit:

```text
Credit Limit
-
Outstanding Receivable
-
Remaining Reserved Credit
```

A new confirmed Credit Order must satisfy:

```text
Required Credit <= Available Credit
```

Check and reservation must occur inside one transaction to prevent concurrent Orders from overcommitting the same Credit Limit.

---

# XX. NEW TABLE DISCOVERED DURING DETAILED DESIGN

The original baseline after removing `promotions` contained:

```text
66 tables
```

Detailed analysis of the already-confirmed partial-delivery rule identified one missing normalized entity:

```text
delivery_attempt_items
```

Reason:

```text
Delivery 1:N Attempts
Attempt may partially deliver specific Lot quantities
```

Without this table, item/lot quantities delivered by each attempt cannot be reconstructed reliably.

Therefore the current detailed-design baseline becomes:

```text
67 tables
```

This is **not** the old `promotions` table returning.

It is a new Delivery audit table required by the confirmed business rules.

---

# XXI. SALES RETURN & REFUND

> Return/Refund is part of the official database scope and is designed fully now, even though API/UI implementation can be deferred to a later development phase.

## 52. `sales_returns`


Represents a post-fulfillment return case.

2026-12-01 approved collection extension: `collection_method` varchar(30) NOT NULL DEFAULT
`STORE_DROP_OFF`, constrained to `STORE_DROP_OFF` / `STAFF_PICKUP`. Append nullable pickup snapshot
columns: `pickup_recipient_name` varchar(150), `pickup_recipient_phone` varchar(20),
`pickup_address_line` varchar(500), `pickup_province`, `pickup_ward`, `pickup_district` varchar(150),
`pickup_latitude`, `pickup_longitude` numeric(10,7). `STAFF_PICKUP` requires nonblank recipient name,
phone, address line and province; `STORE_DROP_OFF` has no pickup snapshot or assignment.
Append nullable `pickup_assigned_store_member_id` uuid FK store_members, `pickup_assigned_by` uuid
FK users (both NoAction), and `pickup_assigned_at` timestamptz; all three are null or populated together.
Only APPROVED staff pickups may be assigned/reassigned, to active DELIVERY_STAFF in the same store.
The snapshot is immutable after creation; saved address ownership is checked before copying. Existing
returns/clients default to drop-off. Assignment is separate from store receipt and does not move stock
or money. Refer to FLOW_4 §6 collection extension for the API and permission contract.

2026-12-01 pickup attempts extension (§35.28): every time a staff member is sent is one row of
`sales_return_pickups`; the three `pickup_assigned_*` columns name the staff member of the open
(ASSIGNED or PICKED_UP) attempt and are cleared when that attempt fails or is cancelled. A `STAFF_PICKUP`
return is received only after its open attempt is PICKED_UP. Staff may switch the collection method while
REQUESTED or APPROVED, never once the goods are picked up; switching to `STORE_DROP_OFF` cancels the open
attempt and clears the snapshot and assignment.

A customer refusing goods during delivery **before successful fulfillment** is handled by `delivery_incidents`, not Sales Return.

```text
sales_returns
-------------
id                          uuid PK
store_id                    uuid NOT NULL FK stores.id

return_number               varchar(50) NOT NULL

order_id                    uuid NOT NULL FK orders.id
farmer_profile_id           uuid NULL FK farmer_profiles.id

status                      varchar(30) NOT NULL

requested_at                timestamptz NOT NULL
requested_by                uuid NOT NULL FK users.id

reason_summary              varchar(1000) NULL

approved_at                 timestamptz NULL
approved_by                 uuid NULL FK users.id

received_at                 timestamptz NULL
received_by                 uuid NULL FK users.id

inspected_at                timestamptz NULL
inspected_by                uuid NULL FK users.id

completed_at                timestamptz NULL

cancelled_at                timestamptz NULL
cancelled_by                uuid NULL FK users.id
cancel_reason               varchar(1000) NULL

total_return_amount         numeric(18,2) NOT NULL DEFAULT 0
total_refund_amount         numeric(18,2) NOT NULL DEFAULT 0
total_debt_adjustment       numeric(18,2) NOT NULL DEFAULT 0

note                        varchar(1000) NULL

created_at                  timestamptz NOT NULL
updated_at                  timestamptz NOT NULL
deleted_at                  timestamptz NULL
deleted_by                  uuid NULL FK users.id
```

Statuses:

```text
REQUESTED
APPROVED
REJECTED
RECEIVED
INSPECTED
PARTIALLY_RESOLVED
COMPLETED
CANCELLED
```

Constraints:

```text
UNIQUE(store_id, return_number)

total_return_amount >= 0
total_refund_amount >= 0
total_debt_adjustment >= 0
```

Rules:

```text
Return only references quantities already successfully fulfilled.

returned quantity
<=
fulfilled quantity
-
quantity already successfully returned
```

Registered Farmer:

```text
farmer_profile_id = original Order Farmer
```

Walk-in counter sale:

```text
farmer_profile_id may be NULL
```

Original Order is never rewritten by the return process.

Recommended indexes:

```text
(order_id, requested_at DESC)
(status, requested_at DESC)
(farmer_profile_id, requested_at DESC)
```

## 53. `sales_return_items`

Stores each returned quantity and traces it back to the exact sold lot where possible.

```text
sales_return_items
------------------
id                              uuid PK
sales_return_id                 uuid NOT NULL FK sales_returns.id

order_item_id                   uuid NOT NULL FK order_items.id
delivery_item_id                uuid NULL FK delivery_items.id
delivery_item_lot_allocation_id uuid NULL FK delivery_item_lot_allocations.id
original_stock_movement_item_id uuid NULL FK stock_movement_items.id

inventory_lot_id                uuid NOT NULL FK inventory_lots.id

returned_base_quantity          bigint NOT NULL

selling_unit_price_snapshot     numeric(18,2) NOT NULL
conversion_to_base_snapshot     bigint NOT NULL

return_value                    numeric(18,2) NOT NULL

original_cogs_unit_cost         numeric(20,6) NULL
return_inventory_cost_value     numeric(20,6) NULL

reason_code                     varchar(50) NOT NULL
condition_status                varchar(30) NOT NULL
inventory_disposition           varchar(30) NOT NULL

inspection_note                 varchar(1000) NULL

return_stock_movement_id        uuid NULL FK stock_movements.id
debt_adjustment_transaction_id  uuid NULL FK debt_transactions.id

created_at                      timestamptz NOT NULL
updated_at                      timestamptz NOT NULL
deleted_at                      timestamptz NULL
deleted_by                      uuid NULL FK users.id
```

Suggested `reason_code` values:

```text
WRONG_PRODUCT
DAMAGED_PRODUCT
QUALITY_ISSUE
EXPIRED_PRODUCT
DELIVERY_DAMAGE
CUSTOMER_REJECTION
OTHER
```

`condition_status`:

```text
PENDING_INSPECTION
RESELLABLE
STORE_FAULT
DAMAGED
EXPIRED
UNUSABLE
```

`inventory_disposition`:

```text
NONE
RESTOCK
WRITE_OFF
```

Constraints:

```text
returned_base_quantity > 0

conversion_to_base_snapshot > 0

selling_unit_price_snapshot >= 0
return_value >= 0

original_cogs_unit_cost >= 0 when not NULL
return_inventory_cost_value >= 0 when not NULL
```

### Quantity traceability

Preferred source:

```text
delivery_item_lot_allocation_id
```

because it identifies the exact Lot delivered.

For Store Pickup, where no Delivery exists:

```text
original_stock_movement_item_id
```

identifies the exact sold Lot.

`inventory_lot_id` is still snapshotted directly for simple reporting and validation.

### Financial value

The return value is based on the original actual selling price, not the current Price List.

For an Order Item:

```text
base selling price per base unit
=
order_items.unit_price
/
order_items.conversion_to_base_snapshot
```

Then:

```text
return_value
=
returned_base_quantity
×
base selling price per base unit
```

Any rounding policy must be deterministic and implemented consistently in Backend.

### Inventory return

If:

```text
condition_status = RESELLABLE
inventory_disposition = RESTOCK
```

then create:

```text
RETURN_IN Stock Movement
```

and restore quantity to the original logical Inventory Lot.

Cost basis:

```text
Prefer original COGS unit cost
from original_stock_movement_item_id
```

This prevents a return from distorting historical inventory valuation.

If goods are:

```text
DAMAGED
EXPIRED
UNUSABLE
```

then:

```text
inventory_disposition = WRITE_OFF
```

and the goods do not re-enter available inventory.

If inspection has not completed:

```text
inventory_disposition = NONE
```

No inventory change occurs yet.

---

## 54. `refunds`

Stores money returned to a customer after an approved return or other approved financial correction.

```text
refunds
-------
id                          uuid PK
store_id                    uuid NOT NULL FK stores.id

refund_number               varchar(50) NOT NULL

sales_return_id             uuid NULL FK sales_returns.id   (§35.18)
order_id                    uuid NULL FK orders.id          (§35.18)
original_payment_id         uuid NULL FK payments.id

refund_method               varchar(30) NOT NULL
amount                      numeric(18,2) NOT NULL
currency                    char(3) NOT NULL DEFAULT 'VND'

status                      varchar(30) NOT NULL

external_reference          varchar(200) NULL
proof_file_url              varchar(1000) NULL

requested_at                timestamptz NOT NULL
requested_by                uuid NOT NULL FK users.id

completed_at                timestamptz NULL
completed_by                uuid NULL FK users.id

cancelled_at                timestamptz NULL
cancelled_by                uuid NULL FK users.id
cancel_reason               varchar(1000) NULL

note                        varchar(1000) NULL

created_at                  timestamptz NOT NULL
updated_at                  timestamptz NOT NULL
deleted_at                  timestamptz NULL
deleted_by                  uuid NULL FK users.id
```

`refund_method`:

```text
CASH
BANK_TRANSFER
OTHER_EXTERNAL
```

Statuses:

```text
PENDING
COMPLETED
FAILED
CANCELLED
```

Constraints:

```text
UNIQUE(store_id, refund_number)

amount > 0
```

Current scope rule:

```text
AgriSage does NOT automatically execute payOS refunds.
```

Staff performs the real refund externally and records the result.

`original_payment_id` is optional because:

```text
one Return may involve several original Payments
or
the refund may be handled independently outside payOS.
```

### Paid vs credit portion

For each approved return amount:

```text
1. Reduce outstanding receivable first when the returned value is still unpaid.
2. Create actual Refund only for the portion that had already been paid.
```

Debt reduction is recorded through:

```text
debt_transactions
transaction_type = RETURN
```

Cash/bank repayment is recorded through:

```text
refunds
```

This prevents double compensation.

---

# XXII. RETURN / REFUND POSTING FLOW

Example:

```text
Original sale:
Delivered value = 20M
Prepayment applied = 10M
Debt created = 10M
```

Customer later returns goods worth:

```text
8M
```

If outstanding Debt is still 10M:

```text
Debt reduction = 8M
Cash refund = 0
```

Result:

```text
Outstanding Debt = 2M
```

If return value is:

```text
15M
```

then:

```text
Debt reduction = 10M
Refund = 5M
```

Inventory side:

```text
Returned goods
→ inspect

RESELLABLE
→ RETURN_IN
→ restore original Lot quantity using original COGS

DAMAGED / EXPIRED / UNUSABLE
→ no available-stock increase
```

All inventory and financial actions are executed transactionally.

---

# XXIII. AI DIAGNOSIS

> Official production AI scope: **Rice Disease Diagnosis**.
>
> Supported classes:
>
> ```text
> Leaf Blast
> Bacterial Leaf Blight
> Brown Spot
> Sheath Blight
> Healthy
> ```
>
> Cucumber/Anthracnose research is not the production AI scope of this system.

## 55. `diseases`

Stores Rice disease/health classes and knowledge content.

```text
diseases
--------
id                  uuid PK

code                varchar(50) NOT NULL
name                varchar(200) NOT NULL
scientific_name     varchar(255) NULL

crop_type           varchar(50) NOT NULL DEFAULT 'RICE'

description         text NULL
symptoms            text NULL
causes              text NULL
prevention          text NULL

is_healthy_class    boolean NOT NULL DEFAULT false
is_active           boolean NOT NULL DEFAULT true

created_at          timestamptz NOT NULL
updated_at          timestamptz NOT NULL
deleted_at          timestamptz NULL
deleted_by          uuid NULL FK users.id
```

Initial records:

```text
LEAF_BLAST
BACTERIAL_LEAF_BLIGHT
BROWN_SPOT
SHEATH_BLIGHT
HEALTHY
```

Constraint:

```text
UNIQUE(code)
```

Exactly one supported Healthy class should have:

```text
is_healthy_class = true
```

for the Rice production model.


**Since 2026-11-02 (advisory, `api-flows/ADVISORY.md`):** `diseases` is the catalog of *problems* the store advises
on, not only the AI classes. Two columns are added by the advisory migration:

```text
problem_type     varchar(30)   NOT NULL DEFAULT 'DISEASE'   -- DISEASE | PEST | WEED | NUTRITION | GROWTH
search_keywords  varchar(1000) NULL                          -- folk names, symptoms; searched without accents
```

The five seeded rows keep their code and healthy flag and are never deactivated; the AI resolves a class by `code`.

---

## 56. `disease_treatments`

Stores treatment guidance and suitable Active Ingredients for a verified disease.

```text
disease_treatments
------------------
id                      uuid PK
disease_id              uuid NOT NULL FK diseases.id
active_ingredient_id    uuid NULL FK active_ingredients.id

treatment_type          varchar(30) NOT NULL

title                   varchar(255) NOT NULL
instructions            text NOT NULL
precautions             text NULL

priority                integer NOT NULL DEFAULT 0

is_active               boolean NOT NULL DEFAULT true

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

`treatment_type`:

```text
CULTURAL
CHEMICAL
PREVENTIVE
OTHER
```

A treatment may have no Active Ingredient, for example:

```text
cultural / preventive guidance
```

Chemical treatment may reference an Active Ingredient.

---

## 57. `ai_models`

Stores AI model versions and deployment metadata.

```text
ai_models
---------
id                      uuid PK

name                    varchar(150) NOT NULL
version                 varchar(50) NOT NULL

architecture            varchar(100) NULL
framework               varchar(50) NOT NULL

model_storage_url       varchar(1000) NOT NULL

input_width             integer NULL
input_height            integer NULL

class_labels            jsonb NOT NULL
metrics                 jsonb NULL

status                  varchar(30) NOT NULL

deployed_at             timestamptz NULL
retired_at              timestamptz NULL

created_by              uuid NOT NULL FK users.id

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Statuses:

```text
DRAFT
ACTIVE
RETIRED
```

Constraint:

```text
UNIQUE(name, version)
```

For the current production deployment:

```text
class_labels
```

must contain the five approved Rice classes.

Only explicitly activated models are used for production inference.

---

## 58. `ai_policy_configs`


Stores the interpretation/rejection policy for a specific Model version.

```text
ai_policy_configs
-----------------
id                          uuid PK
ai_model_id                 uuid NOT NULL FK ai_models.id

version                     varchar(50) NOT NULL

minimum_confidence          numeric(5,4) NOT NULL
minimum_margin              numeric(5,4) NULL
top_k                       integer NOT NULL DEFAULT 3

requires_human_review       boolean NOT NULL DEFAULT true

parameters                  jsonb NULL

status                      varchar(20) NOT NULL

effective_from              timestamptz NOT NULL
effective_to                timestamptz NULL

created_by                  uuid NOT NULL FK users.id

created_at                  timestamptz NOT NULL
updated_at                  timestamptz NOT NULL
deleted_at                  timestamptz NULL
deleted_by                  uuid NULL FK users.id
```

Statuses:

```text
DRAFT
ACTIVE
INACTIVE
```

Constraints:

```text
minimum_confidence BETWEEN 0 AND 1
minimum_margin BETWEEN 0 AND 1 when not NULL
top_k > 0
effective_to > effective_from when effective_to IS NOT NULL

UNIQUE(ai_model_id, version)
```

Temporal rule:

```text
A Model cannot have overlapping ACTIVE policy-effective periods.
```

This is enforced transactionally in the application and may additionally use a PostgreSQL exclusion constraint.

Every Inference references the exact Model and Policy version used, preserving reproducibility.

Recommended indexes:

```text
(ai_model_id, status, effective_from DESC)
```

## 59. `diagnosis_cases`

Stores each Farmer diagnosis case.

```text
diagnosis_cases
---------------
id                      uuid PK
farmer_profile_id       uuid NOT NULL FK farmer_profiles.id

case_number             varchar(50) NOT NULL

crop_type               varchar(50) NOT NULL DEFAULT 'RICE'

status                  varchar(30) NOT NULL

final_disease_id        uuid NULL FK diseases.id

farmer_note             varchar(1000) NULL
review_summary          varchar(1000) NULL

submitted_at            timestamptz NOT NULL
completed_at            timestamptz NULL

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Statuses:

```text
SUBMITTED
PROCESSING
AI_COMPLETED
UNDER_REVIEW
VERIFIED
INCONCLUSIVE
FAILED
CANCELLED
```

Constraint:

```text
UNIQUE(case_number)
```

Rules:

```text
VERIFIED
→ final_disease_id NOT NULL

INCONCLUSIVE
→ final_disease_id NULL
→ no final product/treatment recommendation
```

For Healthy:

```text
final_disease_id references HEALTHY class
```

---

## 60. `diagnosis_images`


Stores diagnosis image metadata and Object Storage references.

```text
diagnosis_images
----------------
id                      uuid PK
diagnosis_case_id       uuid NOT NULL FK diagnosis_cases.id

storage_key             varchar(1000) NOT NULL
image_url               varchar(1500) NOT NULL

file_name               varchar(255) NULL
mime_type               varchar(100) NULL
file_size_bytes         bigint NULL

width                   integer NULL
height                  integer NULL

is_primary              boolean NOT NULL DEFAULT false

uploaded_at             timestamptz NOT NULL

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Rules:

```text
At least one active image is required before AI inference.
At most one active primary image per Diagnosis Case.
```

Recommended partial unique index:

```sql
CREATE UNIQUE INDEX ux_diagnosis_images_primary
ON diagnosis_images(diagnosis_case_id)
WHERE is_primary = TRUE
  AND deleted_at IS NULL;
```

Recommended index:

```text
(diagnosis_case_id, uploaded_at)
```

Object Storage contains image bytes; database stores reference and metadata only.

## 61. `ai_inferences`

Stores immutable AI inference results.

```text
ai_inferences
-------------
id                      uuid PK
diagnosis_case_id       uuid NOT NULL FK diagnosis_cases.id
diagnosis_image_id      uuid NOT NULL FK diagnosis_images.id

ai_model_id             uuid NOT NULL FK ai_models.id
ai_policy_config_id     uuid NOT NULL FK ai_policy_configs.id

predicted_disease_id    uuid NULL FK diseases.id
predicted_class_label   varchar(100) NOT NULL

confidence              numeric(7,6) NOT NULL

top_predictions         jsonb NULL
raw_output              jsonb NULL

passed_policy           boolean NOT NULL

inference_duration_ms   integer NULL

status                  varchar(20) NOT NULL

inferred_at             timestamptz NOT NULL

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Statuses:

```text
SUCCESS
FAILED
```

Constraints:

```text
confidence BETWEEN 0 AND 1

inference_duration_ms >= 0 when not NULL
```

Rule:

```text
AI Inference is evidence.
It is not the final verified diagnosis by itself.
Since 2026-10-21 the latest SUCCESS inference is the result the Farmer reads
(CONFIDENT / UNCERTAIN); there is no verification step.
```

Model/policy records preserve reproducibility.

---

## 62. `agent_reviews`


Stores authorized Human Review at the **Diagnosis Case** level.

> Not written since 2026-10-21 (no Human Review); kept for the cases reviewed before.

A Case may contain multiple images and multiple AI Inferences, so the review is not required to bind to only one Inference.

```text
agent_reviews
-------------
id                          uuid PK
diagnosis_case_id           uuid NOT NULL FK diagnosis_cases.id

primary_ai_inference_id     uuid NULL FK ai_inferences.id

reviewer_member_id          uuid NOT NULL FK store_members.id

decision                    varchar(30) NOT NULL

ai_disease_id_snapshot      uuid NULL FK diseases.id
final_disease_id            uuid NULL FK diseases.id

comment                     varchar(2000) NULL

is_current                  boolean NOT NULL DEFAULT true

reviewed_at                 timestamptz NOT NULL

superseded_at               timestamptz NULL
superseded_by_review_id     uuid NULL FK agent_reviews.id

created_at                  timestamptz NOT NULL
updated_at                  timestamptz NOT NULL
deleted_at                  timestamptz NULL
deleted_by                  uuid NULL FK users.id
```

Decisions:

```text
CONFIRMED
CORRECTED
INCONCLUSIVE
```

Rules:

```text
CONFIRMED
→ final_disease_id required
→ normally equals reviewed AI disease

CORRECTED
→ final_disease_id required
→ may differ from AI prediction

INCONCLUSIVE
→ final_disease_id NULL
```

`primary_ai_inference_id` is optional and identifies the main inference used by the reviewer when useful.

All Case Inferences remain available as supporting evidence.

Only Store Owner / Sales Staff with:

```text
can_review_ai = true
```

may create a review.

Recommended partial unique index:

```sql
CREATE UNIQUE INDEX ux_agent_reviews_current
ON agent_reviews(diagnosis_case_id)
WHERE is_current = TRUE
  AND deleted_at IS NULL;
```

If a review is corrected:

```text
old review → is_current = false
new review inserted
```

Do not overwrite review history.

Recommended indexes:

```text
(diagnosis_case_id, reviewed_at DESC)
(reviewer_member_id, reviewed_at DESC)
(primary_ai_inference_id)
```

## 63. `recommendation_items`

Stores final treatment/product recommendations attached to the current verified Human Review.

> Not written since 2026-10-21: suggestions for a CONFIDENT AI result are computed at read time from the flow below
> (without the reviewer step) and their store product ids are recorded in a `DIAGNOSIS_AI_RESULT` audit entry. Kept
> for the cases reviewed before.

```text
recommendation_items
--------------------
id                      uuid PK
diagnosis_case_id       uuid NOT NULL FK diagnosis_cases.id
agent_review_id         uuid NOT NULL FK agent_reviews.id

recommendation_type     varchar(20) NOT NULL

disease_treatment_id    uuid NULL FK disease_treatments.id
store_product_id        uuid NULL FK store_products.id

rank_order              integer NOT NULL DEFAULT 0

reason                  varchar(1000) NULL

approved_by             uuid NOT NULL FK users.id
approved_at             timestamptz NOT NULL

is_active               boolean NOT NULL DEFAULT true

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

`recommendation_type`:

```text
TREATMENT
PRODUCT
```

Target rule:

```text
TREATMENT
→ disease_treatment_id NOT NULL
→ store_product_id NULL

PRODUCT
→ store_product_id NOT NULL
```

Recommendation flow:

```text
Verified Disease
→ Disease Treatments
→ Suitable Active Ingredients
→ Products containing those Active Ingredients
→ Store Products active/sellable
→ Prefer products with available stock
→ Reviewer approves final recommendation (before 2026-10-21 only)
```

Rules:

```text
No recommendation for INCONCLUSIVE cases.

Healthy class normally receives preventive/care guidance only,
not disease-treatment product recommendations.
```

## 63a. `ai_provider_settings` (added 2026-11-20; contract: `api-flows/AI_DIAGNOSIS.md` §15)

How the backend reaches a general vision model (Claude or Gemini) for photo diagnosis. One row per provider, written only by the
administrator. The API key is stored **encrypted** (AES-256-GCM, format `v1:` + base64(nonce | ciphertext | tag)) with a
master key from configuration (`SecretEncryption:Key`), which is never stored in the database; only its last four
characters are kept in clear. Migration `20261120145730_AiProviderSettings`.

```text
ai_provider_settings
--------------------
id                      uuid PK DEFAULT gen_random_uuid()
provider                varchar(30) NOT NULL             CHECK provider IN ('ANTHROPIC', 'GOOGLE')
model_id                varchar(100) NOT NULL            e.g. claude-opus-5-5, gemini-3.6-flash
encrypted_api_key       text NULL                        ciphertext only; NULL = no key yet
api_key_hint            varchar(4) NULL                  last characters of the key
is_enabled              boolean NOT NULL DEFAULT false   CHECK is_enabled = false OR encrypted_api_key IS NOT NULL
timeout_seconds         integer NOT NULL DEFAULT 60      CHECK timeout_seconds BETWEEN 10 AND 300
version                 bigint NOT NULL DEFAULT 0        optimistic concurrency (the first save stores the defaults, then changes them)
created_at, updated_at, deleted_at, deleted_by (FK users)

UNIQUE (provider) WHERE deleted_at IS NULL   -- ux_ai_provider_settings_provider
```

Rules:

```text
Only the administrator reads or writes it (AI_PROVIDER.READ / AI_PROVIDER.MANAGE, not delegable).
No API response and no audit entry contains the key.
Clearing the key turns the provider off.
An ai_models row of framework ANTHROPIC (Claude) or GOOGLE (Gemini) is answered through the row of that provider; its
version is that row's model id.
```

---

# XXIV. CONTENT & SYSTEM

## 64. `articles`

Stores agricultural knowledge articles.

```text
articles
--------
id                      uuid PK

title                   varchar(255) NOT NULL
slug                    varchar(255) NOT NULL

summary                 varchar(1000) NULL
content                  text NOT NULL

thumbnail_url           varchar(1000) NULL

status                  varchar(20) NOT NULL

author_id               uuid NOT NULL FK users.id

published_at            timestamptz NULL

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Statuses:

```text
DRAFT
PUBLISHED
ARCHIVED
```

Constraint:

```text
UNIQUE(slug) for active records
```

Rule:

```text
PUBLISHED
→ published_at NOT NULL
```

---

## 65. `contact_requests`

Stores customer support/contact submissions.

```text
contact_requests
----------------
id                      uuid PK

request_number          varchar(50) NOT NULL

user_id                 uuid NULL FK users.id

contact_name            varchar(150) NOT NULL
contact_phone           varchar(20) NULL
contact_email           varchar(255) NULL

subject                 varchar(255) NOT NULL
message                 text NOT NULL

status                  varchar(20) NOT NULL

assigned_to             uuid NULL FK users.id

resolved_at             timestamptz NULL
resolution_note         varchar(2000) NULL

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Statuses:

```text
OPEN
IN_PROGRESS
RESOLVED
CLOSED
```

Constraint:

```text
UNIQUE(request_number)
```

`user_id` may be NULL if the contact form is allowed before login.

---

## 66. `notifications`

Stores in-app notifications.

```text
notifications
-------------
id                      uuid PK
user_id                 uuid NOT NULL FK users.id

notification_type       varchar(50) NOT NULL

title                   varchar(255) NOT NULL
message                 varchar(2000) NOT NULL

data                    jsonb NULL

status                  varchar(20) NOT NULL DEFAULT 'UNREAD'

read_at                 timestamptz NULL

created_at              timestamptz NOT NULL
updated_at              timestamptz NOT NULL
deleted_at              timestamptz NULL
deleted_by              uuid NULL FK users.id
```

Statuses:

```text
UNREAD
READ
ARCHIVED
```

Example notification types:

```text
ORDER_STATUS_CHANGED
PAYMENT_CONFIRMED
DELIVERY_ASSIGNED
DELIVERY_COMPLETED
DEBT_DUE_SOON
DEBT_OVERDUE
CREDIT_LIMIT_CHANGED
LOW_STOCK
EXPIRY_WARNING
AI_REVIEW_COMPLETED
SYSTEM
```

`data` can store navigation metadata such as:

```json
{
  "entityType": "ORDER",
  "entityId": "..."
}
```

No financial/business truth is stored only inside Notification JSON.

---

## 67. `audit_logs`

Append-only system audit trail.

```text
audit_logs
----------
id                      uuid PK

store_id                uuid NULL FK stores.id
actor_user_id           uuid NULL FK users.id

action                  varchar(100) NOT NULL

entity_type             varchar(100) NOT NULL
entity_id               uuid NULL

old_values              jsonb NULL
new_values              jsonb NULL

reason                  varchar(1000) NULL

ip_address              varchar(64) NULL
user_agent              varchar(1000) NULL

correlation_id          varchar(100) NULL

occurred_at             timestamptz NOT NULL
```

Examples of audited actions:

```text
PRICE_OVERRIDE
PRICE_LIST_CHANGED

CREDIT_LIMIT_CHANGED
CREDIT_PROFILE_SUSPENDED

GOODS_RECEIPT_CONFIRMED
INVENTORY_ADJUSTED
STOCKTAKE_COMPLETED

CASH_PAYMENT_CONFIRMED
PAYMENT_REVERSED

DELIVERY_COMPLETED
DELIVERY_INCIDENT_RESOLVED

DEBT_ADJUSTED
DEBT_CANCELLED

RETURN_APPROVED
REFUND_COMPLETED

AI_REVIEW_CONFIRMED
AI_REVIEW_CORRECTED

USER_SUSPENDED
```

Rules:

```text
Audit Logs are append-only.

No DELETE API is provided for Audit Logs.

No ordinary UPDATE API is provided for Audit Logs.
```

`actor_user_id` may be NULL for system-generated operations such as:

```text
payOS webhook
scheduled expiry processing
system automation
```

`correlation_id` links multiple audit records created by one business transaction/request.

---

# XXIV-A. ADVISORY (added 2026-11-02; contract: `api-flows/ADVISORY.md`)

Three tables, one migration. All are soft-deletable like the other business tables; business foreign keys are
`Restrict`. Nothing here moves stock or debt.

## disease_products

Reviewed link between a problem and a product.

```text
disease_products
----------------
id                    uuid PK
disease_id            uuid NOT NULL FK diseases.id
product_id            uuid NOT NULL FK products.id
recommendation_group  varchar(20)  NOT NULL        PROTECTION | NUTRITION
registration_source   varchar(200) NULL            required for PROTECTION (document and page)
reason                varchar(300) NULL            required for NUTRITION
dose_text             varchar(500) NOT NULL
dose_source           varchar(200) NULL
dose_per_ha_base      numeric(12,3) NULL           base units of the product per hectare, > 0
applications          smallint     NOT NULL DEFAULT 1   1..10
pre_harvest_days      integer      NULL            >= 0
growth_stages         varchar(100) NULL            SEEDLING,TILLERING,BOOTING,HEADING,RIPENING (comma separated)
priority              integer      NOT NULL DEFAULT 0
status                varchar(20)  NOT NULL DEFAULT 'DRAFT'   DRAFT | APPROVED | INACTIVE
approved_by           uuid NULL FK users.id
approved_at           timestamptz NULL
created_at, updated_at, deleted_at, deleted_by
```

Constraints: `UNIQUE (disease_id, product_id) WHERE deleted_at IS NULL`; check `status <> 'APPROVED' OR (approved_by IS NOT
NULL AND approved_at IS NOT NULL)`; checks for the group-dependent fields above. Index `(disease_id, status)`.

## advisory_sessions

One recommendation given to a Farmer (log for tracing and statistics).

```text
advisory_sessions
-----------------
id                 uuid PK
store_id           uuid NOT NULL FK stores.id
farmer_profile_id  uuid NOT NULL FK farmer_profiles.id
disease_id         uuid NOT NULL FK diseases.id
source             varchar(20) NOT NULL            TEXT | DIAGNOSIS_CASE
diagnosis_case_id  uuid NULL FK diagnosis_cases.id
query_text         varchar(200) NULL
area_sqm           numeric(12,1) NULL              > 0
growth_stage       varchar(20) NULL
created_at, updated_at, deleted_at, deleted_by
```

Indexes: `(store_id, created_at DESC)`, `(farmer_profile_id, disease_id, created_at DESC)`.

## advisory_session_items

```text
advisory_session_items
----------------------
id                      uuid PK
advisory_session_id     uuid NOT NULL FK advisory_sessions.id
store_product_id        uuid NOT NULL FK store_products.id
disease_product_id      uuid NOT NULL FK disease_products.id
rank_order              integer NOT NULL
suggested_base_quantity bigint NULL
estimated_amount        numeric(14,2) NULL
created_at, updated_at, deleted_at, deleted_by
```

---

# XXV. FINAL TABLE LIST

## Authentication & Store

```text
1. roles
2. users
3. farmer_profiles
4. user_addresses
5. stores
6. store_members
```

## Customer Management

```text
7. customer_groups
8. customer_group_assignments
```

## Catalog & Product Packaging

```text
9. categories
10. brands
11. products
12. units
13. product_packagings
14. active_ingredients
15. product_active_ingredients
16. store_products
17. product_reviews
```

## Pricing

```text
18. price_lists
19. price_list_items
20. customer_group_price_lists
```

## Supplier & Stock Receiving

```text
21. suppliers
22. goods_receipts
23. goods_receipt_items
```

## Inventory

```text
24. inventory_lots
25. inventory_lot_balances
26. stock_movements
27. stock_movement_items
28. stocktakes
29. stocktake_items
30. inventory_reservations
31. inventory_reservation_items
```

## Sales & Payment

```text
32. carts
33. cart_items
34. orders
35. order_items
36. payments
37. payment_allocations
```

## Delivery

```text
38. deliveries
39. delivery_items
40. delivery_item_lot_allocations
41. delivery_attempts
42. delivery_attempt_items
43. delivery_incidents
```

## Credit

```text
44. credit_tiers
45. farmer_credit_profiles
46. credit_limit_histories
47. credit_reservations
```

## Accounts Receivable / Debt

```text
48. debt_accounts
49. debt_entries
50. debt_entry_actions
51. debt_transactions
```

## Return / Refund

```text
52. sales_returns
53. sales_return_items
54. refunds
```

## AI Diagnosis

```text
55. diseases
56. disease_treatments
57. ai_models
58. ai_policy_configs
59. diagnosis_cases
60. diagnosis_images
61. ai_inferences
62. agent_reviews
63. recommendation_items
```

## Content & System

```text
64. articles
65. contact_requests
66. notifications
67. audit_logs
```

**Final current baseline: 67 tables.**

---

# XXVI. FINAL CORE BUSINESS FLOWS

## 1. Supplier Receiving

```text
Supplier
→ Goods + Supplier Invoice
→ Manual Entry / AgriSage Excel Template
→ Goods Receipt DRAFT
→ Preview / Validate
→ Confirm
→ Inventory Lot
→ STOCK_IN
→ Weighted Average Cost updated
```

## 2. Pricing

```text
Registered Farmer
→ Customer Group
→ Price List
→ Packaging Price

or

Walk-in
→ Walk-in Default Price List

→ optional Staff Price Override
→ Order Item price snapshot
```

## 3. Sales / Credit

```text
Order
→ Confirmed Upfront Payment
→ Required Credit calculation
→ Credit Limit check
→ Credit Reservation
→ Inventory Reservation
```

## 4. Delivery

```text
Order
→ Delivery Note
→ Lot Allocation
→ Delivery Attempt
→ Attempt Items
→ Success / Partial Success / Failure
```

## 5. Successful Fulfillment

```text
Delivered Goods
→ SALE Stock Movement
→ Inventory Reservation consumed
→ COGS snapshot
→ Prepayment applied
→ Credit Reservation consumed
→ Debt Entry for unpaid delivered amount
→ Debt Transaction
```

## 6. Debt Collection

```text
Cash / payOS Payment
→ Payment PAID
→ Payment Allocation
→ oldest Due Debt first by default
→ PAYMENT Debt Transaction
→ Debt Account decreases
```

## 7. Return / Refund

```text
Fulfilled Item
→ Sales Return
→ Exact sold Lot trace
→ Inspection

RESELLABLE
→ RETURN_IN using original COGS

DAMAGED / EXPIRED / UNUSABLE
→ no available-stock return

Financial resolution
→ reduce unpaid Debt first
→ refund already-paid remainder
```

## 8. AI Diagnosis

```text
Farmer Image
→ AI Inference
→ Model + Policy snapshot
→ Result shown to the Farmer (no Human Review since 2026-10-21)

CONFIDENT (passed_policy)
→ Predicted Disease
→ Treatments
→ Suitable Active Ingredient
→ Store Product suggestions (computed, at most 5)

UNCERTAIN (policy not passed)
→ Predicted Disease, non-chemical guidance only
→ no product
```

---

# XXVII. DATABASE IMPLEMENTATION ORDER

Even though all 67 tables are now designed, recommended migration/coding order is:

```text
Phase 1
Authentication
Store
Customer
Catalog
Packaging
Pricing

Phase 2
Supplier Receiving
Inventory
Lot / Expiry
Stocktake

Phase 3
Order
Payment
Credit
Inventory Reservation

Phase 4
Delivery
Accounts Receivable / Debt

Phase 5
AI Diagnosis
Content / Notifications

Phase 6
Return / Refund
Advanced Reporting
```

Database schema can still be created in the initial migration as a complete model if the team wants one full baseline.

Implementation phase order does not require removing later-phase tables from the database design.

---

# XXVIII. IMPORTANT DATABASE INVARIANTS

The Backend must preserve these rules:

```text
1. No hard delete through business APIs.

2. No physical stock change without a posted Stock Movement.

3. No sale below zero available inventory.

4. No Inventory Reservation above available Lot quantity.

5. No Credit Reservation above customer Available Credit.

6. Debt is created only for successfully fulfilled unpaid value.

7. Order confirmation alone never creates receivable debt.

8. Failed Delivery without transferred goods creates no SALE movement and no Debt.

9. Confirmed Payment only may reduce required credit or debt.

10. payOS webhook is authoritative for online payment confirmation.

11. Posted financial/inventory transactions are corrected by adjustment/reversal,
    not silent editing.

12. Packaging conversion and selling prices are snapshotted on transactions.

13. COGS is snapshotted using Weighted Average Cost of the actual issued Lot.

14. Expired / blocked / quarantined Lots cannot be sold.

15. A return cannot exceed previously fulfilled, not-yet-returned quantity.

16. Returned goods only re-enter available inventory after inspection confirms
    they are resellable.

17. Return compensation cannot both reduce the same unpaid debt and refund the
    same monetary portion.

18. One Farmer has only one active Customer Group per Store.

19. One Farmer has at most one active Credit Profile per Store.

20. Audit-sensitive operations must write Audit Logs.
```

---


# XXIX. MIGRATION-CANDIDATE RELATIONSHIP / FK POLICY

## 29.1 Global physical delete behavior

Because AgriSage uses Soft Delete at the business/API layer:

```text
Required business FK
→ ON DELETE RESTRICT / NO ACTION

Optional historical FK
→ normally ON DELETE NO ACTION
```

Do not configure physical cascading deletes across business history.

Examples that must never cascade physically:

```text
Product → Order Item
Supplier → Goods Receipt
Order → Delivery
Order → Debt Entry
Payment → Payment Allocation
Inventory Lot → Stock Movement Item
Diagnosis Case → Human Review
```

Self/history links such as:

```text
reversal_of_*
superseded_by_*
deleted_by
```

also use `NO ACTION / RESTRICT`.

---

## 29.2 Database-level constraint candidates

Implement directly in PostgreSQL / EF migrations where practical:

```text
quantity > 0
amount >= 0
rating BETWEEN 1 AND 5
confidence BETWEEN 0 AND 1

quantity_reserved <= quantity_on_hand

consumed + released <= reserved

fulfilled + cancelled <= ordered

delivered + released <= allocated

attempt delivered + failed = attempted

effective_to > effective_from

exactly one Payment Allocation target

exactly one Recommendation Item target

one active/default/current record through partial unique index
```

Cross-table semantic consistency remains in Application/Domain services.

---

## 29.3 Temporal uniqueness

The following temporal tables must not contain conflicting overlapping active periods:

```text
customer_group_assignments
price_lists
customer_group_price_lists
ai_policy_configs
```

Required rules:

```text
One Farmer has one Customer Group at a time.

One Customer Group has one applicable Price List at a time.

Only one Walk-in default Price List applies to a Store at a time.

A Model must not have overlapping active AI Policy periods.
```

Enforce using:

```text
transactional application validation
+
partial unique indexes where possible
+
PostgreSQL exclusion/range constraints where useful
```

---

# XXX. MIGRATION-CANDIDATE INDEX PLAN

> PostgreSQL does **not** automatically index FK columns.  
> Every operational FK used for joins/filtering should receive an explicit index unless already covered by a suitable unique/composite index.

## Authentication / Store

```text
users(role_id)
users(status)

store_members(user_id, status)
store_members(store_id, status)
```

## Customer

```text
customer_group_assignments(farmer_profile_id, effective_from DESC)
customer_group_assignments(customer_group_id, effective_from DESC)
```

Partial unique:

```text
one current Customer Group per Farmer
```

## Catalog / Product

```text
categories(parent_id)

products(category_id)
products(brand_id)
products(status)

store_products(store_id, is_active, is_sellable)
store_products(product_id)

product_packagings(product_id, status)
```

Recommended uniqueness:

```text
product_packagings(product_id, unit_id)
WHERE deleted_at IS NULL

one active is_base_unit per Product

barcode unique when non-null and active
```

## Pricing

```text
price_lists(store_id, status, effective_from DESC)

price_list_items(
    price_list_id,
    store_product_id,
    product_packaging_id
)

customer_group_price_lists(
    customer_group_id,
    effective_from DESC
)
```

Partial unique:

```text
one active Walk-in default Price List per Store
```

## Supplier / Receiving

```text
suppliers(store_id, name)

goods_receipts(store_id, received_at DESC)
goods_receipts(supplier_id, received_at DESC)
goods_receipts(status)

goods_receipt_items(goods_receipt_id)
goods_receipt_items(store_product_id)
goods_receipt_items(inventory_lot_id)
```

Recommended duplicate invoice protection:

```text
UNIQUE(supplier_id, supplier_invoice_number)
WHERE supplier_invoice_number IS NOT NULL
  AND deleted_at IS NULL
```

if Supplier invoice numbers are expected to be unique.

## Inventory

```text
inventory_lots(store_product_id, expiry_date)
inventory_lots(status, expiry_date)

inventory_reservation_items(inventory_lot_id)
inventory_reservation_items(order_item_id)

stock_movements(store_id, occurred_at DESC)
stock_movements(movement_type, occurred_at DESC)

stock_movement_items(stock_movement_id)
stock_movement_items(inventory_lot_id)

stocktake_items(stocktake_id)
stocktake_items(inventory_lot_id)
```

FEFO hot path:

```text
Store Product
→ eligible Lot status
→ expiry_date ascending
→ available balance
```

Test the query plan with realistic data volume before production.

## Sales / Orders

```text
orders(store_id, created_at DESC)
orders(farmer_profile_id, created_at DESC)
orders(status, created_at DESC)
orders(fulfillment_type, status)
orders(settlement_type, status)

order_items(order_id)
order_items(store_product_id)
```

## Payment

```text
payments(status, initiated_at DESC)
payments(payer_farmer_profile_id, initiated_at DESC)
payments(provider_order_code)

payment_allocations(payment_id)
payment_allocations(order_id)
payment_allocations(debt_entry_id)
```

## Delivery

```text
deliveries(order_id)
deliveries(assigned_to_member_id, status, scheduled_at)
deliveries(status, scheduled_at)

delivery_items(delivery_id)
delivery_items(order_item_id)

delivery_item_lot_allocations(delivery_item_id)
delivery_item_lot_allocations(inventory_lot_id)

delivery_attempts(delivery_id, attempt_number)

delivery_attempt_items(delivery_attempt_id)
delivery_attempt_items(delivery_item_lot_allocation_id)

delivery_incidents(delivery_id, status)
delivery_incidents(delivery_attempt_id)
```

## Credit / Accounts Receivable

```text
farmer_credit_profiles(store_id, farmer_profile_id)

credit_reservations(farmer_credit_profile_id, status)
credit_reservations(order_id)

debt_accounts(store_id, farmer_profile_id)

debt_entries(debt_account_id, status, due_date)
debt_entries(status, due_date)

debt_transactions(debt_account_id, occurred_at DESC)
debt_transactions(debt_entry_id, occurred_at DESC)
debt_transactions(payment_allocation_id)
```

Debt Aging hot path:

```text
(status, due_date)
```

## Return / Refund

```text
sales_returns(order_id, requested_at DESC)
sales_returns(status, requested_at DESC)

sales_return_items(sales_return_id)
sales_return_items(order_item_id)
sales_return_items(inventory_lot_id)

refunds(sales_return_id)
refunds(status, requested_at)
```

## AI

```text
diagnosis_cases(farmer_profile_id, submitted_at DESC)
diagnosis_cases(status, submitted_at)

diagnosis_images(diagnosis_case_id)

ai_inferences(diagnosis_case_id, inferred_at DESC)
ai_inferences(ai_model_id)

agent_reviews(diagnosis_case_id, reviewed_at DESC)

recommendation_items(diagnosis_case_id)
recommendation_items(store_product_id)
```

## Content / Notifications / Audit

```text
articles(status, published_at DESC)

contact_requests(status, created_at DESC)
contact_requests(assigned_to, status)

notifications(user_id, status, created_at DESC)

audit_logs(entity_type, entity_id, occurred_at DESC)
audit_logs(actor_user_id, occurred_at DESC)
audit_logs(correlation_id)
audit_logs(occurred_at DESC)
```

---

# XXXI. RULES ENFORCED IN APPLICATION / DOMAIN LAYER

These rules cross multiple tables and should not be implemented as fragile DB CHECK expressions:

```text
Product Packaging belongs to the Product behind Store Product.

Order Item Packaging belongs to Order Item Product.

Inventory Reservation Item Order Item belongs to Reservation Order.

Delivery Item Order Item belongs to Delivery Order.

Credit Reservation profile belongs to the same Farmer as the Order.

Product Review Farmer is the registered customer of the referenced Order.

Only FARMER users own Farmer Profiles.

Only Delivery Staff may be assigned delivery work.

No Human Review of AI since 2026-10-21 (`can_review_ai` has no effect).

FEFO selection.

Available Credit check + Credit Reservation is atomic.

Goods Receipt confirmation + Weighted Average Cost posting is atomic.

Delivery/Pickup success + Stock Out + Debt creation is atomic.

Return quantity never exceeds fulfilled-not-returned quantity.

Debt reduction + Refund never overcompensate a Return.
```

These must have integration tests.

---

# XXXII. V4 REVIEW CORRECTIONS APPLIED

The following review corrections are now incorporated into this Migration Candidate:

```text
✓ orders.settlement_type added
✓ orders.credit_term_days_snapshot added

✓ debt_transactions.payment_id replaced by payment_allocation_id

✓ stocktakes.adjustment_movement_id removed
✓ debt_entry_actions.related_debt_transaction_id removed

✓ Inventory Lot NULL-aware uniqueness defined
✓ no-lot Inventory bucket uniqueness defined

✓ order_items.base_price renamed suggested_unit_price

✓ delivery rejection removed from Sales Return semantics

✓ agent_reviews moved to Case-level review
  with optional primary_ai_inference_id

✓ one-active/current/default rules formalized as partial unique indexes

✓ temporal-overlap rules documented

✓ FK physical delete behavior standardized to RESTRICT / NO ACTION

✓ FK/hot-path index plan defined

✓ stock balance zero-cost invariant added

✓ Inventory Reservation Item unique Lot allocation added

✓ delivery_attempt_items unique Attempt/Lot Allocation added

✓ Debt Entry source FK optionality corrected for MANUAL_ADJUSTMENT

✓ one-primary Diagnosis Image rule added
```

---

# XXXIII. DESIGN STATUS

```text
Business Rules Freeze: COMPLETE
Table-level Design: COMPLETE
Field-level Design: COMPLETE (67/67 tables) – v4 reviewed
Core Relationships: COMPLETE – FK/constraint/index review applied
Inventory Costing Rule: CONFIRMED
Soft Delete Rule: CONFIRMED
Return/Refund Database Design: COMPLETE
Production AI Scope: RICE
Promotion Module: REMOVED
```

Next technical deliverables after reviewing this document:

```text
1. Final ERD / relationship validation
2. PostgreSQL constraints/index review
3. EF Core Entity classes
4. EF Core Fluent Configurations
5. Initial Migration
6. Apply Migration to Supabase
7. Seed roles / units / initial disease classes / initial store
```


---

# XXXIV. MIGRATION CANDIDATE FREEZE

This document is the proposed schema source for:

```text
EF Core Entities
→ Fluent Configurations
→ Initial Migration
→ Supabase PostgreSQL
```

Before creating `InitialMigration`, perform only these final implementation checks:

```text
1. Confirm exact EF Core enum/string mappings.
2. Confirm PostgreSQL partial-index syntax through Npgsql migrations.
3. Confirm NULLS NOT DISTINCT support on the selected Supabase PostgreSQL version.
4. Confirm migration ordering for cyclic historical/user FKs.
5. Create integration tests for all cross-table invariants.
```

After those implementation checks, schema changes should be introduced only through new EF Core migrations rather than manual schema edits in DBeaver.

---

# XXXV. POST-FREEZE IMPLEMENTATION CLARIFICATIONS (AGRI-9 / AGRI-10)

These clarifications resolve ambiguities found while implementing the Domain layer.
They do not change the frozen schema (tables/columns/types); they fix rounding behavior
and specify status-derivation / lifecycle rules that the frozen tables left open.

## 35.1 Deterministic Rounding (tables 13, 19, 23, 25, 27)

```text
Unit-cost fields stored as numeric(20,6) (base_unit_cost, average_unit_cost,
unit_cost_snapshot) are rounding results of a division and use
MidpointRounding.AwayFromZero to 6 decimal places.

Updated 2026-12-14 by the explicit whole-VND audit request: new/changed
monetary inputs must be whole dong and are rejected rather than rounded.
Computed transaction values round once to one dong, midpoint away from zero.
numeric(18,2) is retained for legacy storage and capacity; the WholeDongWriteSafety
write trigger rejects new/changed fractions and leaves unchanged history intact.
Internal costs retain numeric(20,6). Percentages retain their own two decimals.

This keeps quantity × unit_price = line_total exact for every money field.
```

## 35.2 Weighted Average Cost — last unit of a Lot (table 25)

```text
When an issuance (SALE / ADJUSTMENT_OUT / RETURN cost reversal) reduces
quantity_on_hand to exactly zero, that issuance's stock_movement_items
total_cost_snapshot equals the Lot's remaining total_cost_value exactly
(not quantity × rounded average_unit_cost), so cumulative COGS always
equals cumulative incoming cost. total_cost_value is then explicitly set
to zero, per the existing rule in §25.
```

## 35.3 Reservation status derivation (tables 30, 47)

```text
inventory_reservations.status and credit_reservations.status are derived
from the item/line quantities, not set independently:

ACTIVE               → nothing consumed or released yet
PARTIALLY_CONSUMED   → some consumed, remaining > 0
CONSUMED             → remaining = 0 and something was consumed
RELEASED             → remaining = 0 and nothing was ever consumed
CANCELLED            → the Order was cancelled before any consumption

A partial release of the unused remainder does not change a status that
is already PARTIALLY_CONSUMED or CONSUMED; released_at/released_by/
release_reason record only the most recent release action.
```

## 35.4 Order / Order Item / Delivery Item lifecycle (tables 34, 35, 39)

```text
Recommended flow: PENDING_CONFIRMATION → CONFIRMED → [PREPARING] →
READY_FOR_FULFILLMENT.

Order Items may only be added/changed/removed while the Order is
PENDING_CONFIRMATION.

Order.status, order_items.status and delivery_items.status are derived
from fulfilled/cancelled quantities against the ordered/planned quantity:

- fulfilled = ordered, cancelled = 0          → COMPLETED / FULFILLED / DELIVERED
- cancelled = ordered, fulfilled = 0          → CANCELLED
- fulfilled > 0 and cancelled > 0             → PARTIALLY_CANCELLED (terminal)
- fulfilled > 0, remainder still open         → PARTIALLY_FULFILLED / PARTIALLY_DELIVERED

PARTIALLY_CANCELLED is a terminal state: once part of a line has fulfilled
and part has been cancelled, no further change occurs to that line.
Full cancellation (Order.status = CANCELLED) is only possible before
anything has been fulfilled.

fulfillment_type = DELIVERY requires recipient_name_snapshot,
recipient_phone_snapshot, delivery_address_line and delivery_province.
pickup_completed_at/pickup_completed_by are set only when a PICKUP Order
finishes (successfully or otherwise) at the store counter.
```

## 35.5 Delivery lifecycle (table 38)

```text
DRAFT → ASSIGNED → OUT_FOR_DELIVERY.

After each Delivery Attempt completes:

- nothing remains to deliver           → DELIVERED
- some delivered, remainder still open → PARTIALLY_DELIVERED
- attempt failed entirely              → RETRY_PENDING

A Delivery in PARTIALLY_DELIVERED or RETRY_PENDING may be dispatched
again for a new Attempt; only one Attempt may be IN_PROGRESS at a time.
Cancelling a Delivery is only allowed while no Attempt is IN_PROGRESS;
it releases/cancels the not-yet-delivered remainder. If nothing had been
delivered yet, the Delivery itself ends CANCELLED. If part of it had
already been delivered, the Delivery ends DELIVERED (there is no
PARTIALLY_CANCELLED status on deliveries) and the cancelled remainder
shows on the affected delivery_items as PARTIALLY_CANCELLED instead.

Changing the actual Lot for a Delivery Item before dispatch releases the
existing delivery_item_lot_allocations row and creates a new one, rather
than mutating inventory_lot_id in place, so the allocation history stays
intact.
```

## 35.6 Debt Entry Actions (tables 49, 50, 51)

```text
debt_entries.source_type = DELIVERY / PICKUP creates a CREDIT_SALE
Debt Transaction (+). source_type = MANUAL_ADJUSTMENT creates an
ADJUSTMENT_IN Debt Transaction (+) and does not require a
debt_entry_action row.

DISPUTE marks the Entry DISPUTED but does not block further Payment
Allocations against it. KEEP / ADJUST / CANCEL are the actions that
resolve a dispute (or apply directly, without a prior DISPUTE).

ADJUST only decreases outstanding_amount, via an ADJUSTMENT_OUT Debt
Transaction linked to the Action; increasing a Farmer's receivable is
done by creating a new MANUAL_ADJUSTMENT Debt Entry, not by ADJUST.

CANCEL posts an ADJUSTMENT_OUT for the full remaining outstanding_amount
and moves the Entry to CANCELLED.

debt_entry_actions.adjustment_amount follows the debt_transactions sign
convention: negative for ADJUST/CANCEL (receivable decreases). It is
NULL for DISPUTE, KEEP and CHANGE_DUE_DATE, which do not move money.

debt_entries.status is derived from outstanding_amount vs original_amount:
OPEN (outstanding = original) → PARTIALLY_PAID (0 < outstanding <
original) → PAID (outstanding = 0); ADJUSTED marks an Entry whose
outstanding was reduced by ADJUST and is still open (outstanding > 0).
```

## 35.7 Payment Allocation binding (table 37)

```text
payment_allocations.allocation_type is bound to the paying Payment's
payment_context:

payment_context = ORDER_PAYMENT  → allocation_type = ORDER only
payment_context = DEBT_REPAYMENT → allocation_type = DEBT only

An allocation may only be created once the Payment is PAID.
An ORDER allocation cannot be reversed once
prepayment_consumed_amount > 0 for it.
PARTIALLY_REFUNDED / REFUNDED Payment statuses are populated by the
Return/Refund feature, not by this task.
```

## 35.8 Stocktake completion (tables 28, 29)

```text
Stocktake.Complete() requires every non-deleted stocktake_items row to
have a non-null counted_quantity; a row left uncounted blocks
completion instead of being silently skipped.

difference_quantity = counted_quantity - system_quantity_snapshot.
difference_cost_value = difference_quantity × unit_cost_snapshot when
unit_cost_snapshot is present, otherwise NULL.
```

## 35.9 Sales Return lifecycle (tables 52, 53)

```text
REQUESTED → APPROVED | REJECTED | CANCELLED
APPROVED  → RECEIVED | CANCELLED
RECEIVED  → INSPECTED   (every return line has a condition other than
                         PENDING_INSPECTION)

Return lines may only be added/removed while REQUESTED.

PARTIALLY_RESOLVED: after INSPECTED, at least one resolution step has
been recorded (RETURN_IN stock movement linked, debt adjustment
transaction linked, or a Refund COMPLETED), but not all of them.

COMPLETED: every RESTOCK line has its RETURN_IN stock movement linked
and the sum of COMPLETED Refunds equals total_refund_amount.

REJECTED only changes the status; there are no rejected_at/rejected_by
columns. The actor and reason are recorded through audit_logs.
```

## 35.10 Return quantity, source and value (table 53)

```text
returned_base_quantity
<=
order_items.fulfilled_base_quantity
- already returned base quantity

"Already returned" = returned_base_quantity of the same Order Item on
all other Sales Returns that are not REJECTED or CANCELLED (in-flight
returns count, so the same goods cannot be requested twice).

Every return line references exactly one fulfillment source, matching
the Order's fulfillment_type:
DELIVERY → delivery_item_lot_allocation_id only
PICKUP   → original_stock_movement_item_id only
The DB CHECK enforces exactly one of the two columns; matching the
fulfillment type (needs orders) is enforced by the Domain.

selling_unit_price_snapshot and conversion_to_base_snapshot are taken
from the Order Item.

return_value
=
round0(cumulative accepted base quantity × unit_price ÷ conversion_to_base_snapshot)
minus previously allocated compensation; allocate by order item across FEFO lots
and settled accepted returns under the order lock (2026-12-14).
using MidpointRounding.AwayFromZero, multiplying before dividing.
This is the only computed money amount that is rounded (exception to
coding rule #61); returning a whole packaging reproduces its price.

At creation, return_inventory_cost_value is the unit-cost snapshot estimate.
At inspection posting, allocate the immutable source TotalCostSnapshot cumulatively across accepted returns:
round(source_total_cost × cumulative_accepted_quantity / source_quantity, 6) − previously_allocated_cost.
The last return takes the exact remainder. Both RESTOCK and WRITE_OFF consume source cost capacity;
only RESTOCK increases inventory. Keep original_cogs_unit_cost as the six-decimal audit snapshot.
Missing or inconsistent historical source cost requires manual reconciliation, never silent rounding.
```

## 35.11 Return inspection, settlement and refunds (tables 52, 53, 54)

```text
inventory_disposition is derived from condition_status:
RESELLABLE                   → RESTOCK
STORE_FAULT                  → WRITE_OFF (employee accepts store responsibility; note required)
DAMAGED / EXPIRED / UNUSABLE → NONE (refused; customer responsibility)
PENDING_INSPECTION           → NONE
Only RESTOCK lines may be linked to a RETURN_IN stock movement.

Team decision 2026-12-06: on inspection, refused lines have return_value = 0 and
return_inventory_cost_value = 0; accepted lines receive the cumulative source-cost allocation above.
The condition enum remains varchar(30); migration ReturnInspectionCompensationPolicy expands its CHECK only,
without recalculating posted records.
An all-refused inspection closes as REJECTED without stock/debt/refund postings.
Refused lines in mixed resolved requests do not consume future return capacity.

Settlement is recorded once, when inspection completes:
total_return_amount   = Σ return_value
total_debt_adjustment = attributable unpaid debt reduced first
                        (calculated by the Application)
total_refund_amount   = total_return_amount - total_debt_adjustment
so every returned value is compensated exactly once.

Refunds belong to their Sales Return. The sum of Refunds that are not
CANCELLED or FAILED cannot exceed total_refund_amount.
Refund: PENDING → COMPLETED | FAILED | CANCELLED (all terminal);
a failed refund is retried with a new Refund. FAILED changes the status
only (there is no failed_at column).
```

## 35.12 Diagnosis Case, Human Review and recommendations (tables 57–63)

> **Since 2026-10-21 (`api-flows/AI_DIAGNOSIS.md` 2.0) there is no Human Review.** The Farmer reads the latest
> SUCCESS inference as CONFIDENT (`passed_policy`) or UNCERTAIN; suggestions are computed at read time (§63 flow).
> `agent_reviews` and `recommendation_items` are no longer written and keep the cases decided before that date;
> `store_members.can_review_ai` and `ai_policy_configs.requires_human_review` have no effect. No schema change.
> Suggested products come from the reviewed `disease_products` links (section XXIV-A), no longer from an ingredient match.

```text
SUBMITTED → PROCESSING   (at least one active image)
PROCESSING → AI_COMPLETED (at least one SUCCESS inference) | FAILED
FAILED → PROCESSING       (AI may be run again: the Farmer's retry since 2026-10-21)
AI_COMPLETED → UNDER_REVIEW (optional; not used since 2026-10-21)

Before 2026-10-21 only — Human Review was allowed from AI_COMPLETED, UNDER_REVIEW and FAILED
(manual diagnosis), and again from VERIFIED / INCONCLUSIVE:
CONFIRMED / CORRECTED → VERIFIED with final_disease_id
INCONCLUSIVE          → INCONCLUSIVE, final_disease_id NULL
A new review supersedes the current one (is_current = false,
superseded_at, superseded_by_review_id) and deactivates the
recommendations attached to it. Review history is never overwritten.
CANCELLED is possible from any state before a review completes.

Review rules:
- primary_ai_inference_id is optional; when present it belongs to the
  case, has status SUCCESS, and supplies ai_disease_id_snapshot.
- CONFIRMED with a primary inference requires final disease =
  the inference's predicted disease; otherwise use CORRECTED.
- A case with no SUCCESS inference (e.g. FAILED) cannot be CONFIRMED;
  the reviewer resolves it as CORRECTED or INCONCLUSIVE.

Each inference references an ACTIVE AI Model and an ACTIVE Policy of
that model effective at inferred_at. passed_policy = true requires
status SUCCESS and confidence >= minimum_confidence.

ai_policy_configs.requires_human_review is kept as designed and has no
effect (no review since 2026-10-21). passed_policy now decides whether the
Farmer sees a CONFIDENT or an UNCERTAIN result.

Recommendations (stored, cases reviewed before 2026-10-21):
- only for a VERIFIED case, attached to its current review;
- exactly one target: TREATMENT → active disease_treatment of the final
  disease; PRODUCT → active and sellable store_product;
- a Healthy final disease receives TREATMENT (guidance) only, no PRODUCT.
```

## 35.13 Content, Notifications and Audit (tables 64–67)

```text
Only the documented invariants are enforced; no state-transition graph:
PUBLISHED   → published_at set
RESOLVED    → resolved_at set (contact request)
READ        → read_at set (notification)

audit_logs is append-only: created once, never updated or deleted.
```

## 35.14 Persistence clarifications (AGRI-12)

```text
delivery_attempt_items (refines §29.2 "attempt delivered + failed = attempted"):
DB CHECK:  attempted_base_quantity > 0
           delivered_base_quantity >= 0
           failed_base_quantity >= 0
           delivered_base_quantity + failed_base_quantity <= attempted_base_quantity
Equality (delivered + failed = attempted) is enforced by the Domain when
the attempt is completed; an IN_PROGRESS attempt has delivered = failed = 0.

users contact CHECK (blank/whitespace values do not count, as in the Domain):
NULLIF(BTRIM(email), '') IS NOT NULL
OR NULLIF(BTRIM(phone_number), '') IS NOT NULL

sales_return_items source CHECK (exactly one):
(delivery_item_lot_allocation_id IS NULL)
<> (original_stock_movement_item_id IS NULL)

Expression indexes are created with raw SQL in the InitialCreate
migration (EF Core cannot model them):
ux_inventory_lots_logical_lot (store_product_id, lower(lot_number),
  expiry_date) NULLS NOT DISTINCT WHERE deleted_at IS NULL
  AND lot_number IS NOT NULL
ux_users_email_lower (LOWER(email))
  WHERE deleted_at IS NULL AND email IS NOT NULL

Indexes: operational FKs are indexed; FKs to users that only record an
actor (deleted_by, *_by, author_id) are not indexed unless §XXX lists a
composite index for them.

Additional single-row DB rules (beyond the "Constraints" sections):
- one open (ACTIVE / PARTIALLY_CONSUMED) inventory reservation and one
  open credit reservation per Order;
- one default address per user; one active default customer group per
  Store;
- orders: REGISTERED ⇔ farmer_profile_id NOT NULL; WALK_IN ⇒
  FULL_PAYMENT; price_overridden ⇒ override_reason and overridden_by;
- product_packagings: is_base_unit ⇒ conversion_to_base = 1;
- debt_entries source requirements; PAYMENT debt transaction ⇒
  payment_allocation_id NOT NULL;
- recommendation_items exactly one target;
- diagnosis_cases: VERIFIED ⇒ final_disease_id NOT NULL,
  INCONCLUSIVE ⇒ NULL; agent_reviews: CONFIRMED / CORRECTED ⇔
  final_disease_id NOT NULL;
- articles: PUBLISHED ⇒ published_at NOT NULL.
Every enum-backed varchar column also has an IN (...) CHECK of its
documented values (§0.5).
```

## 35.24 Exact stale stocktake lines (table 29) — migration StocktakeItemSnapshotMovementCount

```text
Chosen on 2026-11-16 after the WF-04 check (option b); lead review in its pull request.
Replaces the stale rule of §35.19; the rest of §35.19
(snapshot_at, refresh, completion) stays. Table count stays 67.

Why: the 5-minute margin of §35.19 made every line of a Lot stale for 5 minutes after any
receipt or sale on it, and refresh-stale could not help until they passed. A store must be
able to sell, then count at once.

stocktake_items.snapshot_movement_count integer NOT NULL, CHECK >= 0 = the stock movement
items of the line's Lot whose movement is POSTED or REVERSED with posted_at <= snapshot_at,
read in the same transaction as the snapshot. Creating a stocktake and refresh-stale lock
the Lot balances (FOR SHARE), take snapshot_at, read this count, then read the balance.

A counted line is STALE when
  count(items of its Lot from POSTED or REVERSED movements, excluding the sheet's own movements,
        where posted_at <= counted_at or the movement belongs to a different Stocktake)
    > snapshot_movement_count.

This catches a movement posted between the snapshot and the count, a movement whose
posted_at was taken before the snapshot but which committed after it (the case the
5-minute margin covered), and movements that cancel each other out (-1 then +1: two more
items). A movement already in the snapshot never makes the line stale, whenever it was
posted. A REVERSED movement stays counted: its reversal is one more item. A movement that
commits between the count read and the balance read only causes one extra recount. A
movement posted after the count still does not make the line stale (§35.19), except when a different Stocktake
posts an adjustment to the Lot. That adjustment invalidates the earlier count to prevent posting the same difference twice.

Back-fill of existing lines: the items of the Lot with posted_at <= snapshot_at - 5 minutes
(soft-deleted items excluded). With it, the new rule gives each existing line exactly the
result of the old rule, so a stocktake being counted during the migration neither gains nor
loses a stale line; refreshed lines then follow the exact rule. Down drops the column.
```

## 35.25 Seasonal product suggestions (new tables inventory_seasonal_suggestion_runs, inventory_seasonal_suggestion_items) — migration SeasonalSuggestions

```text
F4.7 (2026-11-25, lead and L4 owner with the user; the user then dropped the AI and the manual screen): before a crop
season the store is told which products to stock, computed from data by the hourly reminder; contract FLOW_4 "Seasonal
product suggestions". Two new tables; no existing table, column or permission changes (SEASONAL_RULES.READ/MANAGE are
reused). Rows are written once by the reminder and never updated.

inventory_seasonal_suggestion_runs (new; one row per upcoming season; soft delete columns by convention)
  id uuid PK, store_id uuid NOT NULL FK stores (RESTRICT)
  schedule_key varchar(120) NOT NULL   RULE:{rule}:{year} or SEASON:{crop season}; one run per upcoming season
  crop_type varchar(50) NOT NULL       a CropCatalog code
  region varchar(150) NULL
  starts_on date NOT NULL, ends_on date NOT NULL, prepare_days integer NOT NULL
  compared_from date NOT NULL, compared_to date NOT NULL   the past window the history was read from
  seasonal_rule_id uuid NULL FK inventory_seasonal_rules (NO ACTION)   last year's rule that announced the season
  crop_season_id uuid NULL FK crop_seasons (NO ACTION)                 the crop season that announced it
  candidate_count integer NOT NULL
  candidates jsonb NOT NULL            the aggregated data the ranking read; no personal data
  created_at, updated_at, deleted_at, deleted_by
  CHECK ends_on >= starts_on; CHECK compared_to >= compared_from; CHECK prepare_days BETWEEN 0 AND 90;
  CHECK candidate_count >= 0
  UNIQUE (store_id, schedule_key) WHERE deleted_at IS NULL
  Index (store_id, starts_on).

inventory_seasonal_suggestion_items (new; children of a run)
  id uuid PK, run_id uuid NOT NULL FK inventory_seasonal_suggestion_runs (RESTRICT)
  product_id uuid NOT NULL FK products (RESTRICT)
  store_product_id uuid NULL FK store_products (NO ACTION)   NULL when the Store did not carry the product at run time
  rank integer NOT NULL
  product_group varchar(20) NOT NULL   CHECK IN ('FERTILIZER','CROP_PROTECTION','SEED','OTHER')
  confidence varchar(10) NOT NULL      CHECK IN ('HIGH','MEDIUM','LOW')
  reason varchar(500) NOT NULL         written by the server
  evidence jsonb NOT NULL              array of {kind, text} written by the server
  sold_last_season_base bigint NULL, sellable_base bigint NULL, suggested_target_base bigint NULL
  order_by_date date NULL
  created_at, updated_at, deleted_at, deleted_by
  CHECK rank > 0; CHECK sold_last_season_base IS NULL OR sold_last_season_base >= 0;
  CHECK suggested_target_base IS NULL OR suggested_target_base >= 0
  UNIQUE (run_id, product_id) WHERE deleted_at IS NULL; UNIQUE (run_id, rank) WHERE deleted_at IS NULL.

Never automatic: a run creates no stock movement, seasonal rule, store product or goods receipt.
```

## 35.27 Simulated SMS kept for the Admin (new table simulated_sms_messages) — migration SimulatedSmsMessages

```text
2026-11-30, lead decisions: the farmer clients require a verified phone, and a deployed demo server runs the simulated SMS
provider (MessageDelivery:AllowSimulatedSmsOutsideDevelopment) so nothing is charged; the Admin reads the messages the
system "sent", codes included (AUTH_NOTIFICATIONS_OPERATIONS.md). One new table; no existing table or column changes.

simulated_sms_messages (new; append-only: written by the simulated SMS provider, never updated or deleted; no soft delete,
no version)
  id uuid PK
  destination varchar(20) NOT NULL   the phone number the message was for
  purpose varchar(50) NOT NULL       PhoneVerification | PasswordReset | DebtReminder (the sender's purpose name)
  code varchar(10) NULL              the 6-digit code a verification or reset message carries
  text varchar(1000) NOT NULL        the message as a real SMS would have carried it
  sent_at timestamptz NOT NULL
  created_at, updated_at
  Index (sent_at DESC).

Written in its own unit of work (a rolled-back request still keeps the message it "sent"). Real SMS providers write nothing
here. Nothing reads it but the Admin page; it changes no challenge, debt or notification.

Permissions (permissions, role_permissions): new code SYSTEM_MESSAGES.READ (module SYSTEM_MESSAGES, "Xem", not delegable),
granted to ADMIN only.
```

## 35.28 Return pickup attempts (table 52; new table sales_return_pickups) — migration ReturnPickupAttempts

Approved by the user on 2026-12-01, on top of the collection extension of table 52 (migration ReturnCollection).
Each time the store sends a delivery staff member to collect a return's goods is one row; failed and cancelled
attempts stay as history. A pickup moves no stock, debt or money: RECEIVED (store staff, at the store) is still the
step that starts inspection.

`sales_return_pickups` (soft-deletable child of `sales_returns`, written only through the SalesReturn aggregate):

| Column | Type | Rule |
|---|---|---|
| `id` | uuid PK | |
| `store_id` | uuid FK stores | Restrict |
| `sales_return_id` | uuid FK sales_returns | Restrict |
| `assigned_to_member_id` | uuid FK store_members | Restrict; an ACTIVE `DELIVERY_STAFF` member of the store when assigned |
| `status` | varchar(20) | `ASSIGNED` → `PICKED_UP` / `FAILED` / `CANCELLED` |
| `scheduled_at` | timestamptz null | appointment; not in the past when set (5 minutes of tolerance) |
| `note` | varchar(1000) null | for the staff member |
| `picked_up_at`, `proof_image_url` varchar(1000) | null | both required for `PICKED_UP`; the photo is a delivery-proof upload and is never deleted from storage |
| `failed_at`, `failure_reason` varchar(1000) | null | both required for `FAILED` |
| `cancelled_at`, `cancelled_by` FK users, `cancel_reason` varchar(1000) | null | `cancelled_at` and `cancel_reason` required for `CANCELLED` |
| `created_by` | uuid FK users | who assigned |
| `created_at`, `updated_at`, `deleted_at`, `deleted_by` | | interceptors |

Checks: status values; `ck_sales_return_pickups_picked_up`, `_failed`, `_cancelled` as above. Partial unique index
`ux_sales_return_pickups_open` on `(sales_return_id) WHERE status IN ('ASSIGNED','PICKED_UP') AND deleted_at IS NULL`
(at most one open attempt per return), plus indexes on `sales_return_id`, `store_id` and
`(assigned_to_member_id, status)`. Where to collect is the return's pickup snapshot, not repeated per attempt.

Rules: only an APPROVED `STAFF_PICKUP` return gets an attempt; the same staff member again only changes the
appointment and note; another one cancels the ASSIGNED attempt (reason "Đổi nhân viên đi lấy hàng.") and opens a new
one. Cancelling the return calls off an ASSIGNED attempt and is refused while an attempt is PICKED_UP and the return
not yet received. Permissions `RETURN_PICKUPS.READ` and `RETURN_PICKUPS.COMPLETE` (Admin, Store Owner, Sales Staff,
Delivery Staff by default). The migration grants them, and turns a return already assigned under ReturnCollection
(APPROVED, STAFF_PICKUP) into one ASSIGNED attempt. Down drops the table and the two permissions with their grants.

## 35.26 Live delivery location (table 41; new table delivery_location_points) — migration DeliveryLocationTracking

```text
F2.8 (2026-11-27, choices by the user): while a delivery attempt is IN_PROGRESS its driver's phone sends its position;
store staff see running trips and routes, the order's Farmer sees the running trip (FLOW_2 §9a). One new table; no
existing table, column or permission changes (DELIVERY_ATTEMPTS.START / .READ, DELIVERIES.READ and MY_DELIVERIES.READ
are reused).

delivery_location_points (new; append-only: inserted by the API, never updated or deleted; no soft delete, no version)
  id uuid PK
  delivery_attempt_id uuid NOT NULL FK delivery_attempts (RESTRICT)
  latitude numeric(10,7) NOT NULL, longitude numeric(10,7) NOT NULL
  accuracy_meters numeric(8,2) NULL    the phone's horizontal accuracy
  recorded_at timestamptz NOT NULL     when the phone took the position
  created_at, updated_at               created_at = when the server received it
  CHECK latitude BETWEEN -90 AND 90; CHECK longitude BETWEEN -180 AND 180;
  CHECK accuracy_meters IS NULL OR accuracy_meters >= 0
  UNIQUE (delivery_attempt_id, recorded_at)   a resent batch adds no row; also the index for routes in time order.

Written only while the attempt is IN_PROGRESS and only by the store member who started it (Application + Domain).
Never automatic: a point changes no delivery, attempt, stock, debt or notification, and writes no audit log.
```

## 35.24 Debt follow-ups: manual reminders after overdue (table 48; new table debt_follow_ups) — migration DebtFollowUps

```text
Team task 3 (2026-11-25, choices by the user): the store reminds an overdue customer outside the system and logs it; the
system only logs (FLOW_3 §8j, F3.23). One more table; no existing column changes.

debt_follow_ups (new; append-only through the API; soft delete columns by convention)
  id uuid PK, debt_account_id uuid NOT NULL FK debt_accounts (RESTRICT)
  channel varchar(20) NOT NULL   CHECK IN ('PHONE_CALL','VISIT','AT_STORE','MESSAGE','OTHER')
  outcome varchar(30) NOT NULL   CHECK IN ('PROMISED','ASKED_MORE_TIME','NO_ANSWER','REFUSED','OTHER')
  note varchar(1000) NULL        (required by the Application when channel or outcome is OTHER)
  contacted_at timestamptz NOT NULL     when the contact happened (not in the future, at most 30 days back)
  promised_date date NULL, promised_amount numeric(18,2) NULL
  outstanding_amount numeric(18,2) NOT NULL, overdue_amount numeric(18,2) NOT NULL   the balance and overdue amount when recorded
  created_by uuid NOT NULL FK users (RESTRICT), created_at, updated_at, deleted_at, deleted_by
  CHECK (outcome = 'PROMISED' AND promised_date IS NOT NULL)
        OR (outcome <> 'PROMISED' AND promised_date IS NULL AND promised_amount IS NULL)
  CHECK promised_amount IS NULL OR promised_amount > 0
  CHECK outstanding_amount > 0 AND overdue_amount >= 0 AND overdue_amount <= outstanding_amount
  Index (debt_account_id, contacted_at DESC).
  Whether a promise was kept (KEPT, LATE, CLEARED, BROKEN, WAITING) is derived on read from PAYMENT debt transactions
  (table 51) since contacted_at (since created_at when the record was saved less than a minute after contacted_at)
  and the account balance; never stored.

Permissions (permissions, role_permissions): new code DEBT.FOLLOW_UP (module DEBT, "Ghi nhận nhắc nợ", is_delegable = true),
default for ADMIN, STORE_OWNER and SALES_STAFF. Reading uses DEBT.READ.

Never automatic: a record sends nothing and changes no debt, limit or credit status.
```

## 35.23 Debt by crop season, store debt policy and the start of reminders (tables 34, 49, 50; new tables crop_seasons, store_debt_policies) — migrations CropSeasonsAndDebtPolicy, CropSeasonDebtPermissions, LockDebtPermissionDelegation, DebtReminderStartDate

```text
Decided by the L3 owner on 2026-11-03 (mentor approval as reported by the owner, no record linked); the team lead has NOT yet
reviewed the migrations or the reason-code lists (status: "owner-decided, awaiting lead review").
Supersedes §35.20 where it says the debt term never depends on crop seasons: a credit order now joins the
crop season open for orders on the day it is confirmed, and the due date of its debt follows the season;
the credit tier term (§35.20) still applies to debt that belongs to no season and to deliveries made after
the season's due date. Model: 67 -> 69 tables from this section (the model has 82 tables in total).

crop_seasons (new, one row per season of a Store; soft delete; version)
  id, store_id FK stores (RESTRICT), code varchar(30), name varchar(150), crop_type varchar(50) DEFAULT 'RICE',
  starts_on, ends_on date NOT NULL; region varchar(150) NULL (shared season calendar, 2026-12-06 user request),
  order_window_start, harvest_start, harvest_end, payment_due_date date; grace_days integer,
  CHECK starts_on <= harvest_start AND ends_on >= harvest_end AND ends_on >= starts_on;
  Legacy calendars backfill starts_on = order_window_start, ends_on = harvest_end.
  seasonal_rule_id uuid NULL FK inventory_seasonal_rules (the warehouse season; optional link, no dependency),
  closed_at / closed_by / closed_summary jsonb  (all NULL, or all set when the season is closed),
  version bigint DEFAULT 0, created_at, updated_at, deleted_at, deleted_by.
  CHECK order_window_start < harvest_start;  harvest_end > harvest_start;  grace_days BETWEEN 0 AND 365;
        payment_due_date = harvest_end + grace_days;  closed_* all NULL or all set.
  UNIQUE (store_id, code) WHERE deleted_at IS NULL;  index (store_id, harvest_start); index (seasonal_rule_id).
  Seasons are consecutive: the first one is given order_window_start, each later one opens on the harvest_start
  of the previous one, new seasons are only added after the last (Application check, SeasonCalendar.ValidateSequence).
  The phase (PLANNED / OPEN / HARVESTING / COLLECTING / CLOSED) is derived from the Vietnam date, never stored.
  A closed season keeps closed_summary (the report figures at that moment) and no longer changes.

store_debt_policies (new, one row per Store, created on the first save; the defaults apply while there is none)
  store_id FK stores (RESTRICT), default_grace_days DEFAULT 30, reminder_offsets jsonb {"n2":-7,"n4":14,"n5":30},
  staff_rollover_limit DEFAULT 1, owner_review_after_rollovers DEFAULT 2, on_time_seasons_for_limit_raise DEFAULT 2,
  max_credit_term_days NULL (off), max_total_extension_days DEFAULT 365,
  max_extension_days_per_rollover integer NULL (1..1095, NULL = no per-rollover cap),
  credit_suspension_warning_days integer NULL (1..365, NULL = no additional owner-warning threshold),
  -- 2026-12-09 user-approved extension, migration DebtPolicyExtensionAndWarning:
  -- legacy rows retain NULL; both settings are versioned and audited. The warning never auto-suspends credit.
  CHECK max_extension_days_per_rollover IS NULL OR max_extension_days_per_rollover BETWEEN 1 AND 1095;
        credit_suspension_warning_days IS NULL OR credit_suspension_warning_days BETWEEN 1 AND 365.
  monthly_interest_rate numeric(5,2) NOT NULL DEFAULT 1, overdue_monthly_rate numeric(5,2) NOT NULL DEFAULT 1.5,
  -- credit policy approved by the mentor on 2026-12-15, migration CreditInterestPolicy: percent per month, CHECK both BETWEEN 0 AND 1.64
  -- (below 20 % a year, Article 468 of the 2015 Civil Code). Settings only: no existing debt gains interest.
  reminders_start_date date NULL  (migration DebtReminderStartDate: NULL = reminders not started, the job sends nothing;
  set once to today in Vietnam time by POST /api/debt-reminders/initialize and never changed),
  version, soft delete columns.
  CHECK default_grace_days BETWEEN 0 AND 365; staff_rollover_limit >= 0; owner_review_after_rollovers >= staff_rollover_limit;
        on_time_seasons_for_limit_raise >= 1; max_credit_term_days IS NULL OR >= 1; max_total_extension_days >= 1.
  The Application and Domain also require owner_review_after_rollovers >= 1 (at 0 every entry would need a decision).
  UNIQUE (store_id) WHERE deleted_at IS NULL.

debt_entries (table 49) — new columns
  origin_crop_season_id uuid NULL FK crop_seasons    the season the debt arose in (fixed)
  collection_crop_season_id uuid NULL FK crop_seasons  the season it is collected in (moves on a rollover)
  original_due_date date NOT NULL                    the first due date (backfilled from due_date for existing rows)
  rollover_count integer NOT NULL DEFAULT 0  CHECK >= 0
  due_basis jsonb NULL                               how the due date was computed (rule, season, term, cap) — D17
  Indexes on both season columns. A rollover changes only collection_crop_season_id, due_date and rollover_count;
  the amount, the status, origin_crop_season_id and original_due_date stay.

debt_entry_actions (table 50) — new columns and values
  old_crop_season_id, new_crop_season_id uuid NULL FK crop_seasons (indexed);  reason_code varchar(30) NULL
  CHECK IN ('MAT_MUA','THIEN_TAI','KHO_KHAN','TRI_AN','SAI_SOT','KHONG_THU_HOI','KHAC')   — optional until the team decides (F3.22)
  action_type CHECK now also allows 'ROLLOVER'.

orders (table 34) — new column
  crop_season_id uuid NULL FK crop_seasons (indexed)  CHECK crop_season_id IS NULL OR settlement_type = 'CREDIT'
  Set once, when the credit order is confirmed (the season whose order window contains the Vietnam day of the
  confirmation); later edits of the season do not move it. Debt arises only on fulfillment (§35.20 stays true).

Permissions (permissions, role_permissions): six new codes DEBT.ROLLOVER, CROP_SEASONS.READ|MANAGE, DEBT_POLICY.READ|MANAGE,
MY_CROP_SEASONS.READ; and nine existing codes (DEBT.ADJUST, DEBT.CANCEL, DEBT.MANUAL, DEBT.DUE_DATE, BANK_PAYMENTS.CONFIRM,
BANK_PAYMENTS.REJECT, CREDIT.SUSPEND, CREDIT.BLOCK, CREDIT.ACTIVATE) become is_delegable = false: only ADMIN and STORE_OWNER
may use them, the service checks the role again, and the migration revokes the grants of everyone else (data only).

Credit plans and interest (policy approved by the mentor on 2026-12-15, migration CreditPlanLedger):
orders: credit_plan varchar(20) NULL CHECK IN ('END_OF_MONTH','INSTALLMENTS','SEASON_END'), credit_installments, credit_interest_free_months
  integer NULL, credit_monthly_rate, credit_overdue_monthly_rate numeric(5,2) NULL, credit_terms_accepted_at timestamptz NULL,
  credit_terms_accepted_by uuid NULL FK users.  CHECK credit_plan IS NULL OR (settlement_type = 'CREDIT' and all the others set).
debt_entries: one row per payment of the plan. plan_type varchar(20) NULL (NULL = debt without interest), installment_number,
  installment_count integer NOT NULL DEFAULT 1, interest_free_months, monthly_interest_rate, overdue_monthly_rate, received_on,
  interest_accrued_through NULL (all set when plan_type is), interest_amount, interest_outstanding, overdue_interest_amount,
  overdue_interest_outstanding numeric(18,2) NOT NULL DEFAULT 0, overdue_interest_exact numeric(20,6) (before rounding),
  deferred_interest numeric(20,6) NOT NULL DEFAULT 0 (monthly interest earned but charged in a later month; not owed).
  outstanding_amount = principal + interest + overdue interest still owed; the principal part is BETWEEN 0 AND original_amount.
  The unique indexes on delivery_attempt_id and source_stock_movement_id now include installment_number.
debt_transactions: interest_delta, overdue_interest_delta numeric(18,2) NOT NULL DEFAULT 0 (parts of amount_delta; the rest is
  principal); transaction_type also allows 'INTEREST', 'OVERDUE_INTEREST'.

The credit status is never changed automatically. Overdue, undisputed debt refuses new credit (BUSINESS_RULES 24 and 71).

Credit plan review (2026-12-18, migration CreditPlanReview, additive only):
store_debt_policies: overdue_credit_block_days integer NOT NULL DEFAULT 7, CHECK BETWEEN 0 AND 365 (new credit is refused
  only when a debt is overdue for more than this many days).
orders: overdue_credit_allowed_by uuid NULL FK users (NO ACTION), overdue_credit_allowed_at timestamptz NULL,
  overdue_credit_reason varchar(1000) NULL. CHECK all three NULL, or settlement_type = 'CREDIT' and all three set
  (the store owner let this order through despite overdue debt).
debt_entries: interest_ends_on date NULL (this payment earns no monthly interest after this day: its due date before the
  instalments were moved later without interest for the added months).
credit_tiers: monthly_interest_rate, overdue_monthly_rate numeric(5,2) NULL, CHECK each NULL or BETWEEN 0 AND 1.64
  (NULL = the store's rate, 0 = no interest).
```

## 35.22 Sales report revenue from SALE movements (tables 26, 27, 34, 35, 57, 58) — no schema change

```text
Decided 2026-10-04 (task F1.8). Revenue is recognized when goods leave the store, so the
sales report reads the POSTED SALE stock movements of a period (Vietnam days on posted_at),
not the orders. stock_movement_items name a lot, not an order item, so the value of a sale
is computed per (stock movement, order, store product):

  fulfilled value = round0( base units that left x sum(order line totals of that product)
                            / sum(order line base quantities of that product) )

which is the order line's own price per base unit when the order sells the product in one
packaging, and the weighted average per base unit when it sells it in several. Multiplying
before dividing keeps a fully handed-over order equal to its total; across several partial
movements the rounding of each movement can differ from the total by dong; historical
product-weighted attribution remains the existing report policy and requires
separate reconciliation when multiple selling packagings share a product.

cost of goods = sum(total_cost_snapshot) of the movement items, rounded per line.
return value  = return_value of the lines of sales returns COMPLETED in the period.
All figures are rounded per line and then added, so rows and totals agree for every
grouping (DAY / PRODUCT / STAFF / CUSTOMER_GROUP).
```

## 35.21 Giving back the unconsumed part of an order prepayment (tables 36, 37, 54) — no schema change

```text
Decided 2026-10-04 (task F1.6). Resolves the overlap of §35.7 (an ORDER allocation whose
prepayment_consumed_amount > 0 cannot be reversed) and §35.18 (a cancelled or partially
cancelled Order refunds the money that was paid but will never be consumed).

Payment.ReleaseUnconsumedPrepayment(allocation, amount): the allocation gives back `amount`
of what it holds unconsumed (0 < amount <= allocated_amount - prepayment_consumed_amount).
  - amount = the whole allocation (nothing consumed) -> ReverseAllocation (status REVERSED,
    reversed_at/by/reason set);
  - otherwise allocated_amount is lowered by `amount`; the allocation stays ACTIVE and its
    reversed_* columns stay empty (the audit log keeps the detail). Consumed prepayment is
    never touched, so consumed <= allocated still holds.
The released money becomes the payment's unallocated amount; one PENDING cancelled-order
refund per payment records what staff hand back.

Refundable amount of the order = paid (sum of active ORDER allocations of PAID payments)
  - max(prepayment consumed, value of what was fulfilled), never below 0, where the
    fulfilled value = sum over order items of round0(fulfilled_base_quantity x unit_price /
    conversion_to_base_snapshot). Consumption is posted with the debt (F3.4), so the
    fulfilled value keeps the amount right before and after it exists (afterwards they
    agree). The newest payments give back first. Idempotent: a second call finds nothing.
```

## 35.20 Debt term by customer type (tables 7, 44, 45, 46) — migration CustomerGroupDefaultCreditTier

```text
Approved by the team on 2026-10-03 after the mentor review ("credit tiers by customer group";
the debt term depends on the customer type, not on crop seasons). Table count stays 67.

customer_groups.default_credit_tier_id  uuid NULL FK credit_tiers.id (NO ACTION), indexed.
  The tier must be ACTIVE and of the same Store (Application check). NULL = the group
  suggests no tier. A tier that is the default of a group cannot be deactivated (422).

Tier of a new Farmer Credit Profile:
  tier given by staff
  → else the default tier of the Farmer's current Customer Group
  → else the default tier of the Store's default group (Farmer without assignment, B-D2)
  → else refused (422). credit_limit defaults to that tier's default_credit_limit.

Customer Group change (new assignment) of a Farmer who has a Credit Profile:
  when the new group has a default tier different from the profile's tier, the same
  transaction moves the profile to that tier through FarmerCreditProfile.ChangeCreditLimit
  (credit_limit unchanged; credit_limit_histories row with old/new tier; audit_logs row).
  A new group without a default tier leaves the profile unchanged.

Changing a group's default tier does not change existing profiles (§44: the profile is
authoritative); it applies at the next group change or explicit tier/limit change.

The debt term is unchanged: tier.default_payment_term_days, snapshotted on the order at
confirmation (orders.credit_term_days_snapshot); due date = fulfillment day + that term.
Confirmed orders are never affected by later tier or group changes.
```

## 35.19 Stocktake snapshot time and stale lines (table 29) — migration StocktakeItemSnapshotTime

```text
Approved by the team on 2026-10-03 (decision C-D6). Table count stays 67.
Superseded in part on 2026-11-16: the STALE rule below (5-minute margin) is replaced by the
exact count of §35.24; snapshot_at, refresh and completion stay as written.

stocktake_items.snapshot_at timestamptz NOT NULL = when system_quantity_snapshot (and
unit_cost_snapshot) was read. The use case locks the Lot balance (SELECT ... FOR SHARE)
before reading it, then takes snapshot_at. Existing rows were back-filled from created_at.

A line is STALE when a POSTED stock movement item exists for its Lot with
  stock_movements.posted_at > snapshot_at - 5 minutes
  AND stock_movements.posted_at <= counted_at
(5 minutes covers a movement whose posted_at was taken just before the snapshot but
committed after it; the margin can only cause an extra recount, never a missed one).
This also detects movements that cancel each other out (-1 then +1).

A movement posted after the count does not make the line stale: it changes physical stock
and system stock alike, so counted - snapshot is still the right adjustment on the current
quantity on hand.

Completion locks the Lot balances, refuses any stale or uncounted line (422, listing the
Lots), and posts the adjustments. Stocktake.RefreshItem re-snapshots one stale line
(new quantity, unit cost, snapshot_at) and clears its count; only that Lot is recounted.
```

## 35.18 Payment target and cancelled-order refunds (tables 36, 54) — migration PaymentOrderLinkAndOrderRefunds

```text
Approved by the team on 2026-10-02 (decisions C-D1 / C-D2, now recorded in docs/reference/api-flows/).
This is the first schema change after InitialCreate; the table count stays 67.

payments.order_id  uuid NULL FK orders.id (NO ACTION), indexed.
  CHECK ck_payments_order_context:
    (payment_context = 'ORDER_PAYMENT'  AND order_id IS NOT NULL)
    OR (payment_context = 'DEBT_REPAYMENT' AND order_id IS NULL)
  Reason: a PENDING payOS payment must know its order before any allocation exists
  (allocations are created only once PAID, §35.7). An ORDER_PAYMENT is allocated only
  to its own order. A DEBT_REPAYMENT through payOS is allocated oldest due date first
  when it becomes PAID (explicit entry selection is a counter/cash feature).

refunds.sales_return_id becomes NULL; refunds.order_id uuid NULL FK orders.id (NO ACTION), indexed.
  CHECK ck_refunds_source:        num_nonnulls(sales_return_id, order_id) = 1
  CHECK ck_refunds_order_payment: order_id IS NULL OR original_payment_id IS NOT NULL
  Reason: under the confirmation rule (FULL_PAYMENT orders are paid before confirmation)
  a paid order may be cancelled (e.g. out of stock), and money paid but never consumed
  must leave the store with a record.

Cancelled-order refund (source = order):
  - only for an Order that is CANCELLED or PARTIALLY_CANCELLED;
  - created and changed only through the Order aggregate (Order.RequestCancellationRefund,
    Complete/Fail/CancelCancellationRefund); a Sales Return refund is still changed only
    through its Sales Return;
  - always for one original payment; the cancellation use case first reverses that
    payment's unconsumed ORDER allocation, then requests the refund; the sum of the
    payment's cancelled-order refunds that are PENDING or COMPLETED never exceeds the
    reversed, unconsumed amount (checked by the Application, cross-aggregate);
  - no automatic payOS refund: staff pay back in cash or by bank transfer and record it;
  - PENDING → COMPLETED | FAILED | CANCELLED, as for return refunds.
```

## 35.17 Receiving clarifications

```text
goods_receipts.receipt_number = GR-yyyyMMdd-NNNN and stock_movements.movement_number =
SM-yyyyMMdd-NNNN, generated by Application (Vietnam day, highest of the day + 1). Only
receipt_number has a unique index; movement_number may theoretically repeat when two
receipts are confirmed at the very same moment.

Confirming a receipt runs in one transaction: row lock on the receipt (SELECT ... FOR
UPDATE), revalidation, find or create the logical inventory lot of every line, ReceiveStock
(weighted average cost), STOCK_IN movement POSTED with cost/quantity snapshots, receipt
CONFIRMED with inventory_lot_id on every line.

Logical lot = store product + lot number (trimmed, case-insensitive) + expiry date
(ux_inventory_lots_logical_lot). A product without lot tracking uses its single no-lot
bucket (ux_inventory_lots_no_lot_bucket); lot/expiry on the line are then information only.
Receiving into a DEPLETED lot makes it ACTIVE again; QUARANTINED / BLOCKED / EXPIRED lots
keep their status (stock arrives but stays unsellable).

Line rules: product not DISCONTINUED; packaging ACTIVE and is_purchase_unit; lot number if
the product tracks lots; expiry date if required and not before today; manufacture date not
in the future and not after expiry. Products with requires_expiry_date must also have
requires_lot_tracking.

Stored unit cost is rounded to numeric(20,6), so lot value can differ from the line total by
at most 0.000001 x base quantity. A lot whose expiry has passed cannot be set ACTIVE.
```

## 35.16 Catalog clarifications

```text
product_packagings.status (free varchar in §13): allowed values ACTIVE / INACTIVE.
INACTIVE keeps the history of a packaging that is no longer sold or bought.

A Store Product may be created or marked sellable only if the Product is ACTIVE and
has an ACTIVE base packaging and at least one ACTIVE sale packaging.

product_active_ingredients UNIQUE(product_id, active_ingredient_id) also counts
soft-deleted rows: adding a removed ingredient again revives the old row
(Domain Reinstate), it never inserts a second one.

categories.code has no unique constraint in the schema; Application rejects a code
already used by another non-deleted category (case-insensitive).

Product DELETE = status DISCONTINUED and the Store Products are deactivated (SKU and
history kept). Packagings, categories, brands and active ingredients are soft deleted
only when nothing references them.

Public catalog (no sign-in): only ACTIVE, sellable Store Products of ACTIVE Products;
no stock, minimum stock, store SKU, lot/expiry flags, internal statuses or audit data.
```

## 35.15 Persistence behavior (AGRI-13)

```text
Applied centrally by EF Core SaveChanges interceptors (no schema change):

Audit timestamps (every table except audit_logs):
- insert: created_at = updated_at = IDateTimeProvider.UtcNow
- update: updated_at = UtcNow; created_at is never changed
- caller-supplied values are overwritten

Soft delete (every table with deleted_at):
- EF Remove() of a row is converted to an UPDATE through the Domain
  MarkDeleted(): deleted_at = UtcNow, deleted_by = current user
- the conversion keeps the EF original values (concurrency snapshot)
- the Domain delete rules still apply: aggregate children cannot be
  removed directly (only via the root), confirmed/posted records and
  ledger rows cannot be deleted, an already-deleted row cannot be
  deleted again (all → DomainException)
- a Domain soft delete (MarkDeleted / root.RemoveItem) keeps the
  deleted_by / deleted_at passed by the Application
- soft-deleting a root does not soft-delete its children, and EF
  cascade fix-up is deferred to SaveChanges so tracked dependents' FKs
  are never nulled by a Remove()
- deleted_by = users.id from the JWT `sub` claim; NULL when no user is
  authenticated (background/system work); no system user id is invented

Query filters: every table with deleted_at is filtered by
deleted_at IS NULL; IgnoreQueryFilters() is the explicit escape hatch for
history/audit/admin reads. A required-navigation Include to a
soft-deleted principal hides the dependent row too.

audit_logs: append-only; an update or delete through EF is rejected.

Optimistic concurrency — exactly the four tables with a version column
(inventory_lot_balances, orders, farmer_credit_profiles, debt_accounts):
- insert: version = 0
- every persisted update of that row (including a soft delete):
  version = original version + 1; the UPDATE is checked against the
  original version → a conflicting write fails with
  DbUpdateConcurrencyException (no automatic retry)
- no change → no increment
- a change only to child rows does not increment the root's version

Bulk APIs bypass the interceptors (no timestamps, soft delete, version or
audit): ExecuteDelete / ExecuteDeleteAsync are forbidden for business
tables; ExecuteUpdate / ExecuteUpdateAsync are forbidden for normal
business mutations unless explicitly reviewed.
```

# XXXVI. DYNAMIC PERMISSIONS (2026-10-09, user-requested extension)

The previous 71-table model gains three tables (74 total). Primary role codes remain unchanged. `roles` and
`store_members` gain `version bigint NOT NULL DEFAULT 0`, optimistic concurrency per §35.15; permission changes
explicitly mark the parent modified so child-only writes increment its version.

## 36.1 `permissions`

`id uuid PK DEFAULT gen_random_uuid()`, `code varchar(120) NOT NULL UNIQUE`, `module varchar(50) NOT NULL`,
`name varchar(150) NOT NULL`, `is_delegable boolean NOT NULL`, `is_active boolean NOT NULL DEFAULT true`.
Reviewed, immutable machine-code catalog, seeded with deterministic ids. No soft deletion or client-created codes;
retirement uses is_active. Code syntax: `MODULE.OPERATION` (UPPER_SNAKE). Index `(module, is_active)`.

## 36.2 `role_permissions`

`id uuid PK DEFAULT gen_random_uuid()`, `role_id uuid NOT NULL FK roles.id RESTRICT`,
`permission_id uuid NOT NULL FK permissions.id RESTRICT`, `is_granted boolean NOT NULL`,
`created_at timestamptz NOT NULL`, `updated_at timestamptz NOT NULL`.
UNIQUE `(role_id, permission_id)`; permission_id lookup index. Revoke by is_granted=false, retain the row. Parent
role version covers concurrent edits. Seed initial grants only for absent pairs; seeding never overwrites configuration.

## 36.3 `store_member_permissions`

`id uuid PK DEFAULT gen_random_uuid()`, `store_member_id uuid NOT NULL FK store_members.id RESTRICT`,
`permission_id uuid NOT NULL FK permissions.id RESTRICT`, `is_granted boolean NULL`,
`created_at timestamptz NOT NULL`, `updated_at timestamptz NOT NULL`.
UNIQUE `(store_member_id, permission_id)`; permission_id lookup index. An explicit override wins over the role
default (absence inherits). Store identity is derived from store_member_id, never a duplicated/client-supplied store_id.
No hard deletes; changing an override preserves the row and audits the change. Parent member version covers edits.

User-requested Permission Management extension (2026-10-20): `is_granted = true` means explicit Allow,
`false` means explicit Deny, and `NULL` semantically resets the row to live Role inheritance. An absent row
also inherits. Reset retains the original row/id and audit history; it does not copy today's Role grant into
an explicit override. Existing non-null grants/denies are preserved by a nullable-column migration.
Role permission rows remain non-nullable. Reset is subject to the same delegable authority, active-store,
target-role, advisory-lock, expected-version and audit checks as grant/deny.

## 36.4 Authority and transaction safety

Admin role retains all active catalog permissions; cannot be edited through permission APIs. Only Admin edits role
defaults within the role's reviewed catalog ceiling. Owner manages active Sales Staff in its active store, never
self/other roles. Member grants/denies are limited to delegable codes the actor currently holds. Effective Sale
permissions are capped by current Owner-role defaults. Each permission configuration transaction acquires the same
PostgreSQL transaction advisory lock before re-checking authority, then writes permissions + parent version + audit
with one SaveChanges/commit. An old role/member version fails with 409. Authorization reads current rows on each
request; permissions are not cached in JWT. Existing store/ownership/financial invariants remain mandatory.

# XXXVII. EVENT-DRIVEN REALTIME (2026-10-27, user-requested extension)

The model gains `realtime_outbox` (75 tables total). This is durable transport metadata, not a business ledger.
It uses UUID id, timestamptz created_at/updated_at/available_at/processed_at, standard soft deletion,
`topic varchar(30)`, `scope varchar(20)`, `subject_id uuid`, `transaction_id bigint`, `attempts integer >= 0`,
`last_error_code varchar(100) NULL`. No business amounts, user content, token or AI probability is stored.
Unique `(transaction_id, topic, scope, subject_id)` coalesces each transaction's changes by audience;
partial index `(available_at, id) WHERE processed_at IS NULL AND deleted_at IS NULL` supports bounded recovery.
Only `deleted_by` references users (NoAction). Subject ids are routing metadata, deliberately without a polymorphic FK.

Reviewed migration `EventDrivenRealtime` adds AFTER INSERT/UPDATE triggers to notifications, permission/security,
inventory and diagnosis tables. They insert outbox rows in the original transaction. `pg_notify` wakes a dedicated
BackgroundService only after commit; rollback produces neither durable work nor an observable notification.
Existing `notification_outbox` and notification deduplication keys are preserved. Historical posted movements and
completed diagnosis cases are queued once during migration, replacing periodic domain-table scans.

Workers claim due rows with FOR UPDATE SKIP LOCKED, retry exponentially (cap 1 hour), and atomically mark completion
with PostgreSQL fan-out NOTIFY. Every API instance LISTENs and sends SignalR invalidations to its own sockets.
NOTIFY is a wake-up/fan-out hint, never the durable source of truth. Listener recovery and client reconnect trigger
REST snapshot resynchronization. No automatic schema deployment or seeding; deploy the reviewed migration first.


## Exchange extension (2026-11-25)

Contract: api-flows/EXCHANGES.md. Two additive tables; no changes to original orders/invoices.
- sales_exchanges: standard soft-delete/audit columns, store_id FK stores, order_id FK orders,
  sales_return_id unique FK sales_returns, farmer_profile_id nullable FK farmer_profiles,
  requested_by FK users, request_key uuid, request_hash varchar(64), reason varchar(1000),
  status varchar(30), replacement_amount numeric(18,2), difference nullable numeric(18,2),
  replacement_order_id nullable unique FK orders, settlement_reference varchar(200), completed_at nullable.
  Unique (store_id, requested_by, request_key), index (store_id,status,created_at); completion CHECK ties
  COMPLETED to settlement/reference/replacement order. Replacement order cannot be original order.
- exchange_items: standard soft-delete/audit columns, exchange_id FK sales_exchanges,
  store_product_id FK store_products, product_packaging_id FK product_packagings, quantity/base_quantity bigint >0,
  product_name varchar(255), packaging_name varchar(100), unit_price/line_total numeric(18,2).
  Unique(exchange_id,store_product_id,product_packaging_id); line_total = unit_price * quantity.
All FKs Restrict. History uses existing audit_logs (entity_type EXCHANGE).
PaymentMethod and RefundMethod add EXCHANGE_CREDIT, reserved for exchange settlement, excluded from cashflow.
Quantity exclusion and return provenance reuse sales_returns/sales_return_items and original-order row locks.
Exchange at home (2026-12-02, api-flows/EXCHANGES.md "exchange at home"), migration `ExchangeAtHome`, appends to
sales_exchanges: `method` varchar(20) NOT NULL DEFAULT 'IN_STORE'; `refund_method` varchar(30) NULL;
`refund_bank_name` varchar(100) NULL; `refund_bank_account_number` varchar(30) NULL; `refund_bank_account_holder`
varchar(150) NULL. CHECKs: method IN ('IN_STORE','AT_HOME'); refund_method NULL or IN ('CASH_ON_DELIVERY',
'BANK_TRANSFER'); method = 'IN_STORE' ⇒ refund_method NULL; the three bank columns are all set exactly when
refund_method = 'BANK_TRANSFER'. Existing rows stay IN_STORE. AT_HOME keeps its address and pickups on the exchange's
return (sales_returns collection columns, sales_return_pickups), its delivery on the replacement order (orders,
deliveries) and its money on payments / refunds; no other table changes. Bank details are personal data: returned only
in exchange detail to the owning Farmer and staff with EXCHANGES.READ, never logged.
One-trip exchange and settlement by the original payment (2026-12-07, api-flows/EXCHANGES.md), migration
`ExchangeOneTrip`, appends to sales_exchanges: `one_trip` boolean NOT NULL DEFAULT false; `original_settlement`
varchar(20) NULL (CHECK IN ('CREDIT','ONLINE','CASH')); `payment_due_at` / `payment_reminded_at` timestamptz NULL;
`door_decided_by` uuid NULL FK users (NoAction); `door_failure_reason` varchar(1000) NULL; `door_proof_url` varchar(1000)
NULL. CHECKs: one_trip ⇒ method = 'AT_HOME'; door_failure_reason / door_proof_url set only on a REJECTED one-trip exchange
with door_decided_by; the completion CHECK lets a not-yet-completed one-trip exchange hold replacement_order_id. Existing
rows stay two-trip with original_settlement NULL (earlier rules). No other table changes.

## Automatic debt SMS extension (2026-11-25)

`debt_sms_outbox` is an additive durable delivery queue, separate from the in-app `notifications` table and the
manual `debt_follow_ups` history. It has the standard id and audit/soft-delete columns, `debt_account_id` (Restrict FK),
`deduplication_key` (varchar 200, unique; one row per Farmer and N1–N5 milestone), `phone_number` (varchar 20),
`message` (varchar 500), milestone, due date, optional collection season, `available_at`, nullable `sent_at` and
`cancelled_at`, nonnegative `attempts`, and nullable `last_error_code` (varchar 100). A partial index on
`available_at` for pending, undeleted rows supports the worker. The worker cancels a reminder if its debt group is
paid or disputed, refreshes the amount before dispatch, and retries gateway
failures with bounded exponential delay. Migration `DebtSmsOutbox` adds only this table.


## Financial write operation replay — 2026-12-08 remediation

`financial_write_operations`: UUID primary key; store_id and actor_id restricted foreign keys; operation varchar(32), request_key UUID, request_hash varchar(64), result_id UUID, optional related_result_id UUID, recorded_at timestamptz. Unique (store_id, operation, request_key). Immutable operation markers commit with the owning financial transaction. Result UUID is polymorphic (Payment or DebtEntry); historical rows are not backfilled or changed.

Bank transfer remediation: payments.bank_transaction_code nullable varchar(150), normalized trimmed uppercase for new explicit bank codes; unique (store_id, bank_transaction_code) WHERE bank_transaction_code IS NOT NULL. Legacy free-text reference is untouched; rejected receipts retain codes; a receipt reversed as a mistake (2026-12-30) releases its code into its note.


## Currency write safety and Local correction — 2026-12-14

The current user acceptance criteria supersede the earlier two-decimal transaction input rule.
`20261214153000_WholeDongWriteSafety` adds write guards only; it does not alter numeric types,
rewrite snapshots, round history or delete records. Money columns are numeric(18,2), plus
advisory estimated_amount numeric(14,2); internal numeric(20,6), ratios and coordinates are excluded.
Existing fractional monetary values may receive unrelated metadata/status updates, but a new
or changed monetary value must be whole VND. This is prospective enforcement, not a claim that
all legacy rows comply with the new policy.

`20261215090000_ExactClientMoneyWriteSafety` additionally limits new or changed transaction
amounts to an absolute value of 9,007,199,254,740,991 VND, the exact integer range shared
by JavaScript and Dart web clients. It preserves unchanged historical values, physical
numeric scales and six-decimal internal costs. Read-only historical invoice filters retain
the full database range. Its Down migration restores the previous whole-VND guard;
neither direction rewrites financial history.

The Local COD repair scripts under `scripts/currency/` are narrowly scoped to the confirmed
DL-20261210-0025 receipt (actual cash 1,200,000 VND, confirmed by the user). They validate exact
original values, hold row locks, append four before/after audit entries, preserve transaction IDs,
and provide a guarded rollback. They refuse any database except `currency_current_local`.
Dev/Supabase deployment and data correction require a separate explicit approval.


### Local credit schema supplement, 18 December 2026

ZeroFreeMonths relaxes ck_credit_tiers_interest_free_months to 0–3 and keeps the database default 1. ConfigurableCreditSchedule adds nullable jsonb store_debt_policies.schedule_rules and orders.accepted_schedule (CutoffDay, MinimumPrincipal, AllowedMonths in ascending comma-separated form), plus nullable uuid orders.accepted_tier_id as a historical identifier. Legacy null rules resolve to day 20, 100000 VND and 2/3/6/9/12 months. No backfill. Rollback refuses populated snapshots. See [audit](../audits/credit-20261218.md).

The optional Limits member in both schedule JSON objects contains MaxMoves, MaxAddedMonths and MaxTotalMonths. Existing rows without Limits have no additional monthly extension cap. No normalization or update of legacy rows is needed.

### Credit extension history (2026-12-19)

Migration `PreserveInterestBreaks` adds nullable `date[]` column
`debt_entries.exempt_month_starts`. Each date is the first day of a monthly
interest period excluded by a prior free extension. The current trailing cap
remains in `interest_ends_on`. Null means there are no recorded closed gaps.
The migration does not accrue interest or rewrite the ledger.
See [credit flow](api-flows/FLOW_3_CREDIT_DEBT.md).
