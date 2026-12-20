using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Debt.Enums;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Payments.Entities;
using AgriSage.Domain.Features.Payments.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Debt;

public sealed class DebtRepaymentPosting(IAgriSageDbContext db, IRowLockService locks,
    IDateTimeProvider clock) : IDebtRepaymentPosting
{
    public async Task<IReadOnlyList<DebtAllocationResult>> ApplyAsync(Payment payment,
        IReadOnlyList<RequestedDebtAllocation>? requested, Guid? actorId, CancellationToken token)
    {
        if (payment.Status != PaymentStatus.Paid || payment.PaymentContext != PaymentContext.DebtRepayment
            || payment.PayerFarmerProfileId is not { } farmer)
            throw new BusinessRuleException("A paid debt repayment must name its customer.");
        await locks.LockFarmerProfileAsync(farmer, token);
        // Caller locks Payment before loading its allocations; a fully allocated retry has no new work.
        if (payment.UnallocatedAmount == 0) return payment.Allocations.Where(a => a.IsActive && a.DebtEntryId != null)
            .Select(a => new DebtAllocationResult(a.DebtEntryId!.Value, a.Id, a.AllocatedAmount)).ToList();
        var account = await db.DebtAccounts.SingleOrDefaultAsync(a => a.StoreId == payment.StoreId && a.FarmerProfileId == farmer, token)
            ?? throw new BusinessRuleException("The customer has no debt account in this store.");
        await db.AccrueInterestAsync(account, clock.UtcNow, token);
        var entries = await db.DebtEntries.Where(e => e.DebtAccountId == account.Id && e.OutstandingAmount > 0
            && e.Status != DebtEntryStatus.Paid && e.Status != DebtEntryStatus.Cancelled)
            .OrderBy(e => e.DueDate).ThenBy(e => e.CreatedAt).ThenBy(e => e.Id).ToListAsync(token);
        var allocations = Split(entries, payment.UnallocatedAmount, requested);
        if (allocations.Sum(a => a.Amount) != payment.UnallocatedAmount)
            throw new BusinessRuleException("Allocations must uniquely target open debts and cover the entire payment.");
        var result = new List<DebtAllocationResult>();
        foreach (var a in allocations)
        {
            var entry = entries.Single(e => e.Id == a.DebtEntryId);
            var allocation = payment.AllocateToDebtEntry(entry.Id, a.Amount, clock.UtcNow, actorId);
            db.PaymentAllocations.Add(allocation);
            db.DebtTransactions.Add(account.ApplyPayment(entry, allocation, clock.UtcNow, actorId));
            result.Add(new(entry.Id, allocation.Id, a.Amount));
        }
        await db.CloseSettledAsync(entries, clock.UtcNow, token);
        return result;
    }

    // Both callers load in the same database order (due date, created time, UUID).
    internal static List<RequestedDebtAllocation> Split(IReadOnlyList<DebtEntry> entries, decimal amount,
        IReadOnlyList<RequestedDebtAllocation>? requested)
    {
        if (requested is null)
        {
            var result = new List<RequestedDebtAllocation>();
            foreach (var entry in entries)
            {
                if (amount == 0) break;
                if (entry.OutstandingAmount <= 0) continue;
                var take = Math.Min(amount, entry.OutstandingAmount);
                result.Add(new(entry.Id, take));
                amount -= take;
            }
            return result;
        }

        var byId = entries.ToDictionary(e => e.Id);
        if (requested.Count == 0 || requested.Select(a => a.DebtEntryId).Distinct().Count() != requested.Count
            || requested.Any(a => a.Amount <= 0 || !Credit.CreditMoney.Valid(a.Amount)
                || !byId.TryGetValue(a.DebtEntryId, out var target) || a.Amount > target.OutstandingAmount))
            throw new BusinessRuleException("Debt allocation exceeds the customer's current outstanding debt.");
        if (requested.Sum(a => a.Amount) != amount)
            throw new BusinessRuleException("Allocations must uniquely target open debts and cover the entire payment.");
        return requested.ToList();
    }
}
