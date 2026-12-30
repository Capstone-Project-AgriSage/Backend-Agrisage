using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Payments;
using AgriSage.Domain.Features.Debt.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Debt;

// F3.25: the debt statement of one customer over a period, to be printed, checked and signed by both sides ("biên bản đối
// chiếu công nợ"). Read only and built from the ledger alone, so it also answers for a day in the past. A receipt taken back as
// a mistake is left out together with the REVERSAL row that undoes it: the two add up to zero.
public sealed class DebtStatementService(IAgriSageDbContext db, IDateTimeProvider clock) : IDebtStatementService
{
    public async Task<DebtStatementResponse> GetAsync(Guid farmerProfileId, DebtStatementRequest request, CancellationToken token)
    {
        await using var snapshot = await db.BeginSnapshotReadAsync(token);
        var store = await ActiveStore.GetIdAsync(db, token);
        var now = clock.UtcNow;
        var today = BusinessCalendar.Today(now);
        var from = request.FromDate!.Value;
        var to = request.ToDate!.Value < today ? request.ToDate.Value : today;
        if (from > to) throw new BusinessRuleException("The statement cannot start in the future.");
        var account = await db.DebtAccounts.AsNoTracking().Where(a => a.StoreId == store && a.FarmerProfileId == farmerProfileId)
            .Select(a => new { a.Id, a.FarmerProfile.UserId, a.FarmerProfile.User.FullName, a.FarmerProfile.User.PhoneNumber })
            .SingleOrDefaultAsync(token) ?? throw new NotFoundException("Customer debt account", farmerProfileId);

        var start = BusinessCalendar.StartOfDay(from);
        var end = BusinessCalendar.StartOfDay(to.AddDays(1));
        var ledger = db.DebtTransactions.AsNoTracking()
            .Where(t => t.DebtAccountId == account.Id && t.Status == DebtTransactionStatus.Posted && t.OccurredAt < end
                && t.ReversalOfTransactionId == null && !db.DebtTransactions.Any(r => r.ReversalOfTransactionId == t.Id));
        var opening = await BalanceAsync(ledger.Where(t => t.OccurredAt < start), token);
        var rows = await ledger.Where(t => t.OccurredAt >= start).OrderBy(t => t.OccurredAt).ThenBy(t => t.Id)
            .Select(t => new Row(t.Id, t.TransactionType, t.OccurredAt, t.AmountDelta, t.InterestDelta, t.OverdueInterestDelta,
                db.DebtEntries.Where(e => e.Id == t.DebtEntryId).Select(e => e.EntryNumber).FirstOrDefault(),
                db.Orders.IgnoreQueryFilters().Where(o => o.Id == db.DebtEntries.Where(e => e.Id == t.DebtEntryId).Select(e => e.OrderId).FirstOrDefault())
                    .Select(o => o.OrderNumber).FirstOrDefault(),
                db.PaymentAllocations.Where(a => a.Id == t.PaymentAllocationId).Select(a => (Guid?)a.PaymentId).FirstOrDefault(),
                db.SalesReturns.Where(r => r.Id == t.SalesReturnId).Select(r => r.ReturnNumber).FirstOrDefault(),
                db.DebtEntryActions.Where(a => a.Id == t.DebtEntryActionId).Select(a => a.Reason).FirstOrDefault(), t.Note))
            .ToListAsync(token);
        var paymentIds = rows.Where(r => r.PaymentId != null).Select(r => r.PaymentId!.Value).Distinct().ToList();
        var payments = await db.Payments.AsNoTracking().Where(p => paymentIds.Contains(p.Id))
            .Select(p => new { p.Id, p.PaymentNumber, p.PaymentMethod }).ToDictionaryAsync(p => p.Id, token);

        // One line per document, as a person reads it: the payments of one purchase, one receipt over several debts, and the
        // interest of one month over all debts (overdue interest alone posts a row per debt per day).
        var balance = opening.Total;
        var lines = rows.GroupBy(r => r.Type switch
            {
                DebtTransactionType.Interest or DebtTransactionType.OverdueInterest =>
                    (r.Type, BusinessCalendar.Today(r.OccurredAt).ToString("MM/yyyy")),
                DebtTransactionType.Payment => (r.Type, r.PaymentId.ToString()),
                DebtTransactionType.CreditSale => (r.Type, $"{r.OrderNumber} {r.OccurredAt:O}"),
                DebtTransactionType.Return => (r.Type, r.ReturnNumber),
                _ => (r.Type, r.Id.ToString()),
            })
            .Select(g => new { Type = g.Key.Item1, Period = g.Key.Item2, Last = g.Last(), Amount = g.Sum(r => r.Amount), Count = g.Count() })
            .OrderBy(g => g.Last.OccurredAt).ThenBy(g => g.Last.Id).ToList()
            .Select(g =>
            {
                balance += g.Amount;
                var receipt = g.Last.PaymentId is { } id ? payments[id] : null;
                var (kind, reference, detail) = g.Type switch
                {
                    DebtTransactionType.CreditSale => ("PURCHASE", g.Last.OrderNumber ?? g.Last.EntryNumber, g.Count > 1 ? $"{g.Count}" : null),
                    DebtTransactionType.AdjustmentIn => ("MANUAL_DEBT", g.Last.EntryNumber, g.Last.Note),
                    DebtTransactionType.Interest => ("INTEREST", null, g.Period),
                    DebtTransactionType.OverdueInterest => ("OVERDUE_INTEREST", null, g.Period),
                    DebtTransactionType.Payment => ("PAYMENT", receipt!.PaymentNumber, PaymentText.Format(receipt.PaymentMethod)),
                    DebtTransactionType.Return => ("RETURN", g.Last.ReturnNumber, g.Last.OrderNumber),
                    _ => ("REDUCTION", g.Last.EntryNumber, g.Last.Reason),
                };
                return new DebtStatementLine(BusinessCalendar.Today(g.Last.OccurredAt), kind, reference, detail,
                    Math.Max(0, g.Amount), Math.Max(0, -g.Amount), balance);
            }).ToList();
        decimal Sum(params DebtTransactionType[] types) => rows.Where(r => types.Contains(r.Type)).Sum(r => r.Amount);
        var totals = new DebtStatementTotals(Sum(DebtTransactionType.CreditSale, DebtTransactionType.AdjustmentIn),
            Sum(DebtTransactionType.Interest), Sum(DebtTransactionType.OverdueInterest), -Sum(DebtTransactionType.Payment),
            -Sum(DebtTransactionType.Return), -Sum(DebtTransactionType.AdjustmentOut));
        var closing = new DebtStatementBalance(opening.Principal + rows.Sum(r => r.Amount - r.Interest - r.OverdueInterest),
            opening.Interest + rows.Sum(r => r.Interest), opening.OverdueInterest + rows.Sum(r => r.OverdueInterest));

        var open = await OpenEntriesAsync(ledger, to, end, token);
        var shop = await db.Stores.AsNoTracking().SingleAsync(s => s.Id == store, token);
        var home = await db.UserAddresses.AsNoTracking().Where(a => a.UserId == account.UserId)
            .OrderByDescending(a => a.IsDefault).ThenBy(a => a.CreatedAt).FirstOrDefaultAsync(token);
        return new(farmerProfileId, from, to, now,
            new(shop.Name, shop.PhoneNumber, Address(shop.AddressLine, shop.Ward, shop.District, shop.Province)),
            new(account.FullName, account.PhoneNumber, home is null ? null : Address(home.AddressLine, home.Ward, home.District, home.Province)),
            opening, lines, totals, closing, open, open.Where(e => e.OverdueDays > 0).Sum(e => e.Total));
    }

    private async Task<List<DebtStatementEntry>> OpenEntriesAsync(IQueryable<Domain.Features.Debt.Entities.DebtTransaction> ledger,
        DateOnly to, DateTimeOffset end, CancellationToken token)
    {
        var owed = await ledger.Where(t => t.DebtEntryId != null).GroupBy(t => t.DebtEntryId!.Value)
            .Select(g => new { Id = g.Key, Total = g.Sum(t => t.AmountDelta), Interest = g.Sum(t => t.InterestDelta),
                Overdue = g.Sum(t => t.OverdueInterestDelta) })
            .Where(g => g.Total > 0).ToDictionaryAsync(g => g.Id, token);
        var ids = owed.Keys.ToList();
        var entries = await db.DebtEntries.AsNoTracking().Where(e => ids.Contains(e.Id)).Select(e => new
        {
            e.Id, e.EntryNumber, e.ReceivedOn, e.IncurredOn, e.CreatedAt,
            OrderNumber = db.Orders.IgnoreQueryFilters().Where(o => o.Id == e.OrderId).Select(o => o.OrderNumber).FirstOrDefault(),
            // The due date as it stood at the end of the period: later extensions are undone, as in the aging report.
            Due = e.Actions.Where(a => (a.ActionType == DebtEntryActionType.ChangeDueDate || a.ActionType == DebtEntryActionType.Rollover)
                    && a.CreatedAt >= end)
                .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).Select(a => a.OldDueDate).FirstOrDefault() ?? e.DueDate,
        }).ToListAsync(token);
        return entries.OrderBy(e => e.Due).ThenBy(e => e.CreatedAt).ThenBy(e => e.EntryNumber, StringComparer.Ordinal).Select(e =>
        {
            var o = owed[e.Id];
            return new DebtStatementEntry(e.Id, e.EntryNumber, e.OrderNumber, e.IncurredOn ?? e.ReceivedOn ?? BusinessCalendar.Today(e.CreatedAt),
                e.Due, Math.Max(0, to.DayNumber - e.Due.DayNumber), o.Total - o.Interest - o.Overdue, o.Interest, o.Overdue);
        }).ToList();
    }

    private static async Task<DebtStatementBalance> BalanceAsync(IQueryable<Domain.Features.Debt.Entities.DebtTransaction> ledger, CancellationToken token)
    {
        var sum = await ledger.GroupBy(t => t.DebtAccountId).Select(g => new
        {
            Total = g.Sum(t => t.AmountDelta), Interest = g.Sum(t => t.InterestDelta), Overdue = g.Sum(t => t.OverdueInterestDelta),
        }).SingleOrDefaultAsync(token);
        return sum is null ? new(0, 0, 0) : new(sum.Total - sum.Interest - sum.Overdue, sum.Interest, sum.Overdue);
    }

    private static string Address(params string?[] parts) => string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    private sealed record Row(Guid Id, DebtTransactionType Type, DateTimeOffset OccurredAt, decimal Amount, decimal Interest,
        decimal OverdueInterest, string? EntryNumber, string? OrderNumber, Guid? PaymentId, string? ReturnNumber, string? Reason, string? Note);
}
