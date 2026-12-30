using AgriSage.Application.Common;
using AgriSage.Application.Features.Credit;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Customers;
using AgriSage.Application.Features.Orders;
using AgriSage.Application.Features.Payments;
using AgriSage.Domain.Features.Debt.Enums;
using FluentValidation;

namespace AgriSage.Application.Features.Debt;

public sealed record DebtEntryListRequest : PaginationRequest
{
    public Guid? FarmerProfileId { get; init; }
    public Guid? CustomerGroupId { get; init; }
    public string? PlanType { get; init; }
    public Guid? OrderId { get; init; }
    public string? Status { get; init; }
    public string? Search { get; init; }
    public bool OverdueOnly { get; init; }
    public DateOnly? DueFrom { get; init; }
    public DateOnly? DueTo { get; init; }
    public DateOnly? FromDate { get; init; }
    public DateOnly? ToDate { get; init; }
    public string SortBy { get; init; } = "CreatedAt";
    public bool Descending { get; init; } = true;
    // F3.17: seasons (D9), due state, rolled-over entries and "Cần quyết định".
    public Guid? OriginSeasonId { get; init; }
    public Guid? CollectionSeasonId { get; init; }
    public string? DueState { get; init; }
    public bool ExtendedOnly { get; init; }
    public bool RolledOverOnly { get; init; }
    public bool NeedsDecision { get; init; }
    // Only entries with money still owed (the entries behind "Tổng dư nợ").
    public bool HasOutstanding { get; init; }
    // Only entries collected outside any season (the "Ngoài vụ mùa" row of debt by season).
    public bool WithoutCollectionSeason { get; init; }
}
// Totals of every entry that matches a list's filters, not only the page shown. Original = Paid + Reduced + Outstanding.
public sealed record DebtEntryListSummary(long Count, decimal OriginalAmount, decimal TotalPaid, decimal ReducedAmount,
    decimal OutstandingAmount, decimal OverdueAmount,
    // All interest added to these entries, so OriginalAmount + InterestAmount + OverdueInterestAmount = TotalPaid + ReducedAmount
    // + OutstandingAmount; the three parts below add up to OutstandingAmount.
    decimal InterestAmount = 0, decimal OverdueInterestAmount = 0, decimal PrincipalOutstanding = 0,
    decimal InterestOutstanding = 0, decimal OverdueInterestOutstanding = 0);
// Totals of every customer that matches the debt account list's filters.
public sealed record DebtAccountListSummary(long Count, decimal CurrentBalance, decimal OverdueAmount);
public sealed record DebtAccountListRequest : PaginationRequest
{
    public string? Search { get; init; }
    public Guid? CustomerGroupId { get; init; }
    public string SortBy { get; init; } = "OutstandingAmount";
    public bool Descending { get; init; } = true;
    public bool? HasOutstanding { get; init; }
    public bool OverdueOnly { get; init; }
}
public sealed record DebtTransactionListRequest : PaginationRequest
{
    public DateOnly? FromDate { get; init; }
    public DateOnly? ToDate { get; init; }
}
public sealed record DebtReasonRequest(string Reason);
// ReasonCode (D7, CS-11, A1): required, one of the 7 codes.
public sealed record DebtAdjustmentRequest(decimal Amount, string Reason, string? ReasonCode = null, Guid? OperationKey = null);
public sealed record DebtCancelRequest(string Reason, string? ReasonCode = null);
// What paying Amount on this debt today does (2026-12-18): interest first, then principal; InterestSaved is the monthly
// interest the purchase would no longer get when everything left is paid on time. Nothing is written.
public sealed record DebtPrepayPreviewResponse(Guid EntryId, decimal Amount, decimal ToInterest, decimal ToPrincipal,
    decimal UpcomingInterestBefore, decimal UpcomingInterestAfter, decimal InterestSaved,
    decimal RemainingPrincipal, decimal RemainingInterest, decimal RemainingTotal);
// 2026-12-18: moves every unpaid payment of an instalment purchase later by Months (1-3). ChargeInterest false: no monthly
// interest for the added months (each payment stops earning on its due date before the move). Hardship codes only.
public sealed record DebtRescheduleRequest(int Months, [property: System.Text.Json.Serialization.JsonRequired] bool ChargeInterest, string Reason, string? ReasonCode = null, Guid? OperationKey = null, DebtExtensionQuote? Review = null);
public sealed record DebtDueDateRequest(DateOnly NewDueDate, string Reason, string? ReasonCode = null, bool? ChargeInterest = null, DebtExtensionQuote? Review = null);
// F3.13: with CropSeasonId the debt belongs to that season (origin = collection) and DueDate may be left out: it then takes
// the season's due date. DueDate stays required without a season.
public sealed record ManualDebtEntryRequest(decimal Amount, DateOnly? DueDate, string Reason, Guid? CropSeasonId = null, Guid? OperationKey = null,
    DateOnly? IncurredOn = null, bool IsOpeningDebt = false, string? ProofFileUrl = null, bool ChargeInterest = false,
    DateOnly? InterestStartsOn = null, decimal MonthlyInterestRate = 0, decimal? ExpectedBalance = null);
public sealed record DebtAccountResponse(Guid Id, Guid FarmerProfileId, string Status, decimal CurrentBalance,
    decimal OverdueAmount, int OpenEntryCount, DateOnly? OldestDueDate, DateTimeOffset? LastTransactionAt, long Version,
    IReadOnlyList<DebtCollectionGroup> Groups, PurchaseCapacity? Capacity = null);
// F3.17: a season of the store as shown on a debt (D16).
public sealed record DebtSeasonReference(Guid Id, string Code, string Name);
// Open debt of one customer collected in one season with one due date (no season: the credit-tier term), as reminded (D10).
public sealed record DebtCollectionGroup(DebtSeasonReference? CollectionSeason, DateOnly DueDate, decimal OutstandingAmount,
    int EntryCount, string DueState);
// A customer whose used credit (outstanding debt + active reservations) reaches 90 % of the limit (NEAR_LIMIT) or all of it
// (AT_LIMIT): the owner decides to raise the limit, reduce the debt or collect part of it.
public sealed record CreditLimitAlert(Guid FarmerProfileId, string FullName, string? PhoneNumber, decimal CreditLimit,
    decimal UsedCredit, decimal AvailableCredit, string State);
public sealed record DebtAccountListItem(Guid Id, Guid FarmerProfileId, string FullName, string? PhoneNumber,
    CustomerReference? CustomerGroup, decimal CurrentBalance, decimal OverdueAmount, DateOnly? OldestDueDate,
    decimal PrincipalOutstanding = 0, decimal InterestOutstanding = 0, decimal OverdueInterestOutstanding = 0,
    string? CustomerCode = null);
// F3.23: LastFollowUp is the customer's latest reminder, on staff lists only (never on /api/me).
// ReducedAmount: what returns, reductions and write-offs took off the debt, so OriginalAmount + Interest.InterestAmount
// + Interest.OverdueInterestAmount = TotalPaid + ReducedAmount + OutstandingAmount.
public sealed record DebtEntryListItem(Guid Id, string EntryNumber, Guid FarmerProfileId, string FullName,
    string? PhoneNumber, string SourceType, string? OrderNumber, decimal OriginalAmount, decimal TotalPaid,
    decimal OutstandingAmount, DateOnly DueDate, bool IsOverdue, int OverdueDays, string Status, DateTimeOffset CreatedAt,
    DebtSeasonReference? OriginSeason, DebtSeasonReference? CollectionSeason, DateOnly OriginalDueDate, int RolloverCount,
    bool IsRolledOver, string? DueState, bool NeedsDecision,
    DebtFollowUpSummary? LastFollowUp = null, decimal ReducedAmount = 0, DebtInterestInfo? Interest = null);
// The plan of a debt (null PlanType: a debt without one, which never gains interest) and what its outstanding amount is made of:
// PrincipalOutstanding + InterestOutstanding + OverdueInterestOutstanding = OutstandingAmount. InterestAmount and
// OverdueInterestAmount are all the interest added so far, paid or not. UpcomingInterest is not owed yet: the monthly interest
// this payment will still get when everything is paid on time, so OutstandingAmount + UpcomingInterest is due on DueDate.
public sealed record DebtInterestInfo(string? PlanType, int InstallmentNumber, int InstallmentCount, DateOnly? ReceivedOn,
    decimal PrincipalOutstanding, decimal InterestOutstanding, decimal OverdueInterestOutstanding, decimal InterestAmount,
    decimal OverdueInterestAmount, decimal UpcomingInterest = 0);
public sealed record DebtTransactionResponse(Guid Id, Guid? DebtEntryId, string TransactionType, decimal AmountDelta,
    decimal BalanceBefore, decimal BalanceAfter, DateTimeOffset OccurredAt, string Status, Guid? PaymentAllocationId,
    Guid? SalesReturnId, Guid? DebtEntryActionId, string? Note, Guid? CreatedBy,
    decimal PrincipalDelta = 0, decimal InterestDelta = 0, decimal OverdueInterestDelta = 0);
// IsPrePolicy: a debt change (adjust, cancel, due date, rollover) recorded without a reason code (D7).
public sealed record DebtActionResponse(Guid Id, string ActionType, string Reason, decimal? AdjustmentAmount,
    DateOnly? OldDueDate, DateOnly? NewDueDate, Guid CreatedBy, DateTimeOffset CreatedAt, string? ReasonCode = null,
    bool IsPrePolicy = false, Guid? OldCropSeasonId = null, Guid? NewCropSeasonId = null, string? ActorName = null,
    string? ActorRole = null);
public sealed record DebtCustomerResponse(Guid Id, string FullName, string? PhoneNumber, decimal CreditLimit,
    decimal CurrentOutstandingDebt, decimal ReservedCredit, decimal AvailableCredit);
public sealed record DebtEntryResponse(Guid Id, string EntryNumber, string SourceType, Guid? OrderId, string? OrderNumber,
    Guid? DeliveryId, Guid? DeliveryAttemptId, Guid? SourceStockMovementId, decimal FulfillmentValue,
    decimal PrepaymentAppliedAmount, decimal OriginalAmount, decimal TotalPaid, decimal OutstandingAmount,
    DateOnly DueDate, bool IsOverdue, int OverdueDays, string Status, DebtCustomerResponse Customer,
    OrderResponse? Order, IReadOnlyList<DebtActionResponse> Actions, IReadOnlyList<DebtTransactionResponse> Transactions,
    IReadOnlyList<PaymentResponse> Payments, DateTimeOffset CreatedAt, DebtSeasonReference? OriginSeason,
    DebtSeasonReference? CollectionSeason, DateOnly OriginalDueDate, int RolloverCount, bool IsRolledOver, string? DueState,
    bool NeedsDecision, decimal ReducedAmount = 0, DebtInterestInfo? Interest = null, DateOnly? IncurredOn = null, bool IsOpeningDebt = false, string? ProofFileUrl = null, DateOnly? InterestStartsOn = null, decimal? ManualMonthlyInterestRate = null);
public sealed record AllocationPreviewItem(Guid DebtEntryId, string EntryNumber, DateOnly DueDate,
    decimal OutstandingAmount, decimal AllocatedAmount, decimal ToInterest, decimal ToPrincipal, decimal ToOverdueInterest = 0);
public sealed record AllocationPreviewResponse(decimal Amount, IReadOnlyList<AllocationPreviewItem> Allocations, decimal UnallocatedAmount,
    decimal UpcomingInterestBefore, decimal UpcomingInterestAfter, long AccountVersion = 0,
    decimal PrincipalBefore = 0, decimal InterestBefore = 0, decimal OverdueInterestBefore = 0)
{
    public decimal ToOverdueInterest => Allocations.Sum(a => a.ToOverdueInterest);
    public decimal ToPrincipal => Allocations.Sum(a => a.ToPrincipal);
    public decimal ToInterest => Allocations.Sum(a => a.ToInterest);
    public decimal InterestSaved => Math.Max(0, UpcomingInterestBefore - UpcomingInterestAfter);
}
public sealed record DebtDashboardResponse(decimal TotalOutstandingDebt, decimal TotalOverdueDebt, decimal CollectedToday,
    decimal CollectedThisMonth, int CustomersWithDebt, int CustomersWithOverdueDebt,
    IReadOnlyList<DebtAccountListItem> TopDebtors, IReadOnlyList<PaymentListItem> RecentDebtPayments,
    IReadOnlyList<DebtEntryListItem> OverdueDebts, DebtSeasonReference? CurrentSeason, decimal CurrentSeasonOutstanding,
    decimal DueSoonAmount, int NeedsDecisionCount, IReadOnlyList<DebtEntryListItem> NeedsDecision, int CreditLimitAlertCount,
    IReadOnlyList<CreditLimitAlert> CreditLimitAlerts,
    DebtFollowUpDashboard? FollowUp = null,
    // The parts of TotalOutstandingDebt.
    decimal PrincipalOutstanding = 0, decimal InterestOutstanding = 0, decimal OverdueInterestOutstanding = 0,
    decimal DueTodayAmount = 0, int DueTodayCount = 0, IReadOnlyList<LiveSeasonBalance>? SeasonBalances = null,
    DateTimeOffset? AsOf = null);

public sealed record DebtPromiseListRequest : PaginationRequest
{
    public string View { get; init; } = "promised";
    public string? Search { get; init; }
}
public sealed class DebtPromiseListValidator : AbstractValidator<DebtPromiseListRequest>
{
    public DebtPromiseListValidator()
    {
        Include(new Common.Validators.PaginationRequestValidator());
        RuleFor(x => x.Search).MaximumLength(200);
        RuleFor(x => x.View).Must(v => v is "promised" or "waiting" or "broken");
    }
}
public sealed record PromiseCustomer(Guid FarmerProfileId, string FullName, string? PhoneNumber,
    decimal CurrentBalance, decimal OverdueAmount, DebtFollowUpSummary LastFollowUp, decimal PaidSinceContact, decimal RemainingPromise);
public sealed record PromisePage(IReadOnlyList<PromiseCustomer> Items, int TotalCount, decimal CurrentBalance, decimal OverdueAmount);
public sealed record LiveSeasonBalance(Guid? SeasonId, string Name, DateOnly? DueDate, int EntryCount, decimal Amount, decimal Overdue);

public interface IDebtService
{
    Task<PromisePage> PromisesAsync(DebtPromiseListRequest request, CancellationToken token);
    Task<PagedResult<DebtEntryListItem>> EntriesAsync(DebtEntryListRequest request, CancellationToken token);
    // The signed-in Farmer's own entries, without the store's internal reminder log (F3.23).
    Task<PagedResult<DebtEntryListItem>> OwnEntriesAsync(DebtEntryListRequest request, CancellationToken token);
    Task<DebtEntryResponse> EntryAsync(Guid id, CancellationToken token);
    Task<PagedResult<DebtAccountListItem>> AccountsAsync(DebtAccountListRequest request, CancellationToken token);
    // Totals over every row the same filters select (paging is ignored).
    Task<DebtEntryListSummary> EntriesSummaryAsync(DebtEntryListRequest request, CancellationToken token);
    Task<DebtAccountListSummary> AccountsSummaryAsync(DebtAccountListRequest request, CancellationToken token);
    Task<DebtAccountResponse> AccountAsync(Guid farmerId, CancellationToken token);
    Task<PagedResult<DebtTransactionResponse>> TransactionsAsync(Guid farmerId, DebtTransactionListRequest request, CancellationToken token);
    Task<AllocationPreviewResponse> PreviewAsync(Guid farmerId, decimal amount, CancellationToken token,
        Guid[]? entryIds = null, decimal[]? parts = null);
    Task<DebtEntryResponse> ActionAsync(Guid id, string action, string reason, decimal? amount, DateOnly? dueDate, CancellationToken token);
    Task<DebtEntryResponse> ActionAsync(Guid id, string action, string reason, decimal? amount, DateOnly? dueDate, string? reasonCode, CancellationToken token);
    Task<DebtEntryResponse> AdjustOnceAsync(Guid id, DebtAdjustmentRequest request, CancellationToken token) =>
        ActionAsync(id, "ADJUST", request.Reason, request.Amount, null, request.ReasonCode, token);
    // Owner only (2026-12-18): takes off interest, never principal; at most the interest and late interest still owed.
    Task<DebtEntryResponse> WaiveInterestAsync(Guid id, DebtAdjustmentRequest request, CancellationToken token);
    // Owner only: returns the entry asked for, after its whole purchase moved.
    Task<DebtEntryResponse> ChangeDueDateAsync(Guid id, DebtDueDateRequest request, CancellationToken token);
    Task<DebtEntryResponse> RescheduleAsync(Guid id, DebtRescheduleRequest request, CancellationToken token);
    Task<DebtPrepayPreviewResponse> PrepayPreviewAsync(Guid id, decimal amount, CancellationToken token);
    Task<DebtEntryResponse> ManualAsync(Guid farmerId, ManualDebtEntryRequest request, CancellationToken token);
    Task<DebtDashboardResponse> DashboardAsync(CancellationToken token);
    Task<Guid> OwnCustomerAsync(CancellationToken token);
    Task RequireOwnedEntryAsync(Guid entryId, Guid farmerId, CancellationToken token);
    Task<DebtEntryResponse> DisputeOwnAsync(Guid id, string reason, CancellationToken token);
}
public sealed class DebtEntryListRequestValidator : AbstractValidator<DebtEntryListRequest>
{
    public DebtEntryListRequestValidator()
    {
        Include(new Common.Validators.PaginationRequestValidator());
        RuleFor(r => r.Status).Must(s => EnumText.TryParse<DebtEntryStatus>(s, out _)).When(r => !string.IsNullOrWhiteSpace(r.Status));
        RuleFor(r => r.SortBy).Must(s => s != null && new[] { "CREATEDAT", "DUEDATE", "OUTSTANDINGAMOUNT", "DAYSOVERDUE" }.Contains(s.ToUpperInvariant()));
        RuleFor(r => r.Search).MaximumLength(200);
        RuleFor(r => r.ToDate).GreaterThanOrEqualTo(r => r.FromDate).When(r => r.FromDate != null && r.ToDate != null);
        RuleFor(r => r.DueTo).GreaterThanOrEqualTo(r => r.DueFrom).When(r => r.DueFrom != null && r.DueTo != null);
        RuleFor(r => r.DueState).Must(s => s is "NOT_DUE" or "DUE_SOON" or "OVERDUE").When(r => r.DueState is not null)
            .WithMessage("Unknown due state. Use NOT_DUE, DUE_SOON or OVERDUE.");
        RuleFor(r => r.PlanType).Must(v => v is "END_OF_MONTH" or "INSTALLMENTS" or "SEASON_END" or "MANUAL").When(r => r.PlanType != null);
        RuleFor(r => r.OriginSeasonId).NotEqual(Guid.Empty).When(r => r.OriginSeasonId.HasValue);
        RuleFor(r => r.CollectionSeasonId).NotEqual(Guid.Empty).When(r => r.CollectionSeasonId.HasValue);
        RuleFor(r => r.WithoutCollectionSeason).Equal(false).When(r => r.CollectionSeasonId.HasValue)
            .WithMessage("Choose either a collection season or entries without one, not both.");
    }
}
public sealed class DebtAccountListRequestValidator : AbstractValidator<DebtAccountListRequest>
{
    public DebtAccountListRequestValidator() { Include(new Common.Validators.PaginationRequestValidator()); RuleFor(r => r.Search).MaximumLength(200); }
}
public sealed class DebtTransactionListRequestValidator : AbstractValidator<DebtTransactionListRequest>
{
    public DebtTransactionListRequestValidator()
    {
        Include(new Common.Validators.PaginationRequestValidator());
        RuleFor(r => r.ToDate).GreaterThanOrEqualTo(r => r.FromDate).When(r => r.FromDate != null && r.ToDate != null);
    }
}
public sealed class DebtReasonRequestValidator : AbstractValidator<DebtReasonRequest>
{
    public DebtReasonRequestValidator() => RuleFor(r => r.Reason).NotEmpty().MaximumLength(1000);
}
public sealed class DebtAdjustmentRequestValidator : AbstractValidator<DebtAdjustmentRequest>
{
    public DebtAdjustmentRequestValidator()
    {
        RuleFor(r => r.Amount).Must(a => a > 0 && Credit.CreditMoney.Valid(a));
        RuleFor(r => r.Reason).NotEmpty().MaximumLength(1000);
        RuleFor(r => r.ReasonCode).NotEmpty().Must(DebtReasonCodeText.IsKnown).WithMessage(DebtReasonCodeText.Unknown);
    }
}
public sealed class DebtRescheduleRequestValidator : AbstractValidator<DebtRescheduleRequest>
{
    public DebtRescheduleRequestValidator()
    {
        RuleFor(r => r.Months).InclusiveBetween(1, 3);
        RuleFor(r => r.Reason).NotEmpty().MaximumLength(1000);
        RuleFor(r => r.ReasonCode).NotEmpty().Must(DebtReasonCodeText.IsKnown).WithMessage(DebtReasonCodeText.Unknown);
    }
}
public sealed class ManualDebtEntryRequestValidator : AbstractValidator<ManualDebtEntryRequest>
{
    public ManualDebtEntryRequestValidator()
    {
        RuleFor(r => r.IncurredOn).NotNull().NotEqual(default(DateOnly));
        RuleFor(r => r.ProofFileUrl).NotEmpty().When(r => r.IsOpeningDebt);
        RuleFor(r => r.ProofFileUrl).MaximumLength(1000).Must(AgriSage.Application.Common.Texts.IsHttpsUrl).When(r => !string.IsNullOrEmpty(r.ProofFileUrl));
        RuleFor(r => r.InterestStartsOn).NotNull().NotEqual(default(DateOnly)).When(r => r.ChargeInterest);
        RuleFor(r => r.MonthlyInterestRate).Must(r => r > 0 && AgriSage.Domain.Features.Debt.CreditTerms.IsRate(r)).When(r => r.ChargeInterest);
        RuleFor(r => r.MonthlyInterestRate).Equal(0).When(r => !r.ChargeInterest);
        RuleFor(r => r.InterestStartsOn).Null().When(r => !r.ChargeInterest);
        RuleFor(r => r.ExpectedBalance).NotNull().GreaterThanOrEqualTo(0);

        RuleFor(r => r.Amount).Must(a => a > 0 && Credit.CreditMoney.Valid(a));
        RuleFor(r => r.Reason).NotEmpty().MaximumLength(1000);
        RuleFor(r => r.DueDate).NotNull().When(r => r.CropSeasonId is null);
        RuleFor(r => r.DueDate!.Value).NotEqual(default(DateOnly)).When(r => r.DueDate.HasValue).OverridePropertyName("dueDate");
        RuleFor(r => r.CropSeasonId!.Value).NotEqual(Guid.Empty).When(r => r.CropSeasonId.HasValue).OverridePropertyName("cropSeasonId");
    }
}
public sealed class DebtDueDateRequestValidator : AbstractValidator<DebtDueDateRequest>
{
    public DebtDueDateRequestValidator()
    {
        RuleFor(r => r.Reason).NotEmpty().MaximumLength(1000); RuleFor(r => r.NewDueDate).NotEmpty();
        RuleFor(r => r.ReasonCode).NotEmpty().Must(DebtReasonCodeText.IsKnown).WithMessage(DebtReasonCodeText.Unknown);
    }
}
public sealed class DebtCancelRequestValidator : AbstractValidator<DebtCancelRequest>
{
    public DebtCancelRequestValidator()
    {
        RuleFor(r => r.Reason).NotEmpty().MaximumLength(1000);
        RuleFor(r => r.ReasonCode).NotEmpty().Must(DebtReasonCodeText.IsKnown).WithMessage(DebtReasonCodeText.Unknown);
    }
}

// The 7 reason codes as UPPER_SNAKE text (MAT_MUA, THIEN_TAI, ...), as stored and returned.
public static class DebtReasonCodeText
{
    public const string Unknown = "Unknown reason code. Use MAT_MUA, THIEN_TAI, KHO_KHAN, TRI_AN, SAI_SOT, KHONG_THU_HOI or KHAC.";

    public static bool IsKnown(string? text) => EnumText.TryParse<DebtReasonCode>(text, out _);

    // A change needs a code: a missing or unknown one is refused (the request validators refuse it first with 400).
    public static DebtReasonCode Require(string? text) => Parse(text) ?? throw new Common.Exceptions.BusinessRuleException("A reason code is required. " + Unknown);

    // Null when no code was sent; an unknown code is refused.
    public static DebtReasonCode? Parse(string? text) => text is null ? null
        : EnumText.TryParse<DebtReasonCode>(text, out var code) ? code
        : throw new Common.Exceptions.BusinessRuleException(Unknown);
}
