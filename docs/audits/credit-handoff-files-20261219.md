# Thay đổi chưa commit và phạm vi review

Danh sách theo git status, gồm file mới. Một số tệp dùng chung có thay đổi từ trước. Danh sách này không phải danh sách để đưa toàn bộ vào Git. Ảnh và log thử nghiệm nằm ngoài repository.

## Backend-Agrisage

- docs/FE_GUIDE_FLOW_3.md
- docs/agent/context/BUSINESS_RULES.md
- docs/agent/context/DECISIONS.md
- docs/audits/credit-20261218.md
- docs/audits/credit-evidence-20261219.csv
- docs/audits/credit-files-20261218.md
- docs/audits/credit-files-20261219.md
- docs/audits/credit-final-20261219.md
- docs/audits/credit-handoff-dev-20261219.md
- docs/audits/credit-handoff-e2e-20261219.md
- docs/audits/credit-handoff-files-20261219.md
- docs/audits/credit-proposals-20261219.md
- docs/audits/credit-release-20261219.md
- docs/diagrams/swimlanes/compatible/wf-05-order-confirmation.mmd
- docs/diagrams/swimlanes/native/wf-05-order-confirmation.mmd
- docs/reference/DATABASE_DESIGN.md
- docs/reference/api-flows/FLOW_2_ONLINE_ORDER_DELIVERY.md
- docs/reference/api-flows/FLOW_3_CREDIT_DEBT.md
- scripts/debt/check-local-reports.py
- scripts/debt/loopback-storage.py
- scripts/debt/reconcile-local.sql
- src/AgriSage.Api/Authorization/PermissionEndpointMap.cs
- src/AgriSage.Api/Features/Debt/DebtController.cs
- src/AgriSage.Api/Features/Debt/MeDebtController.cs
- src/AgriSage.Api/Features/Reports/FinancialStatementsController.cs
- src/AgriSage.Api/Program.cs
- src/AgriSage.Application/DependencyInjection.cs
- src/AgriSage.Application/Features/Credit/CreditPlans.cs
- src/AgriSage.Application/Features/Credit/CustomerCreditContracts.cs
- src/AgriSage.Application/Features/Debt/DebtContracts.cs
- src/AgriSage.Application/Features/Debt/DebtPolicyContracts.cs
- src/AgriSage.Application/Features/Debt/DebtPolicyService.cs
- src/AgriSage.Application/Features/Debt/DebtRepaymentPosting.cs
- src/AgriSage.Application/Features/Debt/DebtService.cs
- src/AgriSage.Application/Features/Reports/FinancialStatement.cs
- src/AgriSage.Application/Features/Reports/SalesReportContracts.cs
- src/AgriSage.Application/Features/Reports/SalesReportService.cs
- src/AgriSage.Application/Features/Returns/SalesReturnContracts.cs
- src/AgriSage.Application/Features/Returns/SalesReturnQueries.cs
- src/AgriSage.Application/Features/Returns/SalesReturnService.cs
- src/AgriSage.Domain/Features/Credit/Entities/CreditTier.cs
- src/AgriSage.Domain/Features/Debt/CreditInterest.cs
- src/AgriSage.Domain/Features/Debt/CreditScheduleRules.cs
- src/AgriSage.Domain/Features/Debt/CreditTerms.cs
- src/AgriSage.Domain/Features/Debt/Entities/DebtAccount.cs
- src/AgriSage.Domain/Features/Debt/Entities/DebtEntry.cs
- src/AgriSage.Domain/Features/Debt/Entities/StoreDebtPolicy.cs
- src/AgriSage.Domain/Features/Orders/Entities/Order.cs
- src/AgriSage.Infrastructure/DependencyInjection.cs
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
- src/AgriSage.Infrastructure/Spreadsheets/FinancialWorkbook.cs
- src/AgriSage.Infrastructure/Storage/StorageOptions.cs
- tests/AgriSage.IntegrationTests/Infrastructure/Debt/CreditPlanDatabaseTests.cs
- tests/AgriSage.IntegrationTests/Infrastructure/Debt/CreditPlanOrderDatabaseTests.cs
- tests/AgriSage.IntegrationTests/Infrastructure/Debt/CreditPlanReviewDatabaseTests.cs
- tests/AgriSage.IntegrationTests/Infrastructure/Debt/DebtPolicyDatabaseTests.cs
- tests/AgriSage.IntegrationTests/Infrastructure/Persistence/InitialCreateMigrationTests.cs
- tests/AgriSage.IntegrationTests/Infrastructure/Returns/SalesReturnDatabaseTests.cs
- tests/AgriSage.UnitTests/Application/Credit/CreditInterestPolicyValidatorTests.cs
- tests/AgriSage.UnitTests/Domain/Features/Debt/CreditInterestTests.cs

## Management-Webs

- scripts/test-debt-workspace.mjs
- scripts/test-local-credit.mjs
- src/api/creditPlansApi.ts
- src/api/debtApi.ts
- src/api/debtPolicyApi.ts
- src/api/returnsApi.ts
- src/features/admin/credit-config/CreditConfigPage.tsx
- src/features/admin/system/auditLogPresentation.ts
- src/features/agent/dashboard/OrderDashboard.tsx
- src/features/agent/debts/DebtReportsPage.tsx
- src/features/agent/reports/FinancialExport.tsx
- src/features/agent/returns/ReturnCollectionPanel.tsx
- src/features/agent/returns/ReturnDetailPage.tsx
- src/features/debts/CollectCashModal.tsx
- src/features/debts/DebtPolicyPage.tsx
- src/features/sales/counter-sales/CreditPlanPicker.tsx
- src/features/sales/counter-sales/CustomerSection.tsx
- src/utils/creditLabels.ts

## Farmer-Web

- src/api/debtApi.ts
- src/api/returnsApi.ts
- src/api/types.ts
- src/features/checkout/components/CreditPlanPicker.tsx
- src/features/debt/RepayModal.tsx
- src/features/debt/debtLabels.ts
- src/features/returns/OrderReturnPanel.tsx

## Farmer-Mobile

- integration_test/local_credit_test.dart
- integration_test/local_debt_ui_test.dart
- lib/features/debt/data/debt_models.dart
- lib/features/debt/data/debt_repository.dart
- lib/features/debt/providers/debt_providers.dart
- lib/features/debt/screens/debt_repay_screen.dart
- lib/features/orders/data/credit_plan.dart
- lib/features/orders/widgets/credit_plan_picker.dart
- lib/features/products/screens/order_confirm_screen.dart
- lib/features/returns/data/return_repository.dart
- test/features/debt/debt_screens_test.dart
- test/features/orders/checkout_screen_test.dart
- test/features/returns/return_repository_test.dart
- test/helpers/debt_fakes.dart
- test/live/orders_live_test.dart
- tool/local/debt_host_test.dart

## Thay đổi khác cần tách khi review

Giữ nguyên các thay đổi có sẵn về tiền tệ, cache, tồn kho, bảng giá, ảnh giao diện và tài liệu chung. Kiểm tra từng phần diff trước khi tạo commit. Không sử dụng ảnh lỗi visual làm dữ liệu chuẩn.

### Backend-Agrisage

- docs/audits/currency-local-completion-20261215.md
- docs/reference/BACKEND_CODING_RULES.md
- scripts/currency/README.md
- scripts/currency/digest-public-rows.sql
- scripts/currency/reconcile-reports.sql
- scripts/currency/review-history.py
- scripts/currency/verify-write-policy.sql
- src/AgriSage.Application/Features/GoodsReceipts/Import/ReceiptImportChecks.cs
- src/AgriSage.Application/Features/Inventory/PurchasePlanService.cs
- src/AgriSage.Application/Features/Inventory/ReplenishmentService.cs
- src/AgriSage.Application/Features/Invoices/InvoiceContracts.cs
- src/AgriSage.Domain/Common/CostRounding.cs
- src/AgriSage.Infrastructure/Caching/CatalogReadCache.cs
- src/AgriSage.Infrastructure/Caching/RedisOptions.cs
- src/AgriSage.Infrastructure/Persistence/Migrations/20261215090000_ExactClientMoneyWriteSafety.cs
- tests/AgriSage.IntegrationTests/Infrastructure/Caching/CatalogCacheTests.cs
- tests/AgriSage.IntegrationTests/Infrastructure/Persistence/ExactClientMoneyWriteSafetyTests.cs
- tests/AgriSage.UnitTests/Domain/WholeDongPolicyTests.cs

### Management-Webs

- src/features/agent/inventory/StockOverviewPage.tsx
- src/features/price-lists/PriceListItemsModal.tsx
- artifacts/sales-fulfillment-cod/* (9 tệp)

### Farmer-Web


### Farmer-Mobile

- test/visual/failures/* (440 tệp)
