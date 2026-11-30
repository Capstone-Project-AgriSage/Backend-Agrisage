# Database Map — Agent Context

Authoritative source: `docs/reference/DATABASE_DESIGN.md`.

Do not implement fields/FK/constraints from this summary alone.
Use it to locate the correct domain, then open the exact authoritative table section.

## 67 Tables

### Authentication & Store — 1–6
1. roles
2. users
3. farmer_profiles
4. user_addresses
5. stores
6. store_members

### Customer — 7–8
7. customer_groups
8. customer_group_assignments

### Catalog — 9–17
9. categories
10. brands
11. products
12. units
13. product_packagings
14. active_ingredients
15. product_active_ingredients
16. store_products
17. product_reviews

### Pricing — 18–20
18. price_lists
19. price_list_items
20. customer_group_price_lists

### Receiving — 21–23
21. suppliers
22. goods_receipts
23. goods_receipt_items

### Inventory — 24–31
24. inventory_lots
25. inventory_lot_balances
26. stock_movements
27. stock_movement_items
28. stocktakes
29. stocktake_items
30. inventory_reservations
31. inventory_reservation_items

### Sales / Payment — 32–37
32. carts
33. cart_items
34. orders
35. order_items
36. payments
37. payment_allocations

### Delivery — 38–43
38. deliveries
39. delivery_items
40. delivery_item_lot_allocations
41. delivery_attempts
42. delivery_attempt_items
43. delivery_incidents

### Credit — 44–47
44. credit_tiers
45. farmer_credit_profiles
46. credit_limit_histories
47. credit_reservations

### Accounts Receivable / Debt — 48–51
48. debt_accounts
49. debt_entries
50. debt_entry_actions
51. debt_transactions

### Return / Refund — 52–54
52. sales_returns
53. sales_return_items
54. refunds

### AI Diagnosis — 55–63
55. diseases
56. disease_treatments
57. ai_models
58. ai_policy_configs
59. diagnosis_cases
60. diagnosis_images
61. ai_inferences
62. agent_reviews
63. recommendation_items

### Content / System — 64–67
64. articles
65. contact_requests
66. notifications
67. audit_logs

### Added after the 67-table baseline (debt by crop season, 2026-11-03) — see `DATABASE_DESIGN.md` §35.23
- `crop_seasons` — a Store's consecutive crop seasons (order window, harvest, grace days, payment due date; optional link to a warehouse season; frozen summary when closed).
- `store_debt_policies` — one row per Store: grace days, reminder offsets, rollover limits, term cap, `reminders_start_date`.
- New columns: `debt_entries` (`origin_crop_season_id`, `collection_crop_season_id`, `original_due_date`, `rollover_count`, `due_basis`), `debt_entry_actions` (`old_crop_season_id`, `new_crop_season_id`, `reason_code`, action `ROLLOVER`), `orders` (`crop_season_id`, credit orders only).
- The model has more tables than the baseline (82 in total at this date, from several flows); this file lists the 67 baseline tables plus the section above.

### Added after the baseline (debt follow-ups, 2026-11-25) — see `DATABASE_DESIGN.md` §35.24
- `debt_follow_ups` — one row per manual reminder of a customer made outside the system (channel, outcome, optional promise to
  pay, balance and overdue amount at contact). Append-only; it changes nothing else.

### Added after the baseline (automatic debt SMS, 2026-11-25)
- `debt_sms_outbox` — one durable delivery row per Farmer debt reminder milestone, with phone and text snapshot,
  retry schedule and sent timestamp. Separate from the manual follow-up log.

### Added after the baseline (seasonal product suggestions, 2026-11-25) — see `DATABASE_DESIGN.md` §35.25
- `inventory_seasonal_suggestion_runs` — one row per upcoming crop season the hourly reminder prepared a suggestion for
  (one per schedule key), with the history window and the candidate data it read.
- `inventory_seasonal_suggestion_items` — the ranked products of a run (carried by the Store or not), reason, evidence
  and suggested target, all written by the server. Nothing here changes stock, rules or store products.

### Added after the baseline (live delivery location, 2026-11-27) — see `DATABASE_DESIGN.md` §35.26
- `delivery_location_points` — the driver's positions during an IN_PROGRESS delivery attempt (latitude, longitude,
  accuracy, recorded time), one route per attempt. Append-only; it changes nothing else.

### Added after the baseline (simulated SMS kept for the Admin, 2026-11-30) — see `DATABASE_DESIGN.md` §35.27
- `simulated_sms_messages` — every SMS the simulated provider "sent" (phone, purpose, code, text, time), read by the Admin in
  "Tin nhắn hệ thống". Append-only; real SMS writes nothing here.

### Added after the baseline (return pickup by delivery staff, 2026-12-01) — see `DATABASE_DESIGN.md` §35.28
- `sales_return_pickups` — each time a driver is sent to collect returned goods: driver, contact and address snapshot,
  appointment, status ASSIGNED | PICKED_UP (photo) | FAILED | CANCELLED; at most one open per return.
- `sales_returns.receive_method` (CUSTOMER_DROP_OFF | STORE_PICKUP) and `sales_returns.pickup_address_id` (the Farmer's
  chosen address).

## Global DB Conventions

```text
PK                   → UUID
business timestamps  → timestamptz
business dates       → date
money                 → numeric(18,2)
internal unit cost    → numeric(20,6)
inventory quantities → bigint
status                → varchar + app enum/check
soft delete           → deleted_at + deleted_by where applicable
```

## Hot Sections in DATABASE_DESIGN.md

Use heading search rather than reading the full file:

```text
GLOBAL DATABASE CONVENTIONS
INVENTORY POSTING RULES
WEIGHTED AVERAGE COST RULE
END-TO-END ORDER → CREDIT → DELIVERY → DEBT FLOW
DELIVERY + INVENTORY ATOMIC POSTING
PICKUP AT STORE
CREDIT EXPOSURE RULE
RETURN / REFUND POSTING FLOW
FINAL CORE BUSINESS FLOWS
IMPORTANT DATABASE INVARIANTS
35.23 DEBT BY CROP SEASON (crop_seasons, store_debt_policies)
MIGRATION-CANDIDATE RELATIONSHIP / FK POLICY
MIGRATION-CANDIDATE INDEX PLAN
RULES ENFORCED IN APPLICATION / DOMAIN LAYER
```

## Schema Implementation Rule

```text
Design
→ Entity
→ IEntityTypeConfiguration
→ Migration
→ review
→ Supabase
```

Never infer a column/FK/index from a stale summary when exact DB design is available.
