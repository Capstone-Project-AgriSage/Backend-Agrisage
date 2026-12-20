# Tệp thuộc đợt sửa công nợ 18/12/2026

## Backend-Agrisage

- docs/agent/context/BUSINESS_RULES.md
- docs/agent/context/DECISIONS.md
- docs/diagrams/swimlanes/compatible/wf-05-order-confirmation.mmd
- docs/diagrams/swimlanes/native/wf-05-order-confirmation.mmd
- docs/reference/DATABASE_DESIGN.md
- docs/reference/api-flows/FLOW_2_ONLINE_ORDER_DELIVERY.md
- docs/reference/api-flows/FLOW_3_CREDIT_DEBT.md
- src/AgriSage.Application/Features/Credit/CreditPlans.cs
- src/AgriSage.Application/Features/Credit/CustomerCreditContracts.cs
- src/AgriSage.Application/Features/Debt/DebtContracts.cs
- src/AgriSage.Application/Features/Debt/DebtPolicyContracts.cs
- src/AgriSage.Application/Features/Debt/DebtPolicyService.cs
- src/AgriSage.Application/Features/Debt/DebtService.cs
- src/AgriSage.Domain/Features/Credit/Entities/CreditTier.cs
- src/AgriSage.Domain/Features/Debt/CreditInterest.cs
- src/AgriSage.Domain/Features/Debt/CreditTerms.cs
- src/AgriSage.Domain/Features/Debt/Entities/DebtEntry.cs
- src/AgriSage.Domain/Features/Debt/Entities/StoreDebtPolicy.cs
- src/AgriSage.Domain/Features/Orders/Entities/Order.cs
- src/AgriSage.Infrastructure/Persistence/Configurations/Credit/CreditTierConfiguration.cs
- src/AgriSage.Infrastructure/Persistence/Configurations/Debt/StoreDebtPolicyConfiguration.cs
- src/AgriSage.Infrastructure/Persistence/Configurations/Orders/OrderConfiguration.cs
- src/AgriSage.Infrastructure/Persistence/Migrations/AgriSageDbContextModelSnapshot.cs
- src/AgriSage.Infrastructure/Persistence/Seed/DebtDemoSeeder.cs
- tests/AgriSage.IntegrationTests/Infrastructure/Debt/CreditPlanOrderDatabaseTests.cs
- tests/AgriSage.IntegrationTests/Infrastructure/Debt/CreditPlanReviewDatabaseTests.cs
- tests/AgriSage.IntegrationTests/Infrastructure/Debt/DebtPolicyDatabaseTests.cs
- tests/AgriSage.IntegrationTests/Infrastructure/Persistence/InitialCreateMigrationTests.cs
- tests/AgriSage.UnitTests/Application/Credit/CreditInterestPolicyValidatorTests.cs
- tests/AgriSage.UnitTests/Domain/Features/Debt/CreditInterestTests.cs
- docs/audits/credit-20261218.md
- docs/audits/credit-files-20261218.md
- scripts/debt/reconcile-local.sql
- src/AgriSage.Domain/Features/Debt/CreditScheduleRules.cs
- src/AgriSage.Infrastructure/Persistence/Migrations/20261218120000_ZeroFreeMonths.cs
- src/AgriSage.Infrastructure/Persistence/Migrations/20261218162311_ConfigurableCreditSchedule.Designer.cs
- src/AgriSage.Infrastructure/Persistence/Migrations/20261218162311_ConfigurableCreditSchedule.cs

## Management-Webs

- src/api/creditPlansApi.ts
- src/api/debtApi.ts
- src/api/debtPolicyApi.ts
- src/features/admin/credit-config/CreditConfigPage.tsx
- src/features/admin/system/auditLogPresentation.ts
- src/features/debts/CollectCashModal.tsx
- src/features/debts/DebtPolicyPage.tsx
- src/features/sales/counter-sales/CreditPlanPicker.tsx
- src/features/sales/counter-sales/CustomerSection.tsx
- src/utils/creditLabels.ts
- artifacts/local-credit/cash/farmer.png
- artifacts/local-credit/cash/policy.png
- artifacts/local-credit/cash/pos.png
- artifacts/local-credit/cash/preview.png
- artifacts/local-credit/month/farmer.png
- artifacts/local-credit/month/policy.png
- artifacts/local-credit/month/pos.png
- artifacts/local-credit/month/terms.png
- artifacts/local-credit/sale/farmer.png
- artifacts/local-credit/sale/policy.png
- artifacts/local-credit/sale/pos.png
- artifacts/local-credit/sale/saved-policy.png
- artifacts/local-credit/sale/terms.png
- artifacts/local-credit/season/farmer.png
- artifacts/local-credit/season/policy.png
- artifacts/local-credit/season/pos.png
- artifacts/local-credit/season/terms.png
- scripts/test-local-credit.mjs

## Farmer-Web

- src/api/types.ts
- src/features/checkout/components/CreditPlanPicker.tsx
- src/features/debt/RepayModal.tsx
- src/features/debt/debtLabels.ts

## Farmer-Mobile

- lib/features/debt/data/debt_models.dart
- lib/features/debt/screens/debt_repay_screen.dart
- lib/features/orders/data/credit_plan.dart
- lib/features/orders/widgets/credit_plan_picker.dart
- lib/features/products/screens/order_confirm_screen.dart
- test/features/orders/checkout_screen_test.dart
- tool/local/debt_host_test.dart
