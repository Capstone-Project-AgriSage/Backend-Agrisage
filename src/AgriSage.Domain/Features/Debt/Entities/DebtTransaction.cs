using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Debt.Enums;

namespace AgriSage.Domain.Features.Debt.Entities;

// Immutable Accounts Receivable ledger row. Created only by DebtAccount, which keeps
// current_balance and balance_after consistent; never edited or deleted. The one change allowed after posting is
// POSTED → REVERSED, when the owner takes back a repayment recorded by mistake.
// Sign convention: positive amount_delta = receivable increases, negative = decreases.
public sealed class DebtTransaction : SoftDeletableChildEntity
{
    private DebtTransaction()
    {
    }

    internal DebtTransaction(
        Guid debtAccountId,
        Guid? debtEntryId,
        DebtTransactionType transactionType,
        decimal amountDelta,
        decimal balanceAfter,
        DateTimeOffset occurredAt,
        Guid? createdBy,
        Guid? paymentAllocationId = null,
        Guid? debtEntryActionId = null,
        string? note = null,
        Guid? salesReturnId = null,
        decimal interestDelta = 0,
        decimal overdueInterestDelta = 0)
    {
        DebtAccountId = debtAccountId;
        DebtEntryId = debtEntryId;
        TransactionType = transactionType;
        AmountDelta = amountDelta;
        BalanceAfter = balanceAfter;
        OccurredAt = occurredAt;
        CreatedBy = createdBy;
        PaymentAllocationId = paymentAllocationId;
        DebtEntryActionId = debtEntryActionId;
        Note = note;
        SalesReturnId = salesReturnId;
        InterestDelta = interestDelta;
        OverdueInterestDelta = overdueInterestDelta;
        Status = DebtTransactionStatus.Posted;
    }

    public Guid DebtAccountId { get; private set; }

    public Guid? DebtEntryId { get; private set; }

    public Guid? PaymentAllocationId { get; private set; }

    // FK to sales_returns (entity introduced in a later task).
    public Guid? SalesReturnId { get; private set; }

    public Guid? DebtEntryActionId { get; private set; }

    public DebtTransactionType TransactionType { get; private set; }

    public decimal AmountDelta { get; private set; }

    // The interest parts of amount_delta; the rest is principal. Their sums over an entry are its unpaid interest.
    public decimal InterestDelta { get; private set; }

    public decimal OverdueInterestDelta { get; private set; }

    public decimal PrincipalDelta => AmountDelta - InterestDelta - OverdueInterestDelta;

    public decimal BalanceAfter { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public DebtTransactionStatus Status { get; private set; }

    public Guid? ReversalOfTransactionId { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public string? Note { get; private set; }

    // A mistaken repayment and its REVERSAL are both REVERSED: together they are zero and neither counts in the POSTED sums.
    internal void MarkReversed()
    {
        if (Status == DebtTransactionStatus.Reversed) throw new DomainException("The debt transaction is already reversed.");
        Status = DebtTransactionStatus.Reversed;
    }

    internal void Reverses(DebtTransaction original)
    {
        ReversalOfTransactionId = original.Id;
        Status = DebtTransactionStatus.Reversed;
    }
}
