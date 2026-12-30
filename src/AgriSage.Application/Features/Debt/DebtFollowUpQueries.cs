using AgriSage.Application.Common;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using AgriSage.Domain.Features.Debt;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Debt.Enums;
using AgriSage.Domain.Features.Identity.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Debt;

// Read side of F3.23, shared by the follow-up routes and the debt lists and dashboard. Read only (AsNoTracking); the
// payments since each contact are summed in SQL, and only the promise label is worked out in memory (DebtFollowUpPolicy).
public sealed class DebtFollowUpQueries(IAgriSageDbContext db)
{
    // "Not reminded lately" on the owner dashboard: no record contacted within this many days.
    public const int WindowDays = 7;

    private sealed class Row
    {
        public Guid Id { get; init; }
        public Guid AccountId { get; init; }
        public DateTimeOffset ContactedAt { get; init; }
        public DebtFollowUpChannel Channel { get; init; }
        public DebtFollowUpOutcome Outcome { get; init; }
        public string? Note { get; init; }
        public DateOnly? PromisedDate { get; init; }
        public decimal? PromisedAmount { get; init; }
        public decimal OutstandingAmount { get; init; }
        public decimal OverdueAmount { get; init; }
        public Guid CreatedBy { get; init; }
        public DateTimeOffset CreatedAt { get; init; }
        public string? ByName { get; init; }
        public RoleCode? ByRole { get; init; }
        public decimal PaidSince { get; init; }
        public decimal PaidByPromise { get; init; }
        public bool HasLaterContact { get; init; }
        public decimal Balance { get; init; }
    }

    private IQueryable<Row> Rows(IQueryable<DebtFollowUp> source) =>
        from f in source
        // Payments count from the contact. The web form keeps the contact time to the minute (seconds :00): a record saved
        // within a minute after its contact time was logged as it happened, so its payments count from the moment it was
        // saved, and a payment taken just before logging is not a payment made after the reminder. A contact logged later
        // (a visit written down in the evening) still counts from the contact time.
        let paidFrom = f.ContactedAt < f.CreatedAt && f.CreatedAt < f.ContactedAt.AddMinutes(1) ? f.CreatedAt : f.ContactedAt
        select new Row
        {
            Id = f.Id, AccountId = f.DebtAccountId, ContactedAt = f.ContactedAt, Channel = f.Channel, Outcome = f.Outcome,
            Note = f.Note, PromisedDate = f.PromisedDate, PromisedAmount = f.PromisedAmount,
            OutstandingAmount = f.OutstandingAmount, OverdueAmount = f.OverdueAmount, CreatedBy = f.CreatedBy,
            CreatedAt = f.CreatedAt,
            ByName = db.Users.IgnoreQueryFilters().Where(u => u.Id == f.CreatedBy).Select(u => u.FullName).FirstOrDefault(),
            ByRole = db.Users.IgnoreQueryFilters().Where(u => u.Id == f.CreatedBy).Select(u => (RoleCode?)u.Role.Code).FirstOrDefault(),
            // Posted PAYMENT ledger lines of the account since the contact (amount_delta is negative for a payment).
            PaidSince = db.DebtTransactions.Where(t => t.DebtAccountId == f.DebtAccountId
                    && (t.TransactionType == DebtTransactionType.Payment && !db.DebtTransactions.Any(reverse => reverse.ReversalOfTransactionId == t.Id)) && t.Status == DebtTransactionStatus.Posted
                    && t.OccurredAt >= paidFrom)
                .Sum(t => (decimal?)-t.AmountDelta) ?? 0m,
            // The same lines up to the end of the promised day (Vietnam date of the payment).
            PaidByPromise = f.PromisedDate == null ? 0m : db.DebtTransactions.Where(t => t.DebtAccountId == f.DebtAccountId
                    && (t.TransactionType == DebtTransactionType.Payment && !db.DebtTransactions.Any(reverse => reverse.ReversalOfTransactionId == t.Id)) && t.Status == DebtTransactionStatus.Posted
                    && t.OccurredAt >= paidFrom && DateOnly.FromDateTime(t.OccurredAt.UtcDateTime.AddHours(7)) <= f.PromisedDate.Value)
                .Sum(t => (decimal?)-t.AmountDelta) ?? 0m,
            HasLaterContact = db.DebtFollowUps.Any(o => o.DebtAccountId == f.DebtAccountId
                && (o.ContactedAt > f.ContactedAt || (o.ContactedAt == f.ContactedAt && o.CreatedAt > f.CreatedAt))),
            Balance = db.DebtAccounts.Where(a => a.Id == f.DebtAccountId).Select(a => a.CurrentBalance).FirstOrDefault()
        };

    private static DebtPromiseStatus? Status(Row row, DateOnly today) => DebtFollowUpPolicy.PromiseStatus(row.PromisedDate,
        row.PromisedAmount, row.OutstandingAmount, row.OverdueAmount, row.PaidByPromise, row.PaidSince, row.Balance, today);

    private static string? Format(DebtPromiseStatus? status) => status is { } value ? EnumText.Format(value) : null;

    private static DebtFollowUpResponse Map(Row row, DateOnly today) => new(row.Id, row.ContactedAt, EnumText.Format(row.Channel),
        EnumText.Format(row.Outcome), row.Note, row.PromisedDate, row.PromisedAmount, Format(Status(row, today)), row.PaidSince,
        row.OutstandingAmount, row.OverdueAmount,
        new DebtFollowUpActor(row.CreatedBy, row.ByName, row.ByRole is { } role ? EnumText.Format(role) : null), row.CreatedAt,
        row.HasLaterContact);

    // Latest contact first; a record of the same moment by creation order.
    private static IOrderedQueryable<DebtFollowUp> Newest(IQueryable<DebtFollowUp> source) =>
        source.OrderByDescending(f => f.ContactedAt).ThenByDescending(f => f.CreatedAt).ThenByDescending(f => f.Id);

    public async Task<PagedResult<DebtFollowUpResponse>> PageAsync(Guid accountId, PaginationRequest request, DateOnly today,
        CancellationToken token)
    {
        var source = db.DebtFollowUps.AsNoTracking().Where(f => f.DebtAccountId == accountId);
        var total = await source.LongCountAsync(token);
        var rows = await Rows(Newest(source).Skip(request.Skip).Take(request.PageSize)).ToListAsync(token);
        return new(rows.OrderByDescending(r => r.ContactedAt).ThenByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id)
            .Select(r => Map(r, today)).ToList(), request.Page, request.PageSize, total);
    }

    public async Task<DebtFollowUpResponse> GetAsync(Guid id, DateOnly today, CancellationToken token) =>
        Map(await Rows(db.DebtFollowUps.AsNoTracking().Where(f => f.Id == id)).SingleAsync(token), today);

    // The latest record of each account (by contact time), for the staff debt entry lists.
    public async Task<IReadOnlyDictionary<Guid, DebtFollowUpSummary>> LatestAsync(IReadOnlyCollection<Guid> accountIds,
        DateOnly today, CancellationToken token)
    {
        if (accountIds.Count == 0) return new Dictionary<Guid, DebtFollowUpSummary>();
        var ids = accountIds.ToList();
        var latestIds = await db.DebtFollowUps.AsNoTracking().Where(f => ids.Contains(f.DebtAccountId))
            .GroupBy(f => f.DebtAccountId)
            .Select(g => g.OrderByDescending(f => f.ContactedAt).ThenByDescending(f => f.CreatedAt).ThenByDescending(f => f.Id)
                .Select(f => f.Id).First())
            .ToListAsync(token);
        var rows = await Rows(db.DebtFollowUps.AsNoTracking().Where(f => latestIds.Contains(f.Id))).ToListAsync(token);
        return rows.ToDictionary(r => r.AccountId, r => new DebtFollowUpSummary(r.ContactedAt, EnumText.Format(r.Channel),
            EnumText.Format(r.Outcome), r.PromisedDate, Format(Status(r, today)), r.ByName));
    }

    internal async Task<PromisePage> PromisesAsync(IQueryable<DebtAccount> accounts, DebtPromiseListRequest request,
        DateOnly today, CancellationToken token)
    {
        var latest = db.DebtFollowUps.AsNoTracking().Where(f => f.PromisedDate != null &&
            f.Id == db.DebtFollowUps.Where(o => o.DebtAccountId == f.DebtAccountId)
                .OrderByDescending(o => o.ContactedAt).ThenByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id)
                .Select(o => o.Id).First());
        var contacts = Rows(latest);
        contacts = request.View switch
        {
            "waiting" => contacts.Where(r => r.PromisedDate > today),
            "broken" => contacts.Where(r => r.PromisedDate < today),
            _ => contacts.Where(r => r.PromisedDate == today)
        };
        var query = from a in accounts
                    join f in contacts on a.Id equals f.AccountId
                    where f.PaidSince < (f.PromisedAmount ?? (f.OverdueAmount > 0 ? f.OverdueAmount : f.OutstandingAmount))
                    select new { a.Id, a.FarmerProfileId, a.FarmerProfile.User.FullName, a.FarmerProfile.User.PhoneNumber,
                        a.CurrentBalance, f.PromisedDate, f.PaidSince,
                        Target = f.PromisedAmount ?? (f.OverdueAmount > 0 ? f.OverdueAmount : f.OutstandingAmount),
                        Overdue = db.DebtEntries.Where(e => e.DebtAccountId == a.Id && e.DueDate < today)
                            .Sum(e => (decimal?)e.OutstandingAmount) ?? 0m };
        var totals = await query.GroupBy(_ => 1).Select(g => new { Count = g.Count(), Amount = g.Sum(x => x.CurrentBalance),
            Late = g.Sum(x => x.Overdue) }).SingleOrDefaultAsync(token);
        if (totals == null) return new([], 0, 0, 0);
        var page = await query.OrderBy(r => r.PromisedDate).ThenBy(r => r.Id).Skip(request.Skip).Take(request.PageSize).ToListAsync(token);
        var summary = await LatestAsync(page.Select(r => r.Id).ToList(), today, token);
        return new(page.Select(r => new PromiseCustomer(r.FarmerProfileId, r.FullName, r.PhoneNumber, r.CurrentBalance,
            r.Overdue, summary[r.Id], r.PaidSince, Math.Min(r.CurrentBalance, r.Target - r.PaidSince))).ToList(), totals.Count, totals.Amount, totals.Late);
    }

    // Owner dashboard (DEBT.READ_DASHBOARD): counts only, for the active store.
    public async Task<DebtFollowUpDashboard> DashboardAsync(Guid store, DateOnly today, DateTimeOffset now, CancellationToken token)
    {
        var since = now.AddDays(-WindowDays);
        var accounts = db.DebtAccounts.AsNoTracking().Where(a => a.StoreId == store);
        // Disputed entries are left out, as on "Cần quyết định": nobody is reminded of an amount under dispute.
        var overdue = accounts.Where(a => db.DebtEntries.Any(e => e.DebtAccountId == a.Id && e.OutstandingAmount > 0 && e.DueDate < today
            && e.Status != DebtEntryStatus.Disputed));
        var overdueCount = await overdue.CountAsync(token);
        var notContacted = await overdue.CountAsync(a => !db.DebtFollowUps.Any(f => f.DebtAccountId == a.Id && f.ContactedAt >= since), token);

        // A broken promise counts while it is the customer's latest reminder: a later contact (or a record correcting a wrong
        // one) means somebody followed it up. Customers who still owe; the label needs the payments since the contact.
        var owing = accounts.Where(a => a.CurrentBalance > 0).Select(a => a.Id);
        var latest = await db.DebtFollowUps.AsNoTracking().Where(f => owing.Contains(f.DebtAccountId))
            .GroupBy(f => f.DebtAccountId)
            .Select(g => g.OrderByDescending(f => f.ContactedAt).ThenByDescending(f => f.CreatedAt).ThenByDescending(f => f.Id)
                .Select(f => f.Id).First())
            .ToListAsync(token);
        var latestPromises = await Rows(db.DebtFollowUps.AsNoTracking()
            .Where(f => latest.Contains(f.Id) && f.Outcome == DebtFollowUpOutcome.Promised)).ToListAsync(token);
        var broken = latestPromises.Count(r => Status(r, today) == DebtPromiseStatus.Broken);

        var due = latestPromises.Where(r => r.PromisedDate <= today && Status(r, today) is DebtPromiseStatus.Waiting or DebtPromiseStatus.Broken)
            .OrderBy(r => r.PromisedDate).ToList();
        var ids = due.Select(r => r.AccountId).ToList();
        var customers = await (from a in accounts where ids.Contains(a.Id)
            join f in db.FarmerProfiles.AsNoTracking() on a.FarmerProfileId equals f.Id
            join u in db.Users.AsNoTracking() on f.UserId equals u.Id
            select new { a.Id, a.FarmerProfileId, u.FullName, u.PhoneNumber }).ToDictionaryAsync(a => a.Id, token);
        return new(WindowDays, overdueCount, notContacted, broken, due.Select(r => {
            var c = customers[r.AccountId];
            return new DueDebtPromise(c.FarmerProfileId, c.FullName, c.PhoneNumber, r.PromisedDate!.Value,
                Math.Max(0, DebtFollowUpPolicy.PromiseTarget(r.PromisedAmount, r.OutstandingAmount, r.OverdueAmount) - r.PaidSince), r.Balance);
        }).ToList());
    }
}
