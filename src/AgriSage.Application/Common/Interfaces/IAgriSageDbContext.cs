using AgriSage.Domain.Features.Exchanges.Entities;
using AgriSage.Domain.Features.Audit.Entities;
using AgriSage.Domain.Features.Advisory.Entities;
using AgriSage.Domain.Features.Content.Entities;
using AgriSage.Domain.Features.Credit.Entities;
using AgriSage.Domain.Features.Customers.Entities;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Deliveries.Entities;
using AgriSage.Domain.Features.Diagnosis.Entities;
using AgriSage.Domain.Features.GoodsReceipts.Entities;
using AgriSage.Domain.Features.Identity.Entities;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Notifications.Entities;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Invoices.Entities;
using AgriSage.Domain.Features.Payments.Entities;
using AgriSage.Domain.Features.Pricing.Entities;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Domain.Features.Returns.Entities;
using AgriSage.Domain.Features.Stores.Entities;
using AgriSage.Domain.Features.Suppliers.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace AgriSage.Application.Common.Interfaces;

// Application persistence abstraction (architecture §13). Implemented by Infrastructure's AgriSageDbContext.
// Child entities have sets for querying only: they are created and changed through their aggregate roots.
public interface IAgriSageDbContext
{
    // Identity
    DbSet<Role> Roles { get; }
    DbSet<Permission> Permissions { get; }
    DbSet<RolePermission> RolePermissions { get; }
    DbSet<StoreMemberPermission> StoreMemberPermissions { get; }

    DbSet<User> Users { get; }

    DbSet<AuthSession> AuthSessions { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<AuthChallenge> AuthChallenges { get; }

    DbSet<UserAddress> UserAddresses { get; }

    // Stores
    DbSet<Store> Stores { get; }

    DbSet<StoreMember> StoreMembers { get; }

    // Customers
    DbSet<FarmerProfile> FarmerProfiles { get; }

    DbSet<CustomerGroup> CustomerGroups { get; }

    DbSet<CustomerGroupAssignment> CustomerGroupAssignments { get; }

    // Products
    DbSet<Category> Categories { get; }

    DbSet<Brand> Brands { get; }

    DbSet<Product> Products { get; }

    DbSet<Unit> Units { get; }

    DbSet<ProductPackaging> ProductPackagings { get; }

    DbSet<ActiveIngredient> ActiveIngredients { get; }

    DbSet<ProductActiveIngredient> ProductActiveIngredients { get; }

    DbSet<StoreProduct> StoreProducts { get; }

    DbSet<ProductReview> ProductReviews { get; }

    // Pricing
    DbSet<PriceList> PriceLists { get; }

    DbSet<PriceListItem> PriceListItems { get; }

    DbSet<CustomerGroupPriceList> CustomerGroupPriceLists { get; }

    // Suppliers / Goods Receipts
    DbSet<Supplier> Suppliers { get; }

    DbSet<GoodsReceipt> GoodsReceipts { get; }

    DbSet<GoodsReceiptItem> GoodsReceiptItems { get; }

    // Inventory
    DbSet<InventoryLot> InventoryLots { get; }
    DbSet<InventoryWriteOperation> InventoryWriteOperations { get; }
    DbSet<FinancialWriteOperation> FinancialWriteOperations { get; }
    DbSet<CodCollection> CodCollections { get; }
    DbSet<CodRemittance> CodRemittances { get; }
    DbSet<PaymentDebtSelection> PaymentDebtSelections { get; }
    DbSet<PurchasePlan> PurchasePlans { get; }
    DbSet<PurchasePlanLine> PurchasePlanLines { get; }

    DbSet<SeasonalRule> SeasonalRules { get; }
    DbSet<SeasonalRuleItem> SeasonalRuleItems { get; }
    DbSet<SeasonalSuggestionRun> SeasonalSuggestionRuns { get; }
    DbSet<SeasonalSuggestionItem> SeasonalSuggestionItems { get; }

    DbSet<InventoryLotBalance> InventoryLotBalances { get; }

    DbSet<StockMovement> StockMovements { get; }

    DbSet<StockMovementItem> StockMovementItems { get; }

    DbSet<Stocktake> Stocktakes { get; }

    DbSet<StocktakeItem> StocktakeItems { get; }

    DbSet<InventoryReservation> InventoryReservations { get; }

    DbSet<InventoryReservationItem> InventoryReservationItems { get; }

    // Orders
    DbSet<Cart> Carts { get; }

    DbSet<CartItem> CartItems { get; }

    DbSet<Order> Orders { get; }

    DbSet<OrderItem> OrderItems { get; }
    DbSet<SalesInvoice> SalesInvoices { get; }
    DbSet<InvoiceEmail> InvoiceEmails { get; }

    // Payments
    DbSet<Payment> Payments { get; }

    DbSet<PaymentAllocation> PaymentAllocations { get; }

    // Deliveries
    DbSet<Delivery> Deliveries { get; }

    DbSet<DeliveryItem> DeliveryItems { get; }

    DbSet<DeliveryItemLotAllocation> DeliveryItemLotAllocations { get; }

    DbSet<DeliveryAttempt> DeliveryAttempts { get; }

    DbSet<DeliveryAttemptItem> DeliveryAttemptItems { get; }

    DbSet<DeliveryIncident> DeliveryIncidents { get; }

    DbSet<DeliveryLocationPoint> DeliveryLocationPoints { get; }

    // Credit
    DbSet<CreditTier> CreditTiers { get; }

    DbSet<FarmerCreditProfile> FarmerCreditProfiles { get; }

    DbSet<CreditLimitHistory> CreditLimitHistories { get; }

    DbSet<CreditReservation> CreditReservations { get; }

    // Debt
    DbSet<DebtAccount> DebtAccounts { get; }

    DbSet<DebtEntry> DebtEntries { get; }

    DbSet<DebtEntryAction> DebtEntryActions { get; }
    DbSet<DebtExtensionRequest> DebtExtensionRequests { get; }

    DbSet<DebtFollowUp> DebtFollowUps { get; }

    DbSet<DebtTransaction> DebtTransactions { get; }

    DbSet<CropSeason> CropSeasons { get; }

    DbSet<StoreDebtPolicy> StoreDebtPolicies { get; }

    // Returns
    DbSet<SalesReturn> SalesReturns { get; }

    DbSet<SalesReturnItem> SalesReturnItems { get; }

    DbSet<SalesReturnPickup> SalesReturnPickups { get; }

    DbSet<Refund> Refunds { get; }

    DbSet<SalesExchange> SalesExchanges { get; }
    DbSet<ExchangeItem> ExchangeItems { get; }

    // Diagnosis
    DbSet<Disease> Diseases { get; }

    DbSet<DiseaseTreatment> DiseaseTreatments { get; }

    // Advisory (api-flows/ADVISORY.md)
    DbSet<DiseaseProduct> DiseaseProducts { get; }

    DbSet<AdvisorySession> AdvisorySessions { get; }

    DbSet<AdvisorySessionItem> AdvisorySessionItems { get; }

    DbSet<AiModel> AiModels { get; }

    DbSet<AiPolicyConfig> AiPolicyConfigs { get; }

    DbSet<AiProviderSetting> AiProviderSettings { get; }

    DbSet<DiagnosisCase> DiagnosisCases { get; }

    DbSet<DiagnosisImage> DiagnosisImages { get; }

    DbSet<AiInference> AiInferences { get; }

    DbSet<AgentReview> AgentReviews { get; }

    DbSet<RecommendationItem> RecommendationItems { get; }

    // Content / Notifications / Audit
    DbSet<Article> Articles { get; }

    DbSet<ContactRequest> ContactRequests { get; }

    DbSet<Notification> Notifications { get; }

    DbSet<NotificationOutbox> NotificationOutbox { get; }
    DbSet<DebtSmsOutbox> DebtSmsOutbox { get; }

    DbSet<SimulatedSmsEntry> SimulatedSmsEntries { get; }

    DbSet<AuditLog> AuditLogs { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    // Forgets every tracked change after a rolled-back transaction, so a follow-up record (an alert) is saved alone.
    void DiscardChanges();

    // For the single transaction owner of a cross-aggregate use case (architecture §19).
    Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default);
    Task<IDbContextTransaction> BeginSnapshotReadAsync(CancellationToken cancellationToken);
    Task<long> NextStockMovementSequenceAsync(CancellationToken cancellationToken);
}
