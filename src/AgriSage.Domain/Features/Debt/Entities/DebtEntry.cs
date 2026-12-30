using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Debt.Enums;

namespace AgriSage.Domain.Features.Debt.Entities;

// The accepted plan of one payment of a purchase: the terms, its number and the day the goods were received.
public sealed record DebtEntryPlan(CreditTerms Terms, int InstallmentNumber, DateOnly ReceivedOn);

// How an amount splits over what is owed.
public readonly record struct DebtSplit(decimal Principal, decimal Interest, decimal OverdueInterest);

// One concrete receivable obligation; aggregate root for its Actions. Created only by DebtAccount.
// Amount-changing operations (payment, ADJUST, CANCEL) are internal so they always go through DebtAccount,
// which posts the matching Debt Transaction (database design §35.6).
public sealed class DebtEntry : SoftDeletableEntity
{
    private readonly List<DebtEntryAction> _actions = [];

    private DebtEntry()
    {
    }

    internal DebtEntry(
        Guid debtAccountId,
        string entryNumber,
        DebtEntrySourceType sourceType,
        decimal fulfillmentValue,
        decimal prepaymentAppliedAmount,
        DateOnly dueDate,
        Guid createdBy,
        Guid? orderId = null,
        Guid? deliveryId = null,
        Guid? deliveryAttemptId = null,
        Guid? sourceStockMovementId = null,
        Guid? originCropSeasonId = null,
        string? dueBasis = null,
        DebtEntryPlan? plan = null)
    {
        Guard.NonNegativeMoney(fulfillmentValue);
        Guard.NonNegativeMoney(prepaymentAppliedAmount);

        if (prepaymentAppliedAmount > fulfillmentValue)
        {
            throw new DomainException("Applied prepayment cannot exceed the fulfillment value.");
        }

        var originalAmount = fulfillmentValue - prepaymentAppliedAmount;

        // Debt is created only for an unpaid amount.
        if (originalAmount <= 0)
        {
            throw new DomainException("A debt entry requires an unpaid amount greater than zero.");
        }

        EnsureSourceReferences(sourceType, orderId, deliveryId, sourceStockMovementId);

        DebtAccountId = debtAccountId;
        EntryNumber = Guard.NotNullOrWhiteSpace(entryNumber);
        SourceType = sourceType;
        OrderId = orderId;
        DeliveryId = deliveryId;
        DeliveryAttemptId = deliveryAttemptId;
        SourceStockMovementId = sourceStockMovementId;
        FulfillmentValue = fulfillmentValue;
        PrepaymentAppliedAmount = prepaymentAppliedAmount;
        OriginalAmount = originalAmount;
        OutstandingAmount = originalAmount;
        DueDate = dueDate;
        OriginalDueDate = dueDate;
        OriginCropSeasonId = originCropSeasonId;
        CollectionCropSeasonId = originCropSeasonId;
        DueBasis = string.IsNullOrWhiteSpace(dueBasis) ? null : dueBasis;
        CreatedBy = createdBy;
        Status = DebtEntryStatus.Open;
        if (plan is null) return;
        if (plan.InstallmentNumber < 1 || plan.InstallmentNumber > plan.Terms.Installments)
        {
            throw new DomainException("The instalment number is out of range.");
        }

        PlanType = plan.Terms.Plan;
        InstallmentNumber = plan.InstallmentNumber;
        InstallmentCount = plan.Terms.Installments;
        InterestFreeMonths = plan.Terms.InterestFreeMonths;
        MonthlyInterestRate = plan.Terms.MonthlyRate;
        OverdueMonthlyRate = plan.Terms.OverdueMonthlyRate;
        ReceivedOn = plan.ReceivedOn;
        InterestAccruedThrough = plan.ReceivedOn;
    }

    public DateOnly? IncurredOn { get; private set; }
    public bool IsOpeningDebt { get; private set; }
    public string? ProofFileUrl { get; private set; }

    internal void SetManualEvidence(DateOnly incurredOn, bool opening, string? proof)
    {
        if (SourceType != DebtEntrySourceType.ManualAdjustment || incurredOn > DueDate)
            throw new DomainException("Invalid manual debt dates.");
        if (opening && string.IsNullOrWhiteSpace(proof)) throw new DomainException("Opening debt requires evidence.");
        IncurredOn = incurredOn; IsOpeningDebt = opening; ProofFileUrl = proof;
    }

    public Guid DebtAccountId { get; private set; }

    public string EntryNumber { get; private set; } = null!;

    public Guid? OrderId { get; private set; }

    public Guid? DeliveryId { get; private set; }

    public Guid? DeliveryAttemptId { get; private set; }

    public Guid? SourceStockMovementId { get; private set; }

    public DebtEntrySourceType SourceType { get; private set; }

    public decimal FulfillmentValue { get; private set; }

    public decimal PrepaymentAppliedAmount { get; private set; }

    public decimal OriginalAmount { get; private set; }

    // Everything still owed: principal, in-term interest and overdue interest.
    public decimal OutstandingAmount { get; private set; }

    public decimal InterestOutstanding { get; private set; }

    public decimal OverdueInterestOutstanding { get; private set; }

    public decimal PrincipalOutstanding => OutstandingAmount - InterestOutstanding - OverdueInterestOutstanding;

    // All interest ever added, paid or not.
    public decimal InterestAmount { get; private set; }

    public decimal OverdueInterestAmount { get; private set; }

    // Overdue interest before rounding. Each posting rounds this running total, so daily runs add up to the exact money.
    public decimal OverdueInterestExact { get; private set; }

    // Signed thirds of one millionth of a dong, relative to the existing six-place balance.
    // A two-place monthly percentage divided by 30 days has denominator 300,000.
    public int OverdueInterestCarry { get; private set; }

    // Monthly interest this payment's principal has earned but that is charged evenly in later months. Not owed yet.
    public decimal DeferredInterest { get; private set; }

    // The accepted terms, copied so that later policy changes never touch this debt. Null for debts without a plan (made
    // before the plans existed, manual debts): those never gain interest.
    public CreditPlanType? PlanType { get; private set; }

    public int InstallmentNumber { get; private set; } = 1;

    public int InstallmentCount { get; private set; } = 1;

    public int? InterestFreeMonths { get; private set; }

    public decimal? MonthlyInterestRate { get; private set; }

    public decimal? OverdueMonthlyRate { get; private set; }

    public DateOnly? ReceivedOn { get; private set; }

    // This payment earns no monthly interest after this day, its due date before the owner moved it later without interest for
    // the added months (2026-12-18). Null: it earns until its due date.
    public DateOnly? InterestEndsOn { get; private set; }

    // Month starts inside completed interest-free extensions, retained when charging resumes.
    public DateOnly[]? ExemptMonthStarts { get; private set; }

    public void ResumeAfterCurrentDueDate()
    {
        if (InterestEndsOn is not { } end || ReceivedOn is not { } received) return;
        var exempt = new HashSet<DateOnly>(ExemptMonthStarts ?? []);
        for (var m = 1; CreditInterest.MonthBegins(received, m) is var day && day <= DueDate; m++)
            if (day > end) exempt.Add(day);
        ExemptMonthStarts = exempt.Order().ToArray();
        InterestEndsOn = null;
    }

    public InstallmentBalance BalanceForInterest(decimal principalReduction = 0) =>
        new(InstallmentNumber, DueDate, PrincipalOutstanding - principalReduction, DeferredInterest, InterestEndsOn, ExemptMonthStarts);

    // The last day whose interest is posted; accruing again for it adds nothing.
    public DateOnly? InterestAccruedThrough { get; private set; }

    public CreditTerms? Terms => PlanType is { } plan
        ? CreditTerms.Restore(plan, InstallmentCount, InterestFreeMonths!.Value, MonthlyInterestRate!.Value, OverdueMonthlyRate!.Value)
        : null;

    public DateOnly DueDate { get; private set; }

    // D9: the season the debt arose in (fixed at creation, never changes) and the season it is collected in (moves on
    // rollover). Both are null when no season applied and the credit-tier term was used.
    public Guid? OriginCropSeasonId { get; private set; }

    public Guid? CollectionCropSeasonId { get; private set; }

    // The due date the debt was created with; extensions are measured from it and reports show "debt carried over".
    public DateOnly OriginalDueDate { get; private set; }

    public int RolloverCount { get; private set; }

    // D17: the values the due date was computed from (season, harvest end, grace, cap, or the tier term), as jsonb, so a
    // later change of the season or the credit tier never silently moves an existing debt. Null for legacy entries.
    public string? DueBasis { get; private set; }

    public DebtEntryStatus Status { get; private set; }

    public Guid CreatedBy { get; private set; }

    public IReadOnlyCollection<DebtEntryAction> Actions => _actions.AsReadOnly();

    // DISPUTE does not change the receivable and does not block payments.
    public DebtEntryAction Dispute(string reason, Guid createdBy)
    {
        EnsureNotClosed();

        if (Status == DebtEntryStatus.Disputed)
        {
            throw new DomainException($"Debt entry '{EntryNumber}' is already disputed.");
        }

        Status = DebtEntryStatus.Disputed;

        return AddAction(DebtEntryActionType.Dispute, reason, createdBy);
    }

    // KEEP resolves a dispute with the amount unchanged.
    public DebtEntryAction Keep(string reason, Guid createdBy)
    {
        if (Status != DebtEntryStatus.Disputed)
        {
            throw new DomainException($"Debt entry '{EntryNumber}' is not disputed.");
        }

        RefreshStatus();

        return AddAction(DebtEntryActionType.Keep, reason, createdBy);
    }

    public DebtEntryAction ChangeDueDate(DateOnly newDueDate, string reason, Guid createdBy, DebtReasonCode? reasonCode = null)
    {
        EnsureNotClosed();

        var oldDueDate = DueDate;
        DueDate = newDueDate;

        return AddAction(
            DebtEntryActionType.ChangeDueDate,
            reason,
            createdBy,
            oldDueDate: oldDueDate,
            newDueDate: newDueDate,
            reasonCode: reasonCode);
    }

    // CS-07 / D5: extend an unpaid entry to a later season. Only the collection season and the due date move; the amount,
    // the status, the origin season and the original due date stay. Who may do it (CS-08) and the total extension limit are
    // checked by the application against StoreDebtPolicy, because they depend on the actor's role.
    public DebtEntryAction Rollover(Guid newCropSeasonId, DateOnly newDueDate, DebtReasonCode reasonCode, string note, Guid createdBy)
    {
        EnsureNotClosed();
        if (Status == DebtEntryStatus.Disputed)
        {
            throw new DomainException($"Debt entry '{EntryNumber}' is disputed; resolve the dispute before extending it.");
        }

        if (OutstandingAmount == 0)
        {
            throw new DomainException($"Debt entry '{EntryNumber}' has nothing left to extend.");
        }

        if (PlanType is not (null or CreditPlanType.SeasonEnd))
        {
            throw new DomainException($"Debt entry '{EntryNumber}' is not paid at the season end; only the owner can change its due date.");
        }

        Guard.NotEmpty(newCropSeasonId);
        if (newCropSeasonId == CollectionCropSeasonId)
        {
            throw new DomainException("A rollover moves the debt to another season.");
        }

        if (newDueDate <= DueDate)
        {
            throw new DomainException("A rollover must move the due date later.");
        }

        if (!DebtReasonCodes.AllowsRollover(reasonCode))
        {
            throw new DomainException($"Reason code {reasonCode} cannot justify a rollover.");
        }

        var oldSeason = CollectionCropSeasonId;
        var oldDueDate = DueDate;
        var action = AddAction(DebtEntryActionType.Rollover, note, createdBy, oldDueDate: oldDueDate, newDueDate: newDueDate,
            oldCropSeasonId: oldSeason, newCropSeasonId: newCropSeasonId, reasonCode: reasonCode);
        CollectionCropSeasonId = newCropSeasonId;
        DueDate = newDueDate;
        RolloverCount++;
        return action;
    }

    // A hardship reschedule of an instalment purchase (2026-12-18): this unpaid payment moves later by whole months. The
    // caller moves every unpaid payment of the purchase together and decides about interest (StopInterestAfter).
    public DebtEntryAction Reschedule(int months, DebtReasonCode reasonCode, string reason, Guid createdBy)
    {
        EnsureNotClosed();
        if (PlanType != CreditPlanType.Installments)
            throw new DomainException($"Debt entry '{EntryNumber}' is not an instalment; only instalment purchases are rescheduled.");
        if (Status == DebtEntryStatus.Disputed)
            throw new DomainException($"Debt entry '{EntryNumber}' is disputed; resolve the dispute before rescheduling it.");
        if (OutstandingAmount == 0) throw new DomainException($"Debt entry '{EntryNumber}' has nothing left to reschedule.");
        if (months is < 1 or > 3) throw new DomainException("A reschedule moves the payments by 1 to 3 months.");
        if (!DebtReasonCodes.AllowsRollover(reasonCode))
            throw new DomainException($"Reason code {reasonCode} cannot justify a reschedule.");
        var oldDueDate = DueDate;
        DueDate = DueDate.AddMonths(months);
        return AddAction(DebtEntryActionType.ChangeDueDate, reason, createdBy, oldDueDate: oldDueDate, newDueDate: DueDate,
            reasonCode: reasonCode);
    }

    // This payment earns no monthly interest after this day (its due date before a reschedule without interest); an earlier
    // end already set stays.
    public void StopInterestAfter(DateOnly day)
    {
        if (InterestEndsOn is null || day < InterestEndsOn) InterestEndsOn = day;
    }

    // Moves the accrual day; a disputed debt is moved without interest, so the disputed days never cost anything.
    internal void AccruedTo(DateOnly today) => InterestAccruedThrough = today;

    internal void DeferInterest(decimal amount) => DeferredInterest = amount;

    internal void AddInterest(decimal amount)
    {
        Guard.PositiveMoney(amount);
        InterestAmount += amount;
        InterestOutstanding += amount;
        OutstandingAmount += amount;
    }

    // Returns the whole dong the running total grew by; 0 while it has not reached the next dong.
    internal decimal AddOverdueInterest(decimal exact)
    {
        var increment = decimal.Round(exact, 6, MidpointRounding.AwayFromZero);
        var thirds = OverdueInterestCarry + (int)decimal.Round((exact - increment) * 3_000_000m);
        var correction = Math.Sign(thirds) * (Math.Abs(thirds) / 2);
        OverdueInterestCarry = thirds - correction * 3;
        OverdueInterestExact += increment + correction / 1_000_000m;
        var added = CostRounding.RoundMoney(OverdueInterestExact + OverdueInterestCarry / 3_000_000m) - OverdueInterestAmount;
        OverdueInterestAmount += added;
        OverdueInterestOutstanding += added;
        OutstandingAmount += added;
        return added;
    }

    // Interest first, then principal.
    public DebtSplit PreviewPayment(decimal amount)
    {
        EnsureNotClosed();
        Guard.PositiveMoney(amount);
        EnsureWithinOutstanding(amount);
        var interest = Math.Min(amount, InterestOutstanding);
        var overdue = Math.Min(amount - interest, OverdueInterestOutstanding);
        return new(amount - interest - overdue, interest, overdue);
    }

    private DebtSplit Settle(decimal amount)
    {
        var split = PreviewPayment(amount);
        InterestOutstanding -= split.Interest;
        OverdueInterestOutstanding -= split.OverdueInterest;
        OutstandingAmount -= amount;
        return split;
    }

    // Returned goods take off principal only: interest that already arose stays owed.
    internal void ApplyReturn(decimal amount)
    {
        EnsureNotClosed();
        Guard.PositiveMoney(amount);
        if (amount > PrincipalOutstanding)
        {
            throw new DomainException($"Amount {amount} exceeds the unpaid principal {PrincipalOutstanding}.");
        }

        OutstandingAmount -= amount;
        if (Status != DebtEntryStatus.Disputed)
        {
            RefreshStatus();
        }
    }

    internal void RestorePayment(DebtTransaction payment)
    {
        if (!Enum.TryParse<DebtEntryStatus>(payment.PreviousDebtStatus, out var previous)
            || previous is not (DebtEntryStatus.Open or DebtEntryStatus.Adjusted or DebtEntryStatus.Disputed or DebtEntryStatus.PartiallyPaid)
            || Status == DebtEntryStatus.Cancelled || payment.PrincipalDelta > 0 || payment.InterestDelta > 0
            || payment.OverdueInterestDelta > 0 || PrincipalOutstanding - payment.PrincipalDelta > OriginalAmount
            || InterestOutstanding - payment.InterestDelta > InterestAmount
            || OverdueInterestOutstanding - payment.OverdueInterestDelta > OverdueInterestAmount)
            throw new DomainException("Cannot restore this debt payment.");
        OutstandingAmount -= payment.AmountDelta;
        InterestOutstanding -= payment.InterestDelta;
        OverdueInterestOutstanding -= payment.OverdueInterestDelta;
        Status = previous;
    }

    internal DebtSplit ApplyPayment(decimal amount)
    {
        EnsureNotClosed();
        EnsureWithinOutstanding(amount);

        var split = Settle(amount);

        // A dispute stays open until KEEP / ADJUST / CANCEL, even while payments arrive.
        if (Status != DebtEntryStatus.Disputed)
        {
            RefreshStatus();
        }

        return split;
    }

    // ADJUST only decreases the outstanding amount; returns the action the Debt Transaction references.
    internal (DebtEntryAction Action, DebtSplit Split) Adjust(decimal decreaseAmount, string reason, Guid createdBy, DebtReasonCode? reasonCode = null)
    {
        EnsureNotClosed();
        EnsureReductionCode(reasonCode);
        EnsureWithinOutstanding(decreaseAmount);

        var previous = OutstandingAmount;
        var split = Settle(decreaseAmount);
        Status = OutstandingAmount > 0 ? DebtEntryStatus.Adjusted : DebtEntryStatus.Paid;

        return (AddAction(
            DebtEntryActionType.Adjust,
            reason,
            createdBy,
            previousOutstanding: previous,
            adjustment: -decreaseAmount,
            resultingOutstanding: OutstandingAmount,
            reasonCode: reasonCode), split);
    }

    // CANCEL removes the whole remaining receivable.
    internal (DebtEntryAction Action, DebtSplit Split) Cancel(string reason, Guid createdBy, DebtReasonCode? reasonCode = null)
    {
        EnsureNotClosed();
        EnsureReductionCode(reasonCode);

        if (OutstandingAmount == 0)
        {
            throw new DomainException($"Debt entry '{EntryNumber}' has no outstanding amount to cancel.");
        }

        var previous = OutstandingAmount;
        var split = Settle(previous);
        Status = DebtEntryStatus.Cancelled;

        return (AddAction(
            DebtEntryActionType.Cancel,
            reason,
            createdBy,
            previousOutstanding: previous,
            adjustment: -previous,
            resultingOutstanding: 0,
            reasonCode: reasonCode), split);
    }

    // Debt entries are never deleted; they are paid, adjusted or cancelled.
    protected override void EnsureCanBeDeleted() =>
        throw new DomainException("Debt entries cannot be deleted; adjust or cancel them.");

    private static void EnsureSourceReferences(
        DebtEntrySourceType sourceType,
        Guid? orderId,
        Guid? deliveryId,
        Guid? sourceStockMovementId)
    {
        var valid = sourceType switch
        {
            DebtEntrySourceType.Delivery => orderId is not null && deliveryId is not null && sourceStockMovementId is not null,
            DebtEntrySourceType.Pickup => orderId is not null && sourceStockMovementId is not null,
            _ => true
        };

        if (!valid)
        {
            throw new DomainException($"A {sourceType} debt entry is missing its required source references.");
        }
    }

    private DebtEntryAction AddAction(
        DebtEntryActionType actionType,
        string reason,
        Guid createdBy,
        decimal? previousOutstanding = null,
        decimal? adjustment = null,
        decimal? resultingOutstanding = null,
        DateOnly? oldDueDate = null,
        DateOnly? newDueDate = null,
        Guid? oldCropSeasonId = null,
        Guid? newCropSeasonId = null,
        DebtReasonCode? reasonCode = null)
    {
        var action = new DebtEntryAction(
            Id,
            actionType,
            reason,
            createdBy,
            previousOutstanding,
            adjustment,
            resultingOutstanding,
            oldDueDate,
            newDueDate,
            oldCropSeasonId,
            newCropSeasonId,
            reasonCode);

        _actions.Add(action);

        return action;
    }

    // D7: a missing code is still accepted here (legacy callers); the application makes it mandatory for new actions.
    private static void EnsureReductionCode(DebtReasonCode? reasonCode)
    {
        if (reasonCode is { } code && !DebtReasonCodes.AllowsReduction(code))
        {
            throw new DomainException($"Reason code {code} cannot justify reducing a debt.");
        }
    }

    private void EnsureWithinOutstanding(decimal amount)
    {
        Guard.PositiveMoney(amount);

        if (amount > OutstandingAmount)
        {
            throw new DomainException($"Amount {amount} exceeds the outstanding amount {OutstandingAmount}.");
        }
    }

    private void EnsureNotClosed()
    {
        if (Status is DebtEntryStatus.Paid or DebtEntryStatus.Cancelled)
        {
            throw new DomainException($"Debt entry '{EntryNumber}' is {Status} and can no longer change.");
        }
    }

    private void RefreshStatus() =>
        Status = OutstandingAmount == 0 ? DebtEntryStatus.Paid
            : OutstandingAmount < OriginalAmount + InterestAmount + OverdueInterestAmount ? DebtEntryStatus.PartiallyPaid
            : DebtEntryStatus.Open;
}
