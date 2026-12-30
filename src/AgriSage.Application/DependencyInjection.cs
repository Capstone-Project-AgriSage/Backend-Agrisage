using AgriSage.Application.Common;
using AgriSage.Application.Features.Auth.Interfaces;
using AgriSage.Application.Features.Auth.Services;
using AgriSage.Application.Features.Audit;
using AgriSage.Application.Features.Notifications;
using AgriSage.Application.Features.Carts;
using AgriSage.Application.Features.Credit;
using AgriSage.Application.Features.Customers;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Deliveries;
using AgriSage.Application.Features.Diagnosis;
using AgriSage.Application.Features.Advisory;
using AgriSage.Application.Features.Files;
using AgriSage.Application.Features.GoodsReceipts;
using AgriSage.Application.Features.GoodsReceipts.Import;
using AgriSage.Application.Features.Inventory;
using AgriSage.Application.Features.Stocktakes;
using AgriSage.Application.Features.Returns;
using AgriSage.Application.Features.Payments;
using AgriSage.Application.Features.Orders;
using AgriSage.Application.Features.Pricing;
using AgriSage.Application.Features.Reports;
using AgriSage.Application.Features.Suppliers;
using AgriSage.Application.Features.Products.Interfaces;
using AgriSage.Application.Features.Products.Services;
using AgriSage.Application.Features.Staff.Interfaces;
using AgriSage.Application.Features.Staff.Services;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace AgriSage.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        // Import validation runs after workbook and form headers have been merged by the use case.
        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly,
            filter: result => result.ValidatorType != typeof(ReceiptImportRequestValidator));
        services.AddScoped<AgriSage.Application.Features.Permissions.PermissionEvaluator>();
        services.AddScoped<AgriSage.Application.Features.Permissions.IPermissionEvaluator>(sp => sp.GetRequiredService<AgriSage.Application.Features.Permissions.PermissionEvaluator>());
        services.AddScoped<AgriSage.Application.Features.Permissions.IPermissionConfigurationService, AgriSage.Application.Features.Permissions.PermissionConfigurationService>();

        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<AgriSage.Application.Features.Notifications.ISystemMessageService, AgriSage.Application.Features.Notifications.SystemMessageService>();
        services.AddScoped<Features.Content.IArticleService, Features.Content.ArticleService>();
        services.AddScoped<Features.Content.IContactRequestService, Features.Content.ContactRequestService>();
        services.AddScoped<AuthSessionService>();
        services.AddScoped<IAuthSessionService>(sp => sp.GetRequiredService<AuthSessionService>());
        services.AddScoped<IAuthChallengeService, AuthChallengeService>();
        services.AddScoped<AuthMaintenanceService>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<NotificationWriter>();
        services.AddScoped<NotificationDispatcher>();
        services.AddScoped<OperationalAlertsService>();
        services.AddScoped<CommittedNotificationService>();
        services.AddScoped<IAuditLogService, AuditLogService>();
        services.AddScoped<PaymentReconciliationService>();
        services.AddScoped<IAdminBootstrapService, AdminBootstrapService>();
        services.AddScoped<IUserAccessValidator, UserAccessValidator>();
        services.AddScoped<IStaffService, StaffService>();
        services.AddScoped<CustomerWrites>();
        services.AddScoped<ICustomerService, CustomerService>();
        services.AddScoped<ICustomerGroupService, CustomerGroupService>();
        services.AddScoped<ICustomerCreditService, CustomerCreditService>();
        services.AddScoped<ICreditEligibilityService, CreditEligibilityService>();
        services.AddScoped<IDebtService, DebtService>();
        services.AddScoped<DebtFollowUpQueries>();
        services.AddScoped<IDebtFollowUpService, DebtFollowUpService>();
        services.AddScoped<ICropSeasonService, CropSeasonService>();
        services.AddScoped<IDebtPolicyService, DebtPolicyService>();
        services.AddScoped<IDebtReminderStartService, DebtReminderStartService>();
        services.AddScoped<DebtSmsDeliveryService>();
        services.AddScoped<IDebtRolloverService, DebtRolloverService>();
        services.AddScoped<IDebtExtensionService, DebtExtensionService>();
        services.AddScoped<ICropSeasonClosingService, CropSeasonClosingService>();
        services.AddScoped<IBankDebtPaymentService, BankDebtPaymentService>();
        services.AddScoped<IDebtStatementService, DebtStatementService>();
        services.AddScoped<DebtReceiptReversals>();
        services.AddScoped<CustomerAddresses>();
        services.AddScoped<IMyProfileService, MyProfileService>();
        services.AddScoped<CurrentFarmer>();
        services.AddScoped<ICartService, CartService>();

        services.AddScoped<ICategoryService, CategoryService>();
        services.AddScoped<IBrandService, BrandService>();
        services.AddScoped<IActiveIngredientService, ActiveIngredientService>();
        services.AddScoped<IUnitService, UnitService>();
        services.AddScoped<IProductService, ProductService>();
        services.AddScoped<IStoreProductService, StoreProductService>();
        services.AddScoped<ICatalogService, CatalogService>();
        services.AddScoped<IProductImageService, ProductImageService>();
        services.AddScoped<IDeliveryProofService, DeliveryProofService>();
        services.AddScoped<IProofPhotoUsage, DeliveryProofUsage>();

        services.AddScoped<ISupplierService, SupplierService>();
        services.AddScoped<GoodsReceiptConfirmer>();
        services.AddScoped<GoodsReceiptCorrections>();
        services.AddScoped<RejectedGoodsReturns>();
        services.AddScoped<GoodsReceiptReturns>();
        services.AddScoped<GoodsReceiptService>();
        services.AddScoped<IGoodsReceiptService>(provider => provider.GetRequiredService<GoodsReceiptService>());
        services.AddScoped<IGoodsReceiptImportService, GoodsReceiptImportService>();
        services.AddScoped<IInventoryService, InventoryService>();
        services.AddScoped<LotPackagingService>();
        services.AddScoped<CounterDiscountPolicy>();
        services.AddScoped<InventoryPlanningData>();
        services.AddScoped<IReplenishmentService, ReplenishmentService>();
        services.AddScoped<PurchasePlanService>();
        services.AddScoped<ISeasonalRuleService, SeasonalRuleService>();
        // F4.7 seasonal product suggestions (data only; prepared by the reminder).
        services.AddScoped<SeasonalSuggestionCandidates>();
        services.AddScoped<SeasonalSuggestionGenerator>();
        services.AddScoped<ISeasonalSuggestionService, SeasonalSuggestionService>();
        services.AddScoped<SeasonalSuggestionReminder>();
        services.AddScoped<IInventoryPlanningReportService, InventoryPlanningReportService>();
        services.AddScoped<StockAdjustmentPosting>();
        services.AddScoped<IStockAdjustmentService, StockAdjustmentService>();
        services.AddScoped<IStockAdjustmentReviewService, StockAdjustmentService>();
        services.AddScoped<IStockDisposalService, StockDisposalService>();
        services.AddScoped<StocktakeQueries>();
        services.AddScoped<IStocktakeService, StocktakeService>();

        services.AddScoped<AuditTrail>();
        services.AddScoped<IPriceListService, PriceListService>();

        services.AddScoped<AgriSage.Application.Features.Credit.ICreditPlanService, AgriSage.Application.Features.Credit.CreditPlanService>();
        services.AddScoped<OrderBuilder>();
        services.AddScoped<AgriSage.Application.Features.Invoices.IInvoiceService, AgriSage.Application.Features.Invoices.InvoiceService>();
        services.AddScoped<AgriSage.Application.Features.Stores.IStoreService, AgriSage.Application.Features.Stores.StoreService>();
        services.AddScoped<OrderQueries>();
        services.AddScoped<IOrderService, OrderService>();
        services.AddScoped<OrderConfirmer>();
        services.AddScoped<IOrderConfirmationService, OrderConfirmationService>();
        services.AddScoped<FulfillmentPostingService>();
        services.AddScoped<IOrderPickupService, OrderPickupService>();
        services.AddScoped<OrderCanceller>();
        services.AddScoped<UnpaidOrderExpiryService>();
        services.AddScoped<IOrderCancellationService, OrderCancellationService>();
        services.AddScoped<IMeOrderService, MeOrderService>();
        services.AddScoped<PayOsPaymentService>();
        services.AddScoped<IPayOsPaymentService>(sp => sp.GetRequiredService<PayOsPaymentService>());
        services.AddScoped<ICounterSaleService, CounterSaleService>();
        services.AddScoped<CounterSaleProductService>();
        services.AddScoped<CheckoutService>();
        services.AddScoped<PaidOrderRecovery>();
        services.AddScoped<CodService>();
        services.AddScoped<DeliveryPreparationService>();

        services.AddScoped<ISalesReportService, SalesReportService>();
        services.AddScoped<ReportScope>();
        services.AddScoped<IRevenueReportService, RevenueReportService>();
        services.AddScoped<IOperationalReportService, OperationalReportService>();
        services.AddScoped<ICounterSalesTodayService, CounterSalesTodayService>();
        services.AddScoped<IAdvisoryDiagnosisReportService, AdvisoryDiagnosisReportService>();
        services.AddScoped<IMySalesReportService, MySalesReportService>();
        services.AddScoped<IInventoryReportService, InventoryReportService>();
        services.AddScoped<FinancialStatementService>();
        services.AddScoped<IDebtReportService, DebtReportService>();

        services.AddScoped<DeliveryAccess>();
        services.AddScoped<DeliveryQueries>();
        services.AddScoped<DeliveryProofUrls>();
        services.AddScoped<IDeliveryService, DeliveryService>();
        services.AddScoped<IDeliveryAttemptService, DeliveryAttemptService>();
        services.AddScoped<IDeliveryIncidentService, DeliveryIncidentService>();
        services.AddScoped<IMyDeliveryService, MyDeliveryService>();
        services.AddScoped<IDeliveryLocationService, DeliveryLocationService>();
        services.AddScoped<IDeliveryReportService, DeliveryReportService>();

        services.AddScoped<PaymentAllocator>();
        services.AddScoped<PaymentQueries>();
        services.AddScoped<IPaymentService, PaymentService>();
        services.AddScoped<IMyPaymentService, MyPaymentService>();

        // Real shared steps (docs/reference/api-flows/README.md §4); the caller owns SaveChanges and commit.
        services.AddScoped<IPriceResolver, PriceResolver>();                                      // F1.1 (real)
        services.AddScoped<IOrderSettlementGuard, OrderSettlementGuard>();
        services.AddScoped<ICreditReservationAdjuster, CreditReservationAdjuster>();
        services.AddScoped<IFulfillmentFinancialPosting, FulfillmentFinancialPosting>();
        services.AddScoped<IDebtRepaymentPosting, DebtRepaymentPosting>();
        services.AddScoped<IDebtReturnPosting, DebtReturnPosting>();
        services.AddScoped<DebtInterestJob>();
        services.AddScoped<IOrderPrepaymentLedger, OrderPrepaymentLedger>();                      // F1.3 (real)
        services.AddScoped<IOrderPaymentCancellation, OrderPaymentCancellation>();                // F1.6 (real)

        services.AddScoped<AgriSage.Application.Features.Exchanges.ExchangeService>();
        services.AddScoped<AgriSage.Application.Features.Exchanges.ExchangeCashHandover>();
        services.AddScoped<AgriSage.Application.Features.Exchanges.ExchangeOneTrip>();
        services.AddScoped<AgriSage.Application.Features.Exchanges.ExchangePaymentExpiryService>();
        services.AddScoped<ReturnSources>();
        services.AddScoped<SalesReturnQueries>();
        services.AddScoped<SalesReturnService>();
        services.AddScoped<ISalesReturnService>(sp => sp.GetRequiredService<SalesReturnService>());
        services.AddScoped<IMySalesReturnService, MySalesReturnService>();
        services.AddScoped<IReturnPickupService, ReturnPickupService>();
        services.AddScoped<IRefundService, RefundService>();

        services.AddScoped<DiagnosisResultBuilder>();
        services.AddScoped<DiagnosisImageUrls>();
        services.AddScoped<DiagnosisAiRunner>();
        services.AddScoped<IMyDiagnosisCaseService, MyDiagnosisCaseService>();
        services.AddScoped<IDiagnosisCaseService, DiagnosisCaseService>();
        services.AddScoped<IAiModelService, AiModelService>();
        services.AddScoped<IDiseaseService, DiseaseService>();
        // Crop chosen before a photo, and the general vision model the admin configures (AI_DIAGNOSIS.md 2.2).
        services.AddScoped<ICropService, CropService>();
        services.AddScoped<IAiProviderSettingsService, AiProviderSettingsService>();

        // Advisory: problem to products, quantity for the field and the cart (api-flows/ADVISORY.md).
        services.AddScoped<AdvisoryEngine>();
        services.AddScoped<IMyAdvisoryService, MyAdvisoryService>();
        services.AddScoped<IDiseaseProductService, DiseaseProductService>();
        services.AddScoped<IStoreAdvisoryService, StoreAdvisoryService>();
        services.AddScoped<IAdvisorySessionService, AdvisorySessionService>();

        // Further feature application services are registered here by later tasks.
        services.AddScoped<RealtimeAudience>();

        return services;
    }
}
