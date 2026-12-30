using AgriSage.Application.Features.Reports;

namespace AgriSage.Application.Features.Debt;

public sealed record DebtStatementRequest : ReportPeriodRequest;
public sealed class DebtStatementRequestValidator : ReportPeriodValidator<DebtStatementRequest> { }

public sealed record DebtStatementParty(string Name, string? PhoneNumber, string? Address);
public sealed record DebtStatementBalance(decimal Principal, decimal Interest, decimal OverdueInterest)
{
    public decimal Total => Principal + Interest + OverdueInterest;
}

// Kind: PURCHASE, MANUAL_DEBT, INTEREST, OVERDUE_INTEREST, PAYMENT, RETURN, REDUCTION. Reference: the document a person can look
// up (order, receipt, return or debt number); null for interest, which is one line per calendar month. Balance: owed after it.
public sealed record DebtStatementLine(DateOnly Date, string Kind, string? Reference, string? Detail, decimal Increase,
    decimal Decrease, decimal Balance);

// Every column adds up: opening + purchases + interest + overdue interest − payments − returns − reductions = closing.
public sealed record DebtStatementTotals(decimal Purchases, decimal Interest, decimal OverdueInterest, decimal Payments,
    decimal Returns, decimal Reductions);

public sealed record DebtStatementEntry(Guid DebtEntryId, string EntryNumber, string? OrderNumber, DateOnly IncurredOn,
    DateOnly DueDate, int OverdueDays, decimal Principal, decimal Interest, decimal OverdueInterest)
{
    public decimal Total => Principal + Interest + OverdueInterest;
}

public sealed record DebtStatementResponse(Guid FarmerProfileId, DateOnly FromDate, DateOnly ToDate, DateTimeOffset GeneratedAt,
    DebtStatementParty Store, DebtStatementParty Customer, DebtStatementBalance Opening, IReadOnlyList<DebtStatementLine> Lines,
    DebtStatementTotals Totals, DebtStatementBalance Closing, IReadOnlyList<DebtStatementEntry> OpenEntries, decimal OverdueAmount);

public interface IDebtStatementService
{
    Task<DebtStatementResponse> GetAsync(Guid farmerProfileId, DebtStatementRequest request, CancellationToken token);
}
