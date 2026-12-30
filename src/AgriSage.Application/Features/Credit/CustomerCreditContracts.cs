using AgriSage.Application.Features.Customers;
using AgriSage.Application.Common.Models;
using AgriSage.Domain.Features.Debt;

namespace AgriSage.Application.Features.Credit;

public sealed record CreateCustomerCreditRequest(Guid? CreditTierId = null, decimal? CreditLimit = null, string? Note = null);
public sealed record CreditPreference(decimal? MonthlyRate, int? Months, DateOnly? Until);
public sealed record CustomerCreditLimitRequest(decimal CreditLimit, string Reason, Guid? CreditTierId = null,
    CreditPreference? Preference = null, long? Version = null);
public sealed record CustomerCreditStatusRequest(string Reason);
public sealed record CreditSummaryResponse(Guid ProfileId, Guid FarmerProfileId, string Status, CustomerReference? CreditTier,
    decimal CreditLimit, int? PaymentTermDays, decimal OutstandingReceivable, decimal ReservedCredit, decimal AvailableCredit,
    Guid ApprovedBy, DateTimeOffset ApprovedAt, string? Note, long Version, bool AllowCreditPurchase = false,
    decimal OverdueAmount = 0, bool HasOverdueDebt = false, decimal TotalPaid = 0, int OpenDebtCount = 0, DateOnly? OldestDueDate = null, CreditPreference? Preference = null);
public sealed record CreditLimitHistoryResponse(Guid Id, CustomerReference? OldCreditTier, CustomerReference? NewCreditTier,
    decimal OldCreditLimit, decimal NewCreditLimit, string Reason, Guid ChangedBy, DateTimeOffset ChangedAt);
public sealed record CreditReservationResponse(Guid Id, Guid OrderId, string OrderNumber, decimal ReservedAmount,
    decimal ConsumedAmount, decimal ReleasedAmount, decimal RemainingAmount, string Status, DateTimeOffset CreatedAt);
// A tier's own interest rates, percent a month (2026-12-18). A null rate uses the store's; 0 charges none.
public sealed record CreditTierInterestRates(decimal? MonthlyInterestRate = null, decimal? OverdueMonthlyRate = null);
public sealed record TierRestrictions(int[]? Months, int? StaffExtensions, bool UseStoreFreeMonths);
public sealed record CreditTierRequest(string? Code, string Name, decimal DefaultCreditLimit, int DefaultPaymentTermDays, string? Description = null,
    int InterestFreeMonths = CreditTerms.DefaultInterestFreeMonths, CreditTierInterestRates? InterestRates = null, TierRestrictions? Restrictions = null, string? Reason = null);
// A client that omits InterestFreeMonths or InterestRates keeps the saved value.
public sealed record UpdateCreditTierRequest(string Name, decimal DefaultCreditLimit, int DefaultPaymentTermDays, string? Description = null,
    int? InterestFreeMonths = null, CreditTierInterestRates? InterestRates = null, TierRestrictions? Restrictions = null, string? Reason = null);
// MonthlyInterestRate / OverdueMonthlyRate: the tier's own rates, null when it uses the store's.
public sealed record CreditTierResponse(Guid Id, string Code, string Name, string? Description, decimal DefaultCreditLimit,
    int DefaultPaymentTermDays, bool IsActive, long ProfileCount, IReadOnlyList<CustomerReference> Groups, int InterestFreeMonths,
    decimal? MonthlyInterestRate = null, decimal? OverdueMonthlyRate = null, TierRestrictions? Restrictions = null);

public interface ICustomerCreditService
{
    Task<MyCreditSummaryResponse> GetOwnAsync(CancellationToken cancellationToken);
    Task<CreditSummaryResponse> GetAsync(Guid farmerId, CancellationToken cancellationToken);
    Task<CreditSummaryResponse> CreateAsync(Guid farmerId, CreateCustomerCreditRequest request, CancellationToken cancellationToken);
    Task<CreditSummaryResponse> LimitAsync(Guid farmerId, CustomerCreditLimitRequest request, CancellationToken cancellationToken);
    Task<CreditSummaryResponse> StatusAsync(Guid farmerId, string status, CustomerCreditStatusRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<CreditLimitHistoryResponse>> HistoryAsync(Guid farmerId, CancellationToken cancellationToken);
    Task<IReadOnlyList<CreditReservationResponse>> ReservationsAsync(Guid farmerId, bool activeOnly, CancellationToken cancellationToken);
    Task<PagedResult<CreditTierResponse>> TiersAsync(CustomerGroupListRequest request, CancellationToken cancellationToken);
    Task<CreditTierResponse> TierAsync(Guid id, CancellationToken cancellationToken);
    Task<CreditTierResponse> CreateTierAsync(CreditTierRequest request, CancellationToken cancellationToken);
    Task<CreditTierResponse> UpdateTierAsync(Guid id, UpdateCreditTierRequest request, CancellationToken cancellationToken);
    Task<CreditTierResponse> SetTierActiveAsync(Guid id, bool active, CancellationToken cancellationToken);
}

public sealed record MyCreditSummaryResponse(Guid ProfileId, Guid FarmerProfileId, string Status, CustomerReference? CreditTier,
    decimal CreditLimit, int? PaymentTermDays, decimal OutstandingReceivable, decimal ReservedCredit, decimal AvailableCredit, PurchaseCapacity? Capacity = null);
