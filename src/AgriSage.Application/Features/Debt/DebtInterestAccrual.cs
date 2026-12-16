using AgriSage.Application.Common;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Common;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Debt.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Debt;

public static class DebtInterestAccrual
{
    // Brings the interest of one account up to date. The caller holds the Farmer lock and saves. Every debt change runs this
    // first, because interest is computed on the principal, due dates and disputes as they were until now.
    public static async Task AccrueInterestAsync(this IAgriSageDbContext db, DebtAccount account, DateTimeOffset now, CancellationToken token)
    {
        var today = BusinessCalendar.Today(now);
        var entries = await db.DebtEntries.Where(e => e.DebtAccountId == account.Id && e.PlanType != null
            && e.InterestAccruedThrough < today && e.Status != DebtEntryStatus.Paid && e.Status != DebtEntryStatus.Cancelled).ToListAsync(token);
        if (entries.Count == 0) return;
        // Payments already made still carry a part of the evenly spread interest of their purchase.
        var purchases = entries.Select(e => e.SourceStockMovementId).Distinct().ToList();
        entries.AddRange(await db.DebtEntries.Where(e => e.DebtAccountId == account.Id && e.PlanType != null
            && e.Status == DebtEntryStatus.Paid && e.DeferredInterest > 0 && purchases.Contains(e.SourceStockMovementId)).ToListAsync(token));
        db.DebtTransactions.AddRange(account.AccrueInterest(entries, today, now));
    }

    public static async Task AccrueInterestAsync(this IAgriSageDbContext db, Guid store, IReadOnlyCollection<Guid> farmers, DateTimeOffset now,
        CancellationToken token)
    {
        foreach (var account in await db.DebtAccounts.Where(a => a.StoreId == store && farmers.Contains(a.FarmerProfileId)).ToListAsync(token))
            await db.AccrueInterestAsync(account, now, token);
    }
}

// The daily interest update. The worker runs it every hour; an account already updated today has nothing due, so a missed
// day or a failed customer is caught up by the next run with the same money.
public sealed class DebtInterestJob(IAgriSageDbContext db, IRowLockService locks, IDateTimeProvider clock)
{
    public async Task<IReadOnlyList<Guid>> DueAccountsAsync(CancellationToken token)
    {
        var today = BusinessCalendar.Today(clock.UtcNow);
        return await db.DebtEntries.AsNoTracking().Where(e => e.PlanType != null && e.InterestAccruedThrough < today
                && e.Status != DebtEntryStatus.Paid && e.Status != DebtEntryStatus.Cancelled)
            .Select(e => e.DebtAccountId).Distinct().OrderBy(id => id).ToListAsync(token);
    }

    public async Task AccrueAsync(Guid accountId, CancellationToken token)
    {
        await using var tx = await db.BeginTransactionAsync(token);
        var farmer = await db.DebtAccounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => a.FarmerProfileId).SingleAsync(token);
        await locks.LockFarmerProfileAsync(farmer, token);
        await db.AccrueInterestAsync(await db.DebtAccounts.SingleAsync(a => a.Id == accountId, token), clock.UtcNow, token);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
    }
}
