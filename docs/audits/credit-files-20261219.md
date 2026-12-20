# Tệp công nợ đang thay đổi ngày 19/12/2026

Gồm công việc tiếp nối ngày 18/12 và thay đổi hiện tại. Loại các thay đổi ngoài module đã có sẵn. Log và bản sao Local nằm ngoài danh sách.

## Backend-Agrisage

- docs/agent/context/BUSINESS_RULES.md
- docs/agent/context/DECISIONS.md
- docs/audits/credit-20261218.md
- docs/audits/credit-evidence-20261219.csv
- docs/audits/credit-files-20261218.md
- docs/audits/credit-files-20261219.md
- docs/audits/credit-release-20261219.md
- docs/diagrams/swimlanes/compatible/wf-05-order-confirmation.mmd
- docs/diagrams/swimlanes/native/wf-05-order-confirmation.mmd
- docs/reference/DATABASE_DESIGN.md
- docs/reference/api-flows/FLOW_2_ONLINE_ORDER_DELIVERY.md
- docs/reference/api-flows/FLOW_3_CREDIT_DEBT.md
- scripts/debt/check-local-reports.py
- scripts/debt/reconcile-local.sql
- src/AgriSage.Api/Features/Debt/DebtController.cs
- src/AgriSage.Api/Features/Debt/MeDebtController.cs
- src/AgriSage.Application/Features/Credit/CreditPlans.cs
- src/AgriSage.Application/Features/Credit/CustomerCreditContracts.cs
- src/AgriSage.Application/Features/Debt/DebtContracts.cs
- src/AgriSage.Application/Features/Debt/DebtPolicyContracts.cs
- src/AgriSage.Application/Features/Debt/DebtPolicyService.cs
- src/AgriSage.Application/Features/Debt/DebtRepaymentPosting.cs
- src/AgriSage.Application/Features/Debt/DebtService.cs
- src/AgriSage.Domain/Features/Credit/Entities/CreditTier.cs
- src/AgriSage.Domain/Features/Debt/CreditInterest.cs
- src/AgriSage.Domain/Features/Debt/CreditScheduleRules.cs
- src/AgriSage.Domain/Features/Debt/CreditTerms.cs
- src/AgriSage.Domain/Features/Debt/Entities/DebtAccount.cs
- src/AgriSage.Domain/Features/Debt/Entities/DebtEntry.cs
- src/AgriSage.Domain/Features/Debt/Entities/StoreDebtPolicy.cs
- src/AgriSage.Domain/Features/Orders/Entities/Order.cs
- src/AgriSage.Infrastructure/Persistence/Configurations/Credit/CreditTierConfiguration.cs
- src/AgriSage.Infrastructure/Persistence/Configurations/Debt/StoreDebtPolicyConfiguration.cs
- src/AgriSage.Infrastructure/Persistence/Configurations/Orders/OrderConfiguration.cs
- src/AgriSage.Infrastructure/Persistence/Migrations/20261218120000_ZeroFreeMonths.cs
- src/AgriSage.Infrastructure/Persistence/Migrations/20261218162311_ConfigurableCreditSchedule.Designer.cs
- src/AgriSage.Infrastructure/Persistence/Migrations/20261218162311_ConfigurableCreditSchedule.cs
- src/AgriSage.Infrastructure/Persistence/Migrations/20261218170606_PreserveInterestBreaks.Designer.cs
- src/AgriSage.Infrastructure/Persistence/Migrations/20261218170606_PreserveInterestBreaks.cs
- src/AgriSage.Infrastructure/Persistence/Migrations/AgriSageDbContextModelSnapshot.cs
- src/AgriSage.Infrastructure/Persistence/Seed/DebtDemoSeeder.cs
- tests/AgriSage.IntegrationTests/Infrastructure/Debt/CreditPlanDatabaseTests.cs
- tests/AgriSage.IntegrationTests/Infrastructure/Debt/CreditPlanOrderDatabaseTests.cs
- tests/AgriSage.IntegrationTests/Infrastructure/Debt/CreditPlanReviewDatabaseTests.cs
- tests/AgriSage.IntegrationTests/Infrastructure/Debt/DebtPolicyDatabaseTests.cs
- tests/AgriSage.IntegrationTests/Infrastructure/Persistence/InitialCreateMigrationTests.cs
- tests/AgriSage.UnitTests/Application/Credit/CreditInterestPolicyValidatorTests.cs
- tests/AgriSage.UnitTests/Domain/Features/Debt/CreditInterestTests.cs

## Management-Webs

- artifacts/local-credit/cash/farmer.png
- artifacts/local-credit/cash/policy.png
- artifacts/local-credit/cash/pos.png
- artifacts/local-credit/cash/preview.png
- artifacts/local-credit/month/farmer.png
- artifacts/local-credit/month/policy.png
- artifacts/local-credit/month/pos.png
- artifacts/local-credit/month/terms.png
- artifacts/local-credit/returned/dashboard.png
- artifacts/local-credit/returned/joint.png
- artifacts/local-credit/returned/manual.png
- artifacts/local-credit/returned/policy.png
- artifacts/local-credit/sale/farmer.png
- artifacts/local-credit/sale/policy.png
- artifacts/local-credit/sale/pos.png
- artifacts/local-credit/sale/saved-policy.png
- artifacts/local-credit/sale/terms.png
- artifacts/local-credit/season/farmer.png
- artifacts/local-credit/season/policy.png
- artifacts/local-credit/season/pos.png
- artifacts/local-credit/season/terms.png
- scripts/test-debt-workspace.mjs
- scripts/test-local-credit.mjs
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

## Farmer-Web

- src/api/debtApi.ts
- src/api/types.ts
- src/features/checkout/components/CreditPlanPicker.tsx
- src/features/debt/RepayModal.tsx
- src/features/debt/debtLabels.ts

## Farmer-Mobile

- integration_test/local_credit_test.dart
- lib/features/debt/data/debt_models.dart
- lib/features/debt/data/debt_repository.dart
- lib/features/debt/providers/debt_providers.dart
- lib/features/debt/screens/debt_repay_screen.dart
- lib/features/orders/data/credit_plan.dart
- lib/features/orders/widgets/credit_plan_picker.dart
- lib/features/products/screens/order_confirm_screen.dart
- test/features/debt/debt_screens_test.dart
- test/features/orders/checkout_screen_test.dart
- test/helpers/debt_fakes.dart
- test/live/orders_live_test.dart
- tool/local/debt_host_test.dart
