using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Customers;
using AgriSage.Application.Features.Debt;
using AgriSage.Domain.Features.Debt.Enums;
using AgriSage.Domain.Features.Payments.Enums;
using AgriSage.Domain.Features.Returns.Enums;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Payments;

public sealed record ReverseDebtPaymentRequest(string Reason);

public sealed class ReverseDebtPaymentRequestValidator : AbstractValidator<ReverseDebtPaymentRequest>
{
    public ReverseDebtPaymentRequestValidator() => RuleFor(r => r.Reason).NotEmpty().MaximumLength(500);
}

public interface IDebtPaymentReversalService
{
    Task<PaymentResponse> ReverseAsync(Guid id, ReverseDebtPaymentRequest request, CancellationToken token);
}

// F3.24: the owner takes back a debt repayment that staff recorded by mistake (wrong amount, wrong customer, a transfer
// confirmed for money that never arrived). One transaction: the payment is CANCELLED, its allocations are REVERSED, and every
// debt it had paid gets back exactly the principal and interest it took.
public sealed class DebtPaymentReversalService(IAgriSageDbContext db, IRowLockService locks, CustomerWrites access,
    IDateTimeProvider clock, PaymentQueries queries, AuditTrail audit) : IDebtPaymentReversalService
{
    // Raises what a customer owes, so it needs the same owner-only permission as every other debt correction.
    private const string Permission = "DEBT.ADJUST";

    public async Task<PaymentResponse> ReverseAsync(Guid id, ReverseDebtPaymentRequest request, CancellationToken token)
    {
        var actor = await access.OwnerActorAsync(Permission, token);
        var reason = Texts.Clean(request.Reason) ?? throw new BusinessRuleException("Reversing a repayment requires a reason.");
        var store = await ActiveStore.GetIdAsync(db, token);
        await using var tx = await db.BeginTransactionAsync(token);
        await locks.LockStoreAsync(store, token);
        await locks.LockPaymentAsync(id, token);
        var payment = await db.Payments.Include(p => p.Allocations).SingleOrDefaultAsync(p => p.Id == id && p.StoreId == store, token)
            ?? throw new NotFoundException("Payment", id);
        if (payment.PaymentContext != PaymentContext.DebtRepayment || payment.PayerFarmerProfileId is not { } farmer)
            throw new BusinessRuleException("Only a debt repayment can be reversed.");
        if (payment.PaymentMethod == PaymentMethod.PayOs)
            throw new BusinessRuleException("A payOS repayment was really received; it cannot be reversed.");
        // A repeated request after a lost answer finds its work done.
        if (payment.Status == PaymentStatus.Cancelled && payment.Allocations.Any(a => a.Status == PaymentAllocationStatus.Reversed))
        {
            await tx.CommitAsync(token);
            return await queries.GetAsync(id, null, token);
        }

        if (payment.Status != PaymentStatus.Paid)
            throw new BusinessRuleException("Only a confirmed repayment without a refund can be reversed.");
        await locks.LockFarmerProfileAsync(farmer, token);

        var now = clock.UtcNow;
        var allocations = payment.Allocations.Where(a => a.IsActive).ToList();
        var allocationIds = allocations.Select(a => a.Id).ToList();
        var entryIds = allocations.Select(a => a.DebtEntryId!.Value).ToList();
        await EnsureNoLaterReturnAsync(id, entryIds, payment.ConfirmedAt!.Value, token);

        var account = await db.DebtAccounts.SingleAsync(a => a.StoreId == store && a.FarmerProfileId == farmer, token);
        // The other open debts first earn the interest of the days up to now, on the balances they really had.
        await db.AccrueInterestAsync(account, now, token);
        var entries = await db.DebtEntries.Where(e => entryIds.Contains(e.Id)).ToListAsync(token);
        if (entries.Any(e => e.Status == DebtEntryStatus.Cancelled))
            throw new BusinessRuleException("A debt of this repayment was written off afterwards; the repayment cannot be reversed.");
        var posted = await db.DebtTransactions.Where(t => t.PaymentAllocationId != null && allocationIds.Contains(t.PaymentAllocationId.Value))
            .ToListAsync(token);
        var before = account.CurrentBalance;
        var bankCode = payment.BankTransactionCode;
        foreach (var line in posted)
        {
            db.DebtTransactions.Add(account.ReversePayment(entries.Single(e => e.Id == line.DebtEntryId), line, reason, actor, now,
                BusinessCalendar.Today(now)));
        }

        payment.ReverseMistakenRepayment(actor, now, reason);
        audit.Record("PAYMENT_REVERSED", "PAYMENT", id, store,
            new { Status = "PAID", payment.ConfirmedAt, payment.ConfirmedBy, BankTransactionCode = bankCode, Balance = before },
            new
            {
                Status = "CANCELLED", payment.PaymentNumber, payment.Amount, payment.PayerFarmerProfileId, Balance = account.CurrentBalance,
                EntryNumbers = entries.Select(e => e.EntryNumber).Order().ToList(),
            }, reason);
        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("The customer's debt changed at the same time; try again.");
        }

        await tx.CommitAsync(token);
        return await queries.GetAsync(id, null, token);
    }

    // Goods returned after the repayment were settled against the debt as it was then: part of the money may already have gone
    // back to the customer. Taking the repayment away now would charge that part twice.
    private async Task EnsureNoLaterReturnAsync(Guid paymentId, List<Guid> entryIds, DateTimeOffset paidAt, CancellationToken token)
    {
        var orders = db.DebtEntries.Where(e => entryIds.Contains(e.Id) && e.OrderId != null).Select(e => e.OrderId!.Value);
        var refunded = await db.Refunds.AsNoTracking().AnyAsync(r => r.OriginalPaymentId == paymentId
            && (r.Status == RefundStatus.Pending || r.Status == RefundStatus.Completed), token);
        var returned = await db.SalesReturns.AsNoTracking().AnyAsync(r => orders.Contains(r.OrderId) && r.ReceivedAt != null
            && r.CancelledAt == null && (r.CompletedAt == null || r.CompletedAt >= paidAt), token);
        if (refunded || returned)
            throw new BusinessRuleException("Goods of this debt were returned or exchanged after the repayment; it cannot be reversed.");
    }
}
