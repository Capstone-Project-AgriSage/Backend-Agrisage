using AgriSage.Application.Common;
using AgriSage.Application.Features.Credit;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Common;
using AgriSage.Domain.Features.Debt;
using AgriSage.Domain.Features.Debt.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Reports;

public sealed record StatementPeriod : ReportPeriodRequest;
public sealed class StatementPeriodValidator : ReportPeriodValidator<StatementPeriod> { }

public sealed record CustomerStatement(Guid FarmerId, string Customer, decimal Opening, decimal Issued,
    decimal PaidPrincipal, decimal Returned, decimal Adjustments, decimal Closing, decimal Regular,
    decimal Late, decimal PaidInterest, decimal Waived, decimal ClosingInterest, decimal OpeningInterest)
{
    public decimal Outstanding => Closing + ClosingInterest;
}
public sealed record CreditPosition(Guid FarmerId, string Customer, decimal Limit, decimal Principal, decimal Held, decimal Projected)
{
    public decimal Used => Principal + Held;
    public decimal Available => Math.Max(0m, Limit - Used);
}
public sealed record StatementSeason(string Season, decimal Outstanding);
public sealed record FinancialStatement(DateOnly FromDate, DateOnly ToDate, DateOnly SnapshotDate,
    IReadOnlyList<CustomerStatement> Customers, CustomerStatement Total,
    IReadOnlyList<CreditPosition> Positions, IReadOnlyList<StatementSeason> Seasons, DebtAgingReportResponse Aging,
    SalesReportResponse Sales, PaymentReportResponse Cash)
{
    public IReadOnlyList<DebtByGroupRow> Groups { get; init; } = [];
    public IReadOnlyList<CollectionReceipt> Receipts { get; init; } = [];
    public decimal Projected => Positions.Sum(x => x.Projected);
    public decimal BeforeDiscount => Sales.Totals.FulfilledValue + Sales.Totals.Discount;
}

public interface IFinancialWorkbook
{
    byte[] Export(FinancialStatement report, bool revenue);
}

public sealed class FinancialStatementService(IAgriSageDbContext db, IDateTimeProvider clock, ISalesReportService sales,
    IOperationalReportService payments, IDebtReportService debt)
{
    public async Task<FinancialStatement> ReadAsync(StatementPeriod period, CancellationToken token, bool includeDebtSheets = false)
    {
        await using var snapshot = await db.BeginSnapshotReadAsync(token);
        var store = await ActiveStore.GetIdAsync(db, token);
        var from = period.FromDate!.Value;
        var to = period.ToDate!.Value;
        var start = BusinessCalendar.StartOfDay(from);
        var end = BusinessCalendar.StartOfDay(to.AddDays(1));
        var today = BusinessCalendar.Today(clock.UtcNow);
        var accounts = db.DebtAccounts.AsNoTracking().Where(a => a.StoreId == store);
        var movements = await (from t in db.DebtTransactions.AsNoTracking()
            join a in accounts on t.DebtAccountId equals a.Id
            where t.Status == DebtTransactionStatus.Posted && t.OccurredAt < end
            group t by new { a.FarmerProfileId, Earlier = t.OccurredAt < start, TransactionType = t.TransactionType == DebtTransactionType.Reversal ? DebtTransactionType.Payment : t.TransactionType } into g
            select new { g.Key, Net = g.Sum(x => x.AmountDelta), Interest = g.Sum(x => x.InterestDelta),
                Late = g.Sum(x => x.OverdueInterestDelta) }).ToListAsync(token);
        var names = await (from f in db.FarmerProfiles.AsNoTracking()
            join u in db.Users.AsNoTracking() on f.UserId equals u.Id
            where accounts.Any(a => a.FarmerProfileId == f.Id)
                || db.FarmerCreditProfiles.Any(p => p.StoreId == store && p.FarmerProfileId == f.Id)
            select new { f.Id, u.FullName }).ToDictionaryAsync(x => x.Id, x => x.FullName, token);
        string Name(Guid id) => names.GetValueOrDefault(id) ?? id.ToString();
        var rows = movements.GroupBy(x => x.Key.FarmerProfileId).Select(group =>
        {
            var current = group.Where(x => !x.Key.Earlier).ToList();
            decimal Principal(DebtTransactionType type) => current.Where(x => x.Key.TransactionType == type)
                .Sum(x => x.Net - x.Interest - x.Late);
            decimal Interest(DebtTransactionType type) => current.Where(x => x.Key.TransactionType == type)
                .Sum(x => x.Interest + x.Late);
            var opening = group.Where(x => x.Key.Earlier).Sum(x => x.Net - x.Interest - x.Late);
            var closing = group.Sum(x => x.Net - x.Interest - x.Late);
            var issued = Principal(DebtTransactionType.CreditSale) + Principal(DebtTransactionType.AdjustmentIn);
            var paid = -Principal(DebtTransactionType.Payment);
            var returned = -Principal(DebtTransactionType.Return);
            return new CustomerStatement(group.Key, Name(group.Key), opening, issued, paid, returned,
                closing - opening - issued + paid + returned, closing, Interest(DebtTransactionType.Interest),
                Interest(DebtTransactionType.OverdueInterest), -Interest(DebtTransactionType.Payment),
                -Interest(DebtTransactionType.AdjustmentOut), group.Sum(x => x.Interest + x.Late),
                group.Where(x => x.Key.Earlier).Sum(x => x.Interest + x.Late));
        }).OrderBy(x => x.Customer).ThenBy(x => x.FarmerId).ToList();
        var total = new CustomerStatement(Guid.Empty, "Tổng", rows.Sum(x => x.Opening), rows.Sum(x => x.Issued),
            rows.Sum(x => x.PaidPrincipal), rows.Sum(x => x.Returned), rows.Sum(x => x.Adjustments),
            rows.Sum(x => x.Closing), rows.Sum(x => x.Regular), rows.Sum(x => x.Late), rows.Sum(x => x.PaidInterest),
            rows.Sum(x => x.Waived), rows.Sum(x => x.ClosingInterest), rows.Sum(x => x.OpeningInterest));

        // Current snapshots are deliberately separate from the period ledger.
        var principal = CreditPrincipal.ForStore(db, store);
        var balances = await accounts.ToDictionaryAsync(a => a.FarmerProfileId, a => a.Id, token);
        var amounts = await principal.GroupBy(x => x.FarmerId).Select(g => new { Id = g.Key, Amount = g.Sum(x => x.Amount) })
            .ToDictionaryAsync(x => x.Id, x => x.Amount, token);
        var held = CreditPrincipal.ActiveReservations(db, store);
        var limits = await db.FarmerCreditProfiles.AsNoTracking().Where(p => p.StoreId == store)
            .Select(p => new { p.FarmerProfileId, p.CreditLimit, Held = held
                .Where(h => h.FarmerCreditProfileId == p.Id).Sum(h => h.AmountReserved - h.AmountConsumed - h.AmountReleased) })
            .ToDictionaryAsync(x => x.FarmerProfileId, token);
        var entries = from e in db.DebtEntries.AsNoTracking() join a in accounts on e.DebtAccountId equals a.Id
                      where e.Status != DebtEntryStatus.Cancelled select new { Entry = e, a.FarmerProfileId };
        var plans = await entries.Where(x => x.Entry.PlanType != null && x.Entry.PlanType != CreditPlanType.EndOfMonth
            && x.Entry.Status != DebtEntryStatus.Disputed
            && (x.Entry.OutstandingAmount > 0 || x.Entry.DeferredInterest > 0)).ToListAsync(token);
        var projected = new Dictionary<Guid, decimal>();
        foreach (var purchase in plans.GroupBy(x => (x.FarmerProfileId, x.Entry.SourceStockMovementId, x.Entry.DeliveryAttemptId, ManualId: x.Entry.SourceStockMovementId == null ? x.Entry.Id : (Guid?)null)))
        {
            var parts = purchase.Select(x => x.Entry).ToList();
            var first = parts[0];
            if (parts.Where(x => x.OutstandingAmount > 0).Max(x => x.InterestAccruedThrough) is not { } through) continue;
            var id = purchase.Key.FarmerProfileId;
            projected[id] = projected.GetValueOrDefault(id) + CreditInterest.Upcoming(first.Terms!, first.ReceivedOn!.Value,
                parts.Select(e => e.BalanceForInterest()).ToList(), through).Values.Sum();
        }
        var positions = balances.Keys.Union(limits.Keys).Select(id => new CreditPosition(id, Name(id),
            limits.GetValueOrDefault(id)?.CreditLimit ?? 0, amounts.GetValueOrDefault(id),
            limits.GetValueOrDefault(id)?.Held ?? 0, projected.GetValueOrDefault(id))).OrderBy(x => x.Customer).ToList();
        var seasons = await (from x in entries
            join s in db.CropSeasons.Where(s => s.StoreId == store) on x.Entry.CollectionCropSeasonId equals s.Id into matches
            from s in matches.DefaultIfEmpty()
            group x by new { x.Entry.CollectionCropSeasonId, s.Name } into g
            select new StatementSeason(g.Key.Name ?? "Ngoài vụ", g.Sum(x => x.Entry.OutstandingAmount))).ToListAsync(token);
        var aging = await debt.AgingAsync(new(), token);
        var sale = await sales.GetAsync(new() { FromDate = from, ToDate = to }, token);
        var cash = await payments.PaymentsAsync(new() { FromDate = from, ToDate = to, GroupBy = "METHOD" }, token);
        var report = new FinancialStatement(from, to, today, rows, total, positions, seasons, aging, sale, cash);
        if (includeDebtSheets)
        {
            var collections = await debt.CollectionsAsync(new() { FromDate = from, ToDate = to }, token);
            report = report with { Groups = (await debt.GroupsAsync(token)).Rows, Receipts = collections.Receipts };
        }
        await snapshot.CommitAsync(token);
        return report;
    }
}
