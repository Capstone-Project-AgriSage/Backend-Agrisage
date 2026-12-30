using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Credit;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Customers;
using AgriSage.Application.Features.Orders;
using AgriSage.Application.Features.Payments;
using AgriSage.Domain.Common;
using AgriSage.Domain.Features.Credit.Enums;
using AgriSage.Domain.Features.Debt;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Debt.Enums;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Payments.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Debt;

public sealed class DebtService(IAgriSageDbContext db, IRowLockService locks, IDateTimeProvider clock,
    ICurrentUserService currentUser, CustomerWrites access, AuditTrail audit,
    OrderQueries orders, PaymentQueries payments, DebtFollowUpQueries followUps, ICreditEligibilityService eligibility) : IDebtService
{
    private DateOnly Today => BusinessCalendar.Today(clock.UtcNow);

    // Store filtering happens before projection/pagination. IQueryable is private to Application.
    private IQueryable<EntryRow> Rows(Guid store) =>
        from e in db.DebtEntries.AsNoTracking()
        join a in db.DebtAccounts.AsNoTracking() on e.DebtAccountId equals a.Id
        where a.StoreId == store
        select new EntryRow
        {
            Id = e.Id, AccountId = a.Id, FarmerId = a.FarmerProfileId, Number = e.EntryNumber,
            FullName = a.FarmerProfile.User.FullName, Phone = a.FarmerProfile.User.PhoneNumber,
            OrderId = e.OrderId, OrderNumber = db.Orders.Where(o => o.Id == e.OrderId && o.StoreId == store).Select(o => o.OrderNumber).FirstOrDefault(),
            Source = e.SourceType, Original = e.OriginalAmount, Outstanding = e.OutstandingAmount,
            Due = e.DueDate, Status = e.Status, CreatedAt = e.CreatedAt,
            Paid = db.DebtTransactions.Where(t => t.DebtEntryId == e.Id && (t.TransactionType == DebtTransactionType.Payment && !db.DebtTransactions.Any(reverse => reverse.ReversalOfTransactionId == t.Id))
                && t.Status == DebtTransactionStatus.Posted).Sum(t => (decimal?)-t.AmountDelta) ?? 0m,
            // Returns and owner reductions / write-offs (ADJUSTMENT_OUT): the other ways a debt goes down besides payment.
            Reduced = db.DebtTransactions.Where(t => t.DebtEntryId == e.Id && t.Status == DebtTransactionStatus.Posted
                && (t.TransactionType == DebtTransactionType.Return || t.TransactionType == DebtTransactionType.AdjustmentOut))
                .Sum(t => (decimal?)-t.AmountDelta) ?? 0m,
            Plan = e.PlanType, Movement = e.SourceStockMovementId, InstallmentNumber = e.InstallmentNumber, InstallmentCount = e.InstallmentCount, ReceivedOn = e.ReceivedOn,
            InterestOwed = e.InterestOutstanding, OverdueInterestOwed = e.OverdueInterestOutstanding,
            InterestTotal = e.InterestAmount, OverdueInterestTotal = e.OverdueInterestAmount,
            OriginSeasonId = e.OriginCropSeasonId, CollectionSeasonId = e.CollectionCropSeasonId,
            OriginalDue = e.OriginalDueDate, Rollovers = e.RolloverCount,
            OriginSeason = db.CropSeasons.Where(s => s.Id == e.OriginCropSeasonId && s.StoreId == store)
                .Select(s => new DebtSeasonReference(s.Id, s.Code, s.Name)).FirstOrDefault(),
            CollectionSeason = db.CropSeasons.Where(s => s.Id == e.CollectionCropSeasonId && s.StoreId == store)
                .Select(s => new DebtSeasonReference(s.Id, s.Code, s.Name)).FirstOrDefault()
        };

    // F3.17: DUE_SOON = due today or within 7 days. An entry with nothing left to pay has no due state.
    private const int DueSoonDays = 7;

    private static string? DueState(decimal outstanding, DateOnly due, DateOnly today) =>
        outstanding <= 0 ? null : due < today ? "OVERDUE" : due <= today.AddDays(DueSoonDays) ? "DUE_SOON" : "NOT_DUE";

    // "Cần quyết định" (CS-08, CS-10): still owed, not disputed, and past N5 / the optional owner-warning threshold, or rolled
    // over as often as the owner reviews (owner_review_after_rollovers). Values from the store debt policy or its defaults.
    private sealed record DecisionRule(DateOnly Cutoff, int OwnerReview)
    {
        public bool Applies(EntryRow e) => e.Outstanding > 0 && e.Status != DebtEntryStatus.Disputed
            && e.Status != DebtEntryStatus.Paid && e.Status != DebtEntryStatus.Cancelled
            && (e.Due <= Cutoff || e.Rollovers >= OwnerReview);
    }

    private async Task<DecisionRule> DecisionRuleAsync(Guid store, CancellationToken token)
    {
        var policy = await db.StoreDebtPolicies.AsNoTracking().SingleOrDefaultAsync(p => p.StoreId == store, token)
            ?? new StoreDebtPolicy(store);
        var warningDays = Math.Min(policy.ReminderOffsets.N5, policy.CreditSuspensionWarningDays ?? policy.ReminderOffsets.N5);
        return new(Today.AddDays(-warningDays), policy.OwnerReviewAfterRollovers);
    }

    private static IQueryable<EntryRow> NeedingDecision(IQueryable<EntryRow> q, DecisionRule rule)
    {
        var (cutoff, review) = (rule.Cutoff, rule.OwnerReview);
        return q.Where(e => e.Outstanding > 0 && e.Status != DebtEntryStatus.Disputed && e.Status != DebtEntryStatus.Paid
            && e.Status != DebtEntryStatus.Cancelled && (e.Due <= cutoff || e.Rollovers >= review));
    }

    // Staff lists carry the customer's latest reminder (F3.23); the Farmer's own list never does (internal notes).
    public Task<PagedResult<DebtEntryListItem>> EntriesAsync(DebtEntryListRequest request, CancellationToken token) =>
        EntriesCoreAsync(request, includeFollowUps: true, token);

    public async Task<PagedResult<DebtEntryListItem>> OwnEntriesAsync(DebtEntryListRequest request, CancellationToken token) =>
        await EntriesCoreAsync(request with { FarmerProfileId = await OwnCustomerAsync(token) }, includeFollowUps: false, token);

    private async Task<PagedResult<DebtEntryListItem>> EntriesCoreAsync(DebtEntryListRequest request, bool includeFollowUps,
        CancellationToken token)
    {
        await using var snapshot = await db.BeginSnapshotReadAsync(token);
        var store = await ActiveStore.GetIdAsync(db, token);
        var today = Today;
        var rule = await DecisionRuleAsync(store, token);
        var q = Filter(Rows(store), request, today, rule, store);
        var count = await q.LongCountAsync(token);
        IOrderedQueryable<EntryRow> sorted = request.SortBy.ToUpperInvariant() switch
        {
            "DUEDATE" => request.Descending ? q.OrderByDescending(e => e.Due) : q.OrderBy(e => e.Due),
            "OUTSTANDINGAMOUNT" => request.Descending ? q.OrderByDescending(e => e.Outstanding) : q.OrderBy(e => e.Outstanding),
            // Overdue day count is monotonic in due date; non-overdue entries form the zero bucket.
            "DAYSOVERDUE" => request.Descending ? q.OrderBy(e => e.Outstanding > 0 && e.Due < today ? e.Due : DateOnly.MaxValue)
                : q.OrderByDescending(e => e.Outstanding > 0 && e.Due < today ? e.Due : DateOnly.MaxValue),
            _ => request.Descending ? q.OrderByDescending(e => e.CreatedAt) : q.OrderBy(e => e.CreatedAt)
        };
        var rows = await sorted.ThenBy(e => e.Due).ThenBy(e => e.Id).Skip(request.Skip).Take(request.PageSize).ToListAsync(token);
        var last = includeFollowUps ? await followUps.LatestAsync(rows.Select(e => e.AccountId).Distinct().ToList(), today, token) : null;
        var upcoming = await UpcomingInterestAsync(rows, token);
        return new(rows.Select(e => Map(e, today, rule, last?.GetValueOrDefault(e.AccountId), upcoming.GetValueOrDefault(e.Id))).ToList(),
            request.Page, request.PageSize, count);
    }

    // A2: the totals of the whole filtered list, so a list's footer and the dashboard card it was opened from agree.
    public async Task<DebtEntryListSummary> EntriesSummaryAsync(DebtEntryListRequest request, CancellationToken token)
    {
        await using var snapshot = await db.BeginSnapshotReadAsync(token);
        var store = await ActiveStore.GetIdAsync(db, token);
        var today = Today;
        var q = Filter(Rows(store), request, today, await DecisionRuleAsync(store, token), store);
        var totals = await q.GroupBy(_ => 1).Select(g => new
        {
            Count = g.LongCount(), Original = g.Sum(e => e.Original), Paid = g.Sum(e => e.Paid), Reduced = g.Sum(e => e.Reduced),
            Outstanding = g.Sum(e => e.Outstanding),
            Overdue = g.Sum(e => e.Outstanding > 0 && e.Due < today ? e.Outstanding : 0m),
            Interest = g.Sum(e => e.InterestTotal), OverdueInterest = g.Sum(e => e.OverdueInterestTotal),
            InterestOwed = g.Sum(e => e.InterestOwed), OverdueInterestOwed = g.Sum(e => e.OverdueInterestOwed),
        }).SingleOrDefaultAsync(token);
        return totals is null ? new(0, 0, 0, 0, 0, 0)
            : new(totals.Count, totals.Original, totals.Paid, totals.Reduced, totals.Outstanding, totals.Overdue,
                totals.Interest, totals.OverdueInterest, totals.Outstanding - totals.InterestOwed - totals.OverdueInterestOwed,
                totals.InterestOwed, totals.OverdueInterestOwed);
    }

    private IQueryable<Guid> GroupMembers(Guid store, Guid group) =>
        db.FarmerProfiles.Where(f => (db.CustomerGroupAssignments
            .Where(g => g.FarmerProfileId == f.Id && g.EffectiveTo == null && g.CustomerGroup.StoreId == store)
            .Select(g => (Guid?)g.CustomerGroupId).FirstOrDefault() ??
            db.CustomerGroups.Where(g => g.StoreId == store && g.IsDefault).Select(g => (Guid?)g.Id).FirstOrDefault()) == group)
            .Select(f => f.Id);

    private IQueryable<EntryRow> Filter(IQueryable<EntryRow> q, DebtEntryListRequest request, DateOnly today, DecisionRule rule, Guid store)
    {
        if (request.CustomerGroupId is { } group)
        {
            var members = GroupMembers(store, group);
            q = q.Where(e => members.Contains(e.FarmerId));
        }
        if (request.PlanType == "MANUAL") q = q.Where(e => e.Source == DebtEntrySourceType.ManualAdjustment);
        else if (EnumText.TryParse<CreditPlanType>(request.PlanType, out var plan)) q = q.Where(e => e.Plan == plan);
        if (request.FarmerProfileId is { } farmer) q = q.Where(e => e.FarmerId == farmer);
        if (request.OrderId is { } order) q = q.Where(e => e.OrderId == order);
        if (EnumText.TryParse<DebtEntryStatus>(request.Status, out var status)) q = q.Where(e => e.Status == status);
        var soon = today.AddDays(DueSoonDays);
        if (request.OverdueOnly) q = q.Where(e => e.Outstanding > 0 && e.Due < today);
        if (request.HasOutstanding) q = q.Where(e => e.Outstanding > 0);
        if (request.OriginSeasonId is { } origin) q = q.Where(e => e.OriginSeasonId == origin);
        if (request.CollectionSeasonId is { } collection) q = q.Where(e => e.CollectionSeasonId == collection);
        if (request.WithoutCollectionSeason) q = q.Where(e => e.CollectionSeasonId == null);
        if (request.ExtendedOnly) q = q.Where(e => e.Rollovers > 0 ||
            db.DebtEntryActions.Any(action => action.DebtEntryId == e.Id && action.NewDueDate > action.OldDueDate));
        if (request.RolledOverOnly) q = q.Where(e => e.Rollovers > 0);
        if (request.NeedsDecision) q = NeedingDecision(q, rule);
        q = request.DueState switch
        {
            "OVERDUE" => q.Where(e => e.Outstanding > 0 && e.Due < today),
            "DUE_SOON" => q.Where(e => e.Outstanding > 0 && e.Due >= today && e.Due <= soon),
            "NOT_DUE" => q.Where(e => e.Outstanding > 0 && e.Due > soon),
            _ => q,
        };
        if (request.DueFrom is { } dueFrom) q = q.Where(e => e.Due >= dueFrom);
        if (request.DueTo is { } dueTo) q = q.Where(e => e.Due <= dueTo);
        if (request.FromDate is { } from) { var at = BusinessCalendar.StartOfDay(from); q = q.Where(e => e.CreatedAt >= at); }
        if (request.ToDate is { } to) { var at = BusinessCalendar.StartOfDay(to.AddDays(1)); q = q.Where(e => e.CreatedAt < at); }
        if (Texts.Clean(request.Search) is { } search)
        {
            var term = search.ToLowerInvariant();
            q = q.Where(e => e.FullName.ToLower().Contains(term) || (e.Phone != null && e.Phone.Contains(term))
                || e.Number.ToLower().Contains(term) || (e.OrderNumber != null && e.OrderNumber.ToLower().Contains(term)));
        }
        return q;
    }

    public async Task<DebtEntryResponse> EntryAsync(Guid id, CancellationToken token)
    {
        var store = await ActiveStore.GetIdAsync(db, token);
        var row = await Rows(store).SingleOrDefaultAsync(e => e.Id == id, token) ?? throw new NotFoundException("Debt entry", id);
        var entry = await db.DebtEntries.AsNoTracking().Include(e => e.Actions).SingleAsync(e => e.Id == id, token);
        var account = await db.DebtAccounts.AsNoTracking().SingleAsync(a => a.Id == row.AccountId, token);
        var principal = await CreditPrincipal.ForStore(db, account.StoreId).Where(x => x.FarmerId == account.FarmerProfileId).SumAsync(x => x.Amount, token);
        var profile = await db.FarmerCreditProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.StoreId == store && p.FarmerProfileId == row.FarmerId, token);
        var reserved = await db.CreditReservations.AsNoTracking().Where(r => r.StoreId == store
            && db.FarmerCreditProfiles.Any(p => p.Id == r.FarmerCreditProfileId && p.FarmerProfileId == row.FarmerId && p.StoreId == store)
            && (r.Status == CreditReservationStatus.Active || r.Status == CreditReservationStatus.PartiallyConsumed))
            .SumAsync(r => (decimal?)(r.AmountReserved - r.AmountConsumed - r.AmountReleased), token) ?? 0;
        var transactions = await db.DebtTransactions.AsNoTracking().Where(t => t.DebtAccountId == row.AccountId && t.DebtEntryId == id)
            .OrderBy(t => t.OccurredAt).ThenBy(t => t.Id).ToListAsync(token);
        var paymentIds = await db.PaymentAllocations.AsNoTracking().Where(a => a.DebtEntryId == id).Select(a => a.PaymentId).Distinct().ToListAsync(token);
        var history = new List<PaymentResponse>();
        foreach (var paymentId in paymentIds) history.Add(await payments.GetAsync(paymentId, row.FarmerId, token));
        var summary = Map(row, Today, await DecisionRuleAsync(store, token), null,
            (await UpcomingInterestAsync([row], token)).GetValueOrDefault(id));
        // CS-13: who did each action (name and role), in one query.
        var actorIds = entry.Actions.Select(a => a.CreatedBy).Distinct().ToList();
        var actors = await db.Users.AsNoTracking().Where(u => actorIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.Role.Code }).ToDictionaryAsync(u => u.Id, token);
        return new(id, row.Number, EnumText.Format(row.Source), entry.OrderId, row.OrderNumber, entry.DeliveryId,
            entry.DeliveryAttemptId, entry.SourceStockMovementId, entry.FulfillmentValue, entry.PrepaymentAppliedAmount,
            entry.OriginalAmount, row.Paid, entry.OutstandingAmount, entry.DueDate, summary.IsOverdue, summary.OverdueDays,
            EnumText.Format(entry.Status), new(row.FarmerId, row.FullName, row.Phone, profile?.CreditLimit ?? 0,
                account.CurrentBalance, reserved, Math.Max(0, profile?.CalculateAvailableCredit(principal, reserved) ?? 0)),
            row.OrderId is { } order ? await orders.GetAsync(order, token) : null,
            entry.Actions.OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).Select(a => new DebtActionResponse(a.Id, EnumText.Format(a.ActionType),
                a.Reason, a.AdjustmentAmount, a.OldDueDate, a.NewDueDate, a.CreatedBy, a.CreatedAt,
                a.ReasonCode is { } code ? EnumText.Format(code) : null, a.ReasonCode is null && ChangesDebt(a.ActionType),
                a.OldCropSeasonId, a.NewCropSeasonId, actors.GetValueOrDefault(a.CreatedBy)?.FullName,
                actors.GetValueOrDefault(a.CreatedBy) is { } actor ? EnumText.Format(actor.Code) : null)).ToList(),
            transactions.Select(MapTransaction).ToList(), history, entry.CreatedAt, summary.OriginSeason, summary.CollectionSeason,
            summary.OriginalDueDate, summary.RolloverCount, summary.IsRolledOver, summary.DueState, summary.NeedsDecision, row.Reduced, summary.Interest, entry.IncurredOn, entry.IsOpeningDebt, entry.ProofFileUrl, entry.SourceType == DebtEntrySourceType.ManualAdjustment ? entry.ReceivedOn?.AddDays(1) : null, entry.SourceType == DebtEntrySourceType.ManualAdjustment ? entry.MonthlyInterestRate : null);
    }

    public async Task<DebtAccountResponse> AccountAsync(Guid farmerId, CancellationToken token)
    {
        await using var snapshot = await db.BeginSnapshotReadAsync(token);
        var store = await ActiveStore.GetIdAsync(db, token);
        var a = await db.DebtAccounts.AsNoTracking().SingleOrDefaultAsync(a => a.StoreId == store && a.FarmerProfileId == farmerId, token)
            ?? throw new NotFoundException("Customer debt account", farmerId);
        var entries = db.DebtEntries.AsNoTracking().Where(e => e.DebtAccountId == a.Id && e.OutstandingAmount > 0);
        var today = Today;
        // F3.17: open debt grouped by (collection season, due date), as the reminders group it (D10).
        var groups = await entries.GroupBy(e => new { e.CollectionCropSeasonId, e.DueDate })
            .Select(g => new { g.Key.CollectionCropSeasonId, g.Key.DueDate, Amount = g.Sum(e => e.OutstandingAmount), Count = g.Count() })
            .ToListAsync(token);
        var seasonIds = groups.Where(g => g.CollectionCropSeasonId != null).Select(g => g.CollectionCropSeasonId!.Value).Distinct().ToList();
        var seasons = await db.CropSeasons.AsNoTracking().Where(s => s.StoreId == store && seasonIds.Contains(s.Id))
            .Select(s => new DebtSeasonReference(s.Id, s.Code, s.Name)).ToDictionaryAsync(s => s.Id, token);
        var check = await eligibility.CheckAsync(farmerId, 0, token);
        return new(a.Id, farmerId, EnumText.Format(a.Status), a.CurrentBalance,
            groups.Where(g => g.DueDate < today).Sum(g => g.Amount),
            groups.Sum(g => g.Count), groups.Min(g => (DateOnly?)g.DueDate), a.LastTransactionAt, a.Version,
            groups.OrderBy(g => g.DueDate).ThenBy(g => g.CollectionCropSeasonId)
                .Select(g => new DebtCollectionGroup(g.CollectionCropSeasonId is { } s ? seasons.GetValueOrDefault(s) : null, g.DueDate,
                    g.Amount, g.Count, DueState(g.Amount, g.DueDate, today)!)).ToList(), PurchaseCapacity.From(check, check.PrincipalOutstanding));
    }

    public async Task<PromisePage> PromisesAsync(DebtPromiseListRequest request, CancellationToken token)
    {
        await using var snapshot = await db.BeginSnapshotReadAsync(token);
        var store = await ActiveStore.GetIdAsync(db, token);
        var today = Today;
        return await followUps.PromisesAsync(AccountRows(store, new() { Search = request.Search, HasOutstanding = true }, today),
            request, today, token);
    }

    private IQueryable<DebtAccount> AccountRows(Guid store, DebtAccountListRequest request, DateOnly today)
    {
        var q = db.DebtAccounts.AsNoTracking().Where(a => a.StoreId == store);
        if (request.CustomerGroupId is { } group)
        {
            var members = GroupMembers(store, group);
            q = q.Where(a => members.Contains(a.FarmerProfileId));
        }
        if (request.HasOutstanding is { } has) q = has ? q.Where(a => a.CurrentBalance > 0) : q.Where(a => a.CurrentBalance == 0);
        if (request.OverdueOnly) q = q.Where(a => db.DebtEntries.Any(e => e.DebtAccountId == a.Id && e.OutstandingAmount > 0 && e.DueDate < today));
        if (Texts.Clean(request.Search) is { } search)
        { var term = search.ToLowerInvariant();
          var code = term.StartsWith("kh-") ? term[3..] : term;
          q = q.Where(a => a.FarmerProfile.User.FullName.ToLower().Contains(term)
            || (code.Length >= 4 && a.FarmerProfileId.ToString().StartsWith(code))
            || (a.FarmerProfile.User.PhoneNumber != null && a.FarmerProfile.User.PhoneNumber.Contains(term))); }
        return q;
    }

    public async Task<DebtAccountListSummary> AccountsSummaryAsync(DebtAccountListRequest request, CancellationToken token)
    {
        await using var snapshot = await db.BeginSnapshotReadAsync(token);
        var store = await ActiveStore.GetIdAsync(db, token);
        var today = Today;
        var q = AccountRows(store, request, today);
        var overdue = await db.DebtEntries.AsNoTracking()
            .Where(e => q.Any(a => a.Id == e.DebtAccountId) && e.OutstandingAmount > 0 && e.DueDate < today)
            .SumAsync(e => (decimal?)e.OutstandingAmount, token) ?? 0;
        return new(await q.LongCountAsync(token), await q.SumAsync(a => (decimal?)a.CurrentBalance, token) ?? 0, overdue);
    }

    public async Task<PagedResult<DebtAccountListItem>> AccountsAsync(DebtAccountListRequest request, CancellationToken token)
    {
        await using var snapshot = await db.BeginSnapshotReadAsync(token);
        var store = await ActiveStore.GetIdAsync(db, token);
        var today = Today;
        var q = AccountRows(store, request, today);
        var count = await q.LongCountAsync(token);
        var projected = q.Select(a => new
            {
                a.Id, a.FarmerProfileId, a.FarmerProfile.User.FullName, a.FarmerProfile.User.PhoneNumber, a.CurrentBalance,
                Interest = db.DebtEntries.Where(e => e.DebtAccountId == a.Id).Sum(e => (decimal?)e.InterestOutstanding) ?? 0,
                Late = db.DebtEntries.Where(e => e.DebtAccountId == a.Id).Sum(e => (decimal?)e.OverdueInterestOutstanding) ?? 0,
                Overdue = db.DebtEntries.Where(e => e.DebtAccountId == a.Id && e.OutstandingAmount > 0 && e.DueDate < today)
                    .Sum(e => (decimal?)e.OutstandingAmount) ?? 0,
                Oldest = db.DebtEntries.Where(e => e.DebtAccountId == a.Id && e.OutstandingAmount > 0).Min(e => (DateOnly?)e.DueDate),
                GroupId = db.CustomerGroupAssignments.Where(g => g.FarmerProfileId == a.FarmerProfileId && g.EffectiveTo == null && g.CustomerGroup.StoreId == store)
                    .Select(g => (Guid?)g.CustomerGroupId).FirstOrDefault()
            });
        var sorted = request.SortBy == "DueDate"
            ? (request.Descending ? projected.OrderByDescending(a => a.Oldest) : projected.OrderBy(a => a.Oldest))
            : (request.Descending ? projected.OrderByDescending(a => a.CurrentBalance) : projected.OrderBy(a => a.CurrentBalance));
        var rows = await sorted.ThenBy(a => a.Id).Skip(request.Skip).Take(request.PageSize).ToListAsync(token);
        var groups = await db.CustomerGroups.AsNoTracking().Where(g => g.StoreId == store)
            .Select(g => new { Reference = new CustomerReference(g.Id, g.Code, g.Name), g.IsDefault }).ToListAsync(token);
        return new(rows.Select(a => new DebtAccountListItem(a.Id, a.FarmerProfileId, a.FullName, a.PhoneNumber,
            groups.FirstOrDefault(g => a.GroupId != null ? g.Reference.Id == a.GroupId : g.IsDefault)?.Reference,
            a.CurrentBalance, a.Overdue, a.Oldest, a.CurrentBalance - a.Interest - a.Late, a.Interest, a.Late,
            "KH-" + a.FarmerProfileId.ToString("N")[..8].ToUpperInvariant())).ToList(), request.Page, request.PageSize, count);
    }

    public async Task<PagedResult<DebtTransactionResponse>> TransactionsAsync(Guid farmerId, DebtTransactionListRequest request, CancellationToken token)
    {
        await using var snapshot = await db.BeginSnapshotReadAsync(token);
        var account = await AccountAsync(farmerId, token);
        var q = db.DebtTransactions.AsNoTracking().Where(t => t.DebtAccountId == account.Id);
        if (request.FromDate is { } from) { var at = BusinessCalendar.StartOfDay(from); q = q.Where(t => t.OccurredAt >= at); }
        if (request.ToDate is { } to) { var at = BusinessCalendar.StartOfDay(to.AddDays(1)); q = q.Where(t => t.OccurredAt < at); }
        var count = await q.LongCountAsync(token);
        var rows = await q.OrderByDescending(t => t.OccurredAt).ThenBy(t => t.Id).Skip(request.Skip).Take(request.PageSize).ToListAsync(token);
        return new(rows.Select(MapTransaction).ToList(), request.Page, request.PageSize, count);
    }

    public async Task<AllocationPreviewResponse> PreviewAsync(Guid farmerId, decimal amount, CancellationToken token,
        Guid[]? entryIds = null, decimal[]? parts = null)
    {
        if (amount <= 0 || !Credit.CreditMoney.Valid(amount)) throw new BusinessRuleException("Amount must be positive whole VND.");
        var store = await ActiveStore.GetIdAsync(db, token);
        await using var tx = await db.BeginTransactionAsync(token);
        await locks.LockFarmerProfileAsync(farmerId, token);
        var account = await db.DebtAccounts.AsNoTracking().SingleOrDefaultAsync(a => a.StoreId == store && a.FarmerProfileId == farmerId, token)
            ?? throw new NotFoundException("Customer debt account", farmerId);
        var entries = await db.DebtEntries.AsNoTracking().Where(e => e.DebtAccountId == account.Id
            && e.Status != DebtEntryStatus.Cancelled && (e.OutstandingAmount > 0 || e.DeferredInterest > 0))
            .OrderBy(e => e.DueDate).ThenBy(e => e.CreatedAt).ThenBy(e => e.Id).ToListAsync(token);
        var now = clock.UtcNow;
        account.AccrueInterest(entries, BusinessCalendar.Today(now), now);
        if ((entryIds?.Length ?? 0) != (parts?.Length ?? 0))
            throw new BusinessRuleException("Each selected debt requires one amount.");
        var requested = entryIds is { Length: > 0 }
            ? entryIds.Select((id, i) => new RequestedDebtAllocation(id, parts![i])).ToList() : null;
        var allocations = DebtRepaymentPosting.Split(entries, amount, requested);
        var byId = entries.ToDictionary(e => e.Id);
        var result = allocations.Select(a =>
        {
            var e = byId[a.DebtEntryId];
            var split = e.PreviewPayment(a.Amount);
            return new AllocationPreviewItem(e.Id, e.EntryNumber, e.DueDate, e.OutstandingAmount, a.Amount,
                split.Interest + split.OverdueInterest, split.Principal, split.OverdueInterest);
        }).ToList();
        var reductions = result.ToDictionary(a => a.DebtEntryId, a => a.ToPrincipal);
        decimal before = 0, after = 0;
        // Simulate all reductions together. Summing independent savings double-counts deferred interest.
        foreach (var purchase in entries.Where(e => e.PlanType is not null and not CreditPlanType.EndOfMonth
            && e.Status != DebtEntryStatus.Disputed)
            .GroupBy(e => (e.SourceStockMovementId, e.DeliveryAttemptId, ManualId: e.SourceStockMovementId == null ? e.Id : (Guid?)null)))
        {
            if (!purchase.Any(e => reductions.ContainsKey(e.Id))) continue;
            var first = purchase.First();
            decimal Future(bool paid) => CreditInterest.Upcoming(first.Terms!, first.ReceivedOn!.Value,
                purchase.Select(e => e.BalanceForInterest(paid ? reductions.GetValueOrDefault(e.Id) : 0)).ToList(),
                BusinessCalendar.Today(now)).Values.Sum();
            before += Future(false);
            after += Future(true);
        }
        return new(amount, result, amount - result.Sum(a => a.AllocatedAmount), before, after, account.Version,
            entries.Sum(e => e.PrincipalOutstanding), entries.Sum(e => e.InterestOutstanding), entries.Sum(e => e.OverdueInterestOutstanding));
    }

    public Task<DebtEntryResponse> ActionAsync(Guid id, string action, string reason, decimal? amount, DateOnly? dueDate, CancellationToken token) =>
        ActionAsync(id, action, reason, amount, dueDate, null, token);

    public async Task<DebtEntryResponse> ActionAsync(Guid id, string action, string reason, decimal? amount, DateOnly? dueDate,
        string? reasonCode, CancellationToken token)
    {
        // Adjust, cancel and changing the due date are owner-only (F3.21); dispute and keep stay open to Sale staff.
        var actor = action switch
        {
            "ADJUST" or "CANCEL" => await access.OwnerActorAsync("DEBT." + action, token),
            "CHANGE_DUE_DATE" => await access.OwnerActorAsync("DEBT.DUE_DATE", token),
            _ => access.Actor(),
        };
        // D7 (A1, F3.22): every debt change carries one of the 7 reason codes, so a change recorded without a code is a change made
        // before the policy (IsPrePolicy is derived from that).
        var code = action is "ADJUST" or "CANCEL" or "CHANGE_DUE_DATE" ? (DebtReasonCode?)DebtReasonCodeText.Require(reasonCode) : null;
        return await ActionCoreAsync(id, action, reason, amount, dueDate, actor, token, code);
    }

    public async Task<DebtEntryResponse> AdjustOnceAsync(Guid id, DebtAdjustmentRequest request, CancellationToken token)
    {
        var actor = await access.OwnerActorAsync("DEBT.ADJUST", token);
        var code = DebtReasonCodeText.Require(request.ReasonCode);
        return await ActionCoreAsync(id, "ADJUST", request.Reason, request.Amount, null, actor, token, code, request.OperationKey);
    }

    public async Task<DebtEntryResponse> WaiveInterestAsync(Guid id, DebtAdjustmentRequest request, CancellationToken token)
    {
        var actor = await access.OwnerActorAsync("DEBT.ADJUST", token);
        var code = DebtReasonCodeText.Require(request.ReasonCode);
        return await ActionCoreAsync(id, "WAIVE_INTEREST", request.Reason, request.Amount, null, actor, token, code, request.OperationKey);
    }

    public async Task<DebtEntryResponse> ChangeDueDateAsync(Guid id, DebtDueDateRequest request, CancellationToken token)
    {
        var actor = await access.OwnerActorAsync("DEBT.DUE_DATE", token);
        return await ActionCoreAsync(id, "CHANGE_DUE_DATE", request.Reason, null, request.NewDueDate, actor, token,
            DebtReasonCodeText.Require(request.ReasonCode), dueRequest: request);
    }

    public async Task<DebtEntryResponse> RescheduleAsync(Guid id, DebtRescheduleRequest request, CancellationToken token)
    {
        var actor = await access.OwnerActorAsync("DEBT.DUE_DATE", token);
        var code = DebtReasonCodeText.Require(request.ReasonCode);
        if (!DebtReasonCodes.AllowsRollover(code))
            throw new BusinessRuleException("Chỉ giãn lịch khi khách gặp khó khăn: mất mùa, thiên tai, gia đình khó khăn hoặc lý do khác.");
        var store = await ActiveStore.GetIdAsync(db, token);
        var row = await Rows(store).SingleOrDefaultAsync(e => e.Id == id, token) ?? throw new NotFoundException("Debt entry", id);
        await using var tx = await db.BeginTransactionAsync(token);
        FinancialWriteReplay<object>? replay = null;
        if (request.OperationKey is { } key)
        {
            await locks.LockStoreAsync(store, token);
            replay = new(db, store, actor, "DEBT_RESCHEDULE", key, new { id, actor, request });
            if (await replay.FindAsync(token) is { } previous) return await EntryAsync(previous.ResultId, token);
        }
        await locks.LockFarmerProfileAsync(row.FarmerId, token);
        var account = await db.DebtAccounts.SingleAsync(a => a.Id == row.AccountId, token);
        await db.AccrueInterestAsync(account, clock.UtcNow, token);
        var entry = await db.DebtEntries.SingleAsync(e => e.Id == id, token);
        if (entry.PlanType != CreditPlanType.Installments || entry.SourceStockMovementId is null)
            throw new BusinessRuleException("Chỉ giãn lịch được cho khoản mua trả góp.");
        var purchase = await db.DebtEntries.Include(e => e.Actions).Where(e => e.DebtAccountId == entry.DebtAccountId
            && e.SourceStockMovementId == entry.SourceStockMovementId && e.DeliveryAttemptId == entry.DeliveryAttemptId).ToListAsync(token);
        var unpaid = purchase.Where(e => e.OutstandingAmount > 0 && e.Status != DebtEntryStatus.Cancelled).ToList();
        if (unpaid.Count == 0) throw new BusinessRuleException("Khoản mua này đã trả hết.");
        if (unpaid.Any(e => e.Status == DebtEntryStatus.Disputed))
            throw new BusinessRuleException("Khoản mua đang có kỳ bị khiếu nại; xử lý khiếu nại trước khi giãn lịch.");
        if (entry.OrderId is { } orderId)
        {
            var rules = await db.Orders.AsNoTracking().Where(o => o.StoreId == store && o.Id == orderId)
                .Select(o => o.AcceptedSchedule).SingleOrDefaultAsync(token);
            if (rules?.Limits is { } limits)
            {
                foreach (var installment in unpaid)
                {
                    var moves = installment.Actions.Where(a => a.NewDueDate > a.OldDueDate).ToList();
                    var added = moves.Sum(a => (a.NewDueDate!.Value.Year - a.OldDueDate!.Value.Year) * 12
                        + a.NewDueDate.Value.Month - a.OldDueDate.Value.Month);
                    if (!limits.Allows(moves.Count, added, installment.InstallmentNumber, request.Months))
                        throw new BusinessRuleException("Vượt số lần giãn, tổng tháng gia hạn hoặc thời hạn trả góp đã thỏa thuận.");
                }
            }
        }
        var lastDue = purchase.Max(e => e.DueDate);
        if (!DebtLimits.WithinDueDateRange(lastDue.AddMonths(request.Months), Today))
            throw new BusinessRuleException("The due date must be within three years of today.");
        var review = DebtExtensionQuote.Prepare(entry, purchase, Today, entry.DueDate.AddMonths(request.Months),
            request.ChargeInterest, request.Months, expected: request.Review);
        foreach (var e in unpaid) e.Reschedule(request.Months, code, request.Reason.Trim(), actor);
        foreach (var e in purchase) foreach (var a in e.Actions.Where(a => db.DebtEntryActions.Entry(a).State == EntityState.Detached)) db.DebtEntryActions.Add(a);
        foreach (var e in unpaid) await db.ApproveOpenAsync(e.Id, actor, clock.UtcNow, token);
        replay?.Record(id, clock.UtcNow);
        audit.Record("DEBT_RESCHEDULE", "DEBT_ENTRY", id, store, newValues: new
        {
            request.Months, request.ChargeInterest, Review = review, ReasonCode = EnumText.Format(code),
            FirstDueDate = unpaid.Min(e => e.DueDate),
            Payments = unpaid.Select(e => new { e.EntryNumber, e.DueDate }).ToList(),
        }, reason: request.Reason);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return await EntryAsync(id, token);
    }

    public async Task<DebtPrepayPreviewResponse> PrepayPreviewAsync(Guid id, decimal amount, CancellationToken token)
    {
        var store = await ActiveStore.GetIdAsync(db, token);
        var row = await Rows(store).SingleOrDefaultAsync(e => e.Id == id, token) ?? throw new NotFoundException("Debt entry", id);
        await using var tx = await db.BeginTransactionAsync(token);
        await locks.LockFarmerProfileAsync(row.FarmerId, token);
        // Simulate collection on detached entities so a preview never posts interest.
        var account = await db.DebtAccounts.AsNoTracking().SingleAsync(a => a.Id == row.AccountId, token);
        var target = await db.DebtEntries.AsNoTracking().SingleAsync(e => e.Id == id && e.DebtAccountId == account.Id, token);
        if (target.Status is DebtEntryStatus.Cancelled or DebtEntryStatus.Paid)
            throw new BusinessRuleException("Khoản nợ này không thể thanh toán.");
        List<DebtEntry> purchase = target.Status == DebtEntryStatus.Disputed || target.PlanType is null || target.SourceStockMovementId is null ? [target]
            : await db.DebtEntries.AsNoTracking().Where(e => e.DebtAccountId == account.Id
                && e.SourceStockMovementId == target.SourceStockMovementId && e.DeliveryAttemptId == target.DeliveryAttemptId
                && e.Status != DebtEntryStatus.Cancelled && e.Status != DebtEntryStatus.Disputed).ToListAsync(token);
        var now = clock.UtcNow;
        account.AccrueInterest(purchase, BusinessCalendar.Today(now), now);
        var entry = purchase.Single(e => e.Id == id);
        if (amount <= 0 || !Credit.CreditMoney.Valid(amount) || amount > entry.OutstandingAmount)
            throw new BusinessRuleException($"Số tiền trả phải từ 1 đ đến {entry.OutstandingAmount:N0} đ.",
                new Dictionary<string, string[]> { ["amount"] = ["OUT_OF_RANGE"] });
        var split = entry.PreviewPayment(amount);
        var toInterest = split.Interest + split.OverdueInterest;
        var toPrincipal = split.Principal;
        decimal before = 0, after = 0;
        if (entry.Status != DebtEntryStatus.Disputed && entry.PlanType is not null and not CreditPlanType.EndOfMonth && entry.SourceStockMovementId is not null)
        {
            if (purchase.Where(e => e.OutstandingAmount > 0).Max(e => e.InterestAccruedThrough) is { } through)
            {
                var first = purchase.First();
                IReadOnlyDictionary<int, decimal> Upcoming(decimal cut) => CreditInterest.Upcoming(first.Terms!, first.ReceivedOn!.Value,
                    purchase.Select(e => e.BalanceForInterest(e.Id == entry.Id ? cut : 0)).ToList(), through);
                before = Upcoming(0).Values.Sum();
                after = Upcoming(toPrincipal).Values.Sum();
            }
        }

        return new(id, amount, toInterest, toPrincipal, before, after, Math.Max(0, before - after),
            entry.PrincipalOutstanding - toPrincipal, entry.InterestOutstanding + entry.OverdueInterestOutstanding - toInterest,
            entry.OutstandingAmount - amount);
    }

    // Debt changes that need a reason code (D7); a dispute and its resolution do not change the debt.
    internal static bool ChangesDebt(DebtEntryActionType type) => type is DebtEntryActionType.Adjust or DebtEntryActionType.Cancel
        or DebtEntryActionType.ChangeDueDate or DebtEntryActionType.Rollover;

    private async Task<DebtEntryResponse> ActionCoreAsync(Guid id, string action, string reason, decimal? amount,
        DateOnly? dueDate, Guid actor, CancellationToken token, DebtReasonCode? code = null, Guid? operationKey = null, DebtDueDateRequest? dueRequest = null)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new BusinessRuleException("Debt actions require a reason.");
        var store = await ActiveStore.GetIdAsync(db, token);
        var row = await Rows(store).SingleOrDefaultAsync(e => e.Id == id, token) ?? throw new NotFoundException("Debt entry", id);
        await using var tx = await db.BeginTransactionAsync(token);
        FinancialWriteReplay<object>? replay = null;
        if (operationKey is { } key)
        {
            await locks.LockStoreAsync(store, token);
            replay = new(db, store, actor, "DEBT_ADJUST", key, new { id, action, reason, amount, dueDate, code });
            if (await replay.FindAsync(token) is { } previous) return await EntryAsync(previous.ResultId, token);
        }
        await locks.LockFarmerProfileAsync(row.FarmerId, token);
        var account = await db.DebtAccounts.SingleAsync(a => a.Id == row.AccountId, token);
        var entry = await db.DebtEntries.Include(e => e.Actions).SingleAsync(e => e.Id == id, token);
        await db.AccrueInterestAsync(account, clock.UtcNow, token);
        bool? exceedsTotalExtension = null;
        DebtExtensionQuote? review = null;
        switch (action)
        {
            case "DISPUTE": entry.Dispute(reason.Trim(), actor); break;
            case "KEEP": entry.Keep(reason.Trim(), actor); break;
            case "CHANGE_DUE_DATE":
                if (dueDate == null || dueDate < Today) throw new BusinessRuleException("The new due date cannot be in the past.");
                if (!DebtLimits.WithinDueDateRange(dueDate.Value, Today))
                    throw new BusinessRuleException("The due date must be within three years of today.");
                // §1.1: owner-only, so it may go past the store's total extension limit (counted from the original due date);
                // that is recorded. It is not a rollover: the rollover count does not change.
                var policy = await db.StoreDebtPolicies.AsNoTracking().SingleOrDefaultAsync(p => p.StoreId == store, token)
                    ?? new StoreDebtPolicy(store);
                exceedsTotalExtension = policy.ExceedsTotalExtension(entry.OriginalDueDate, dueDate.Value);
                List<DebtEntry> purchase = entry.PlanType != CreditPlanType.Installments ? [entry]
                    : await db.DebtEntries.Where(e => e.DebtAccountId == entry.DebtAccountId
                        && e.SourceStockMovementId == entry.SourceStockMovementId && e.DeliveryAttemptId == entry.DeliveryAttemptId).ToListAsync(token);
                review = DebtExtensionQuote.Prepare(entry, purchase, Today, dueDate.Value, dueRequest?.ChargeInterest,
                    expected: dueRequest?.Review);
                entry.ChangeDueDate(dueDate.Value, reason.Trim(), actor, code);
                await db.ApproveOpenAsync(id, actor, clock.UtcNow, token); break;
            case "ADJUST": db.DebtTransactions.Add(account.AdjustEntry(entry, amount ?? 0, reason.Trim(), actor, clock.UtcNow, code)); break;
            case "WAIVE_INTEREST":
                // An adjustment settles interest first, so one no larger than the interest owed takes off interest only.
                var interestOwed = entry.InterestOutstanding + entry.OverdueInterestOutstanding;
                if ((amount ?? 0) > interestOwed)
                    throw new BusinessRuleException($"Chỉ miễn được tối đa {interestOwed:N0} đ tiền lãi còn nợ.",
                        new Dictionary<string, string[]> { ["amount"] = ["MORE_THAN_INTEREST"] });
                db.DebtTransactions.Add(account.AdjustEntry(entry, amount ?? 0, reason.Trim(), actor, clock.UtcNow, code)); break;
            case "CANCEL": db.DebtTransactions.Add(account.CancelEntry(entry, reason.Trim(), actor, clock.UtcNow, code)); break;
            default: throw new BusinessRuleException("Unknown debt action.");
        }
        await db.CloseSettledAsync([entry], clock.UtcNow, token);
        foreach (var a in entry.Actions.Where(a => db.DebtEntryActions.Entry(a).State == EntityState.Detached)) db.DebtEntryActions.Add(a);
        audit.Record($"DEBT_{action}", "DEBT_ENTRY", id, store, newValues: new
        {
            entry.OutstandingAmount, entry.DueDate, Status = EnumText.Format(entry.Status),
            ReasonCode = code is { } c ? EnumText.Format(c) : null, ExceedsTotalExtension = exceedsTotalExtension, Review = review,
            // The interest waived, named in the Farmer's notice.
            Amount = action == "WAIVE_INTEREST" ? amount : null,
        }, reason: reason);
        replay?.Record(id, clock.UtcNow);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return await EntryAsync(id, token);
    }

    public async Task<DebtEntryResponse> ManualAsync(Guid farmerId, ManualDebtEntryRequest request, CancellationToken token)
    {
        var actor = await access.OwnerActorAsync("DEBT.MANUAL", token);
        if (string.IsNullOrWhiteSpace(request.Reason)) throw new BusinessRuleException("Manual debt requires a reason.");
        if (request.IncurredOn is not { } incurred || incurred == default || incurred > Today)
            throw new BusinessRuleException("Nhập ngày phát sinh nợ hợp lệ, không sau hôm nay.");
        if (request.IsOpeningDebt && string.IsNullOrWhiteSpace(request.ProofFileUrl))
            throw new BusinessRuleException("Nợ cũ chuyển sang cần ảnh chứng từ.");
        if (request.ChargeInterest && (request.InterestStartsOn is not { } interestDay || interestDay < incurred))
            throw new BusinessRuleException("Ngày tính lãi không được trước ngày phát sinh nợ.");
        var store = await ActiveStore.GetIdAsync(db, token);
        await using var tx = await db.BeginTransactionAsync(token);
        // A debt put into a season shares the store lock with closing it (store first, then Farmer: the order everywhere),
        // so a season cannot be closed between the check below and the insert.
        await locks.LockStoreAsync(store, token);
        var replay = request.OperationKey is { } key
            ? new FinancialWriteReplay<object>(db, store, actor, "MANUAL_DEBT", key, new { FarmerId = farmerId, Request = request }) : null;
        if (replay is not null && await replay.FindAsync(token) is { } previous)
            return await EntryAsync(previous.ResultId, token);
        await locks.LockFarmerProfileAsync(farmerId, token);
        await access.FindAsync(farmerId, token);
        var account = await db.DebtAccounts.SingleOrDefaultAsync(a => a.StoreId == store && a.FarmerProfileId == farmerId, token);
        if (account == null) { account = new DebtAccount(store, farmerId); db.DebtAccounts.Add(account); }
        if (request.ExpectedBalance is null || request.ExpectedBalance != account.CurrentBalance)
            throw new ConflictException("Dư nợ đã thay đổi. Đóng hộp thoại và tải lại để xem lại trước khi ghi.");
        var number = await DocumentNumbers.NextAsync(db.DebtEntries.IgnoreQueryFilters().AsNoTracking().Select(e => e.EntryNumber),
            DocumentNumbers.DebtEntry, Today, token);
        // F3.13: a manual debt may belong to a season (open, of this store). Without a given due date it takes the season's
        // (D4 cap included); a season already past its due date needs an explicit date.
        CropSeason? season = null;
        DateOnly due;
        string? basis = null;
        if (request.CropSeasonId is { } seasonId)
        {
            season = await db.CropSeasons.AsNoTracking().SingleOrDefaultAsync(s => s.Id == seasonId && s.StoreId == store, token)
                ?? throw new BusinessRuleException("The season does not exist in this store.");
            if (season.IsClosed) throw new BusinessRuleException($"Season '{season.Code}' is closed; debt cannot be recorded in it.");
            if (request.DueDate is { } given)
            {
                due = given;
                basis = DebtDueCalculator.ManualBasis(season, Today);
            }
            else
            {
                if (season.PaymentDueDate < Today)
                    throw new BusinessRuleException($"The due date of season '{season.Code}' has passed; give a dueDate.");
                var calculated = DebtDueCalculator.Calculate(season, Today, 0, await DebtDueLookup.CapAsync(db, store, token));
                (due, basis) = (calculated.DueDate, calculated.Basis);
            }
        }
        else
        {
            due = request.DueDate ?? throw new BusinessRuleException("A due date is required without a season.");
        }

        if (due < incurred || due > Today.AddDays(DebtLimits.MaxHorizonDays))
            throw new BusinessRuleException("The due date must be within three years of today.");

        if (request.ChargeInterest && request.InterestStartsOn > due)
            throw new BusinessRuleException("Ngày tính lãi không được sau hạn trả.");
        // The monthly engine starts charging on the day after its base date.
        DebtEntryPlan? manualPlan = request.ChargeInterest
            ? new(CreditTerms.SeasonEnd(0, request.MonthlyInterestRate, 0), 1, request.InterestStartsOn!.Value.AddDays(-1)) : null;
        var posting = account.CreateManualAdjustmentEntry(number, request.Amount, due, actor, clock.UtcNow, note: request.Reason.Trim(),
            originCropSeasonId: season?.Id, dueBasis: basis, plan: manualPlan, incurredOn: incurred,
            isOpeningDebt: request.IsOpeningDebt, proofFileUrl: request.ProofFileUrl);
        db.DebtEntries.Add(posting.Entry); db.DebtTransactions.Add(posting.Transaction);
        replay?.Record(posting.Entry.Id, clock.UtcNow);
        audit.Record("DEBT_MANUAL_ENTRY", "DEBT_ENTRY", posting.Entry.Id, store,
            newValues: new { request.Amount, DueDate = due, CropSeasonId = season?.Id, request.IncurredOn, request.IsOpeningDebt, request.ProofFileUrl, request.ChargeInterest, request.InterestStartsOn, request.MonthlyInterestRate, request.ExpectedBalance, BalanceAfter = account.CurrentBalance }, reason: request.Reason);
        await db.SaveChangesAsync(token); await tx.CommitAsync(token);
        return await EntryAsync(posting.Entry.Id, token);
    }

    public async Task<DebtDashboardResponse> DashboardAsync(CancellationToken token)
    {
        await using var snapshot = await db.BeginSnapshotReadAsync(token);
        var asOf = clock.UtcNow;
        var store = await ActiveStore.GetIdAsync(db, token);
        var today = BusinessCalendar.Today(asOf);
        var dayStart = BusinessCalendar.StartOfDay(today);
        var monthStart = BusinessCalendar.StartOfDay(new DateOnly(today.Year, today.Month, 1));
        var tomorrow = BusinessCalendar.StartOfDay(today.AddDays(1));
        var q = Rows(store);
        var overdue = q.Where(e => e.Outstanding > 0 && e.Due < today);
        var collected = from t in db.DebtTransactions.AsNoTracking()
                        join a in db.DebtAccounts.AsNoTracking() on t.DebtAccountId equals a.Id
                        where a.StoreId == store && (t.TransactionType == DebtTransactionType.Payment && !db.DebtTransactions.Any(reverse => reverse.ReversalOfTransactionId == t.Id)) && t.Status == DebtTransactionStatus.Posted
                        select t;
        var top = await AccountsAsync(new DebtAccountListRequest { HasOutstanding = true, PageSize = 10 }, token);
        var recent = await payments.ListAsync(new PaymentListRequest { PaymentContext = "DEBT_REPAYMENT", Status = "PAID", PageSize = 10 }, null, token);
        var late = await EntriesAsync(new DebtEntryListRequest { OverdueOnly = true, SortBy = "DueDate", Descending = false, PageSize = 10 }, token);

        // F3.17: the current season is the open one collected next (the earliest due date not yet past).
        var current = await db.CropSeasons.AsNoTracking()
            .Where(s => s.StoreId == store && s.ClosedAt == null && s.PaymentDueDate >= today)
            .OrderBy(s => s.PaymentDueDate).Select(s => new DebtSeasonReference(s.Id, s.Code, s.Name)).FirstOrDefaultAsync(token);
        var soon = today.AddDays(DueSoonDays);
        var rule = await DecisionRuleAsync(store, token);
        var deciding = NeedingDecision(q, rule);
        var decisions = await deciding.OrderBy(e => e.Due).ThenBy(e => e.Id).Take(DashboardListSize).ToListAsync(token);
        var lastFollowUps = await followUps.LatestAsync(decisions.Select(e => e.AccountId).Distinct().ToList(), today, token);
        var alerts = CreditLimitAlerts(store);
        var alertRows = await alerts.OrderByDescending(a => a.Used / a.CreditLimit).ThenBy(a => a.FarmerProfileId)
            .Take(DashboardListSize).ToListAsync(token);

        var seasonTotals = await q.Where(e => e.Outstanding > 0).GroupBy(e => e.CollectionSeasonId)
            .Select(g => new { Id = g.Key, Count = g.Count(), Amount = g.Sum(e => e.Outstanding),
                Late = g.Sum(e => e.Due < today ? e.Outstanding : 0),
                DueSoon = g.Sum(e => e.Due >= today && e.Due <= soon ? e.Outstanding : 0),
                TodayAmount = g.Sum(e => e.Due == today ? e.Outstanding : 0), TodayCount = g.Count(e => e.Due == today),
                Interest = g.Sum(e => e.InterestOwed), Penalty = g.Sum(e => e.OverdueInterestOwed) }).ToListAsync(token);
        var calendar = await db.CropSeasons.AsNoTracking().Where(s => s.StoreId == store)
            .Select(s => new { s.Id, s.Name, s.PaymentDueDate }).ToDictionaryAsync(s => s.Id, token);
        var live = seasonTotals.Select(x => new LiveSeasonBalance(x.Id, x.Id.HasValue ? calendar[x.Id.Value].Name : "Ngoài vụ mùa",
            x.Id.HasValue ? calendar[x.Id.Value].PaymentDueDate : null, x.Count, x.Amount, x.Late)).OrderByDescending(s => s.Amount).ToList();
        return new(live.Sum(x => x.Amount), live.Sum(x => x.Overdue),
            await collected.Where(t => t.OccurredAt >= dayStart && t.OccurredAt < tomorrow).SumAsync(t => (decimal?)-t.AmountDelta, token) ?? 0,
            await collected.Where(t => t.OccurredAt >= monthStart && t.OccurredAt < tomorrow).SumAsync(t => (decimal?)-t.AmountDelta, token) ?? 0,
            await q.Where(e => e.Outstanding > 0).Select(e => e.FarmerId).Distinct().CountAsync(token),
            await overdue.Select(e => e.FarmerId).Distinct().CountAsync(token), top.Items, recent.Items, late.Items,
            current, current == null ? 0m : live.FirstOrDefault(x => x.SeasonId == current.Id)?.Amount ?? 0m,
            seasonTotals.Sum(x => x.DueSoon),
            await deciding.CountAsync(token), decisions.Select(e => Map(e, today, rule, lastFollowUps.GetValueOrDefault(e.AccountId))).ToList(),
            await alerts.CountAsync(token),
            alertRows.Select(a => new CreditLimitAlert(a.FarmerProfileId, a.FullName, a.PhoneNumber, a.CreditLimit, a.Used,
                Math.Max(0, a.CreditLimit - a.Used), a.Used >= a.CreditLimit ? "AT_LIMIT" : "NEAR_LIMIT")).ToList(),
            await followUps.DashboardAsync(store, today, asOf, token),
            seasonTotals.Sum(x => x.Amount - x.Interest - x.Penalty), seasonTotals.Sum(x => x.Interest), seasonTotals.Sum(x => x.Penalty),
            seasonTotals.Sum(x => x.TodayAmount), seasonTotals.Sum(x => x.TodayCount), live, asOf);
    }

    private const int DashboardListSize = 20;

    // Share of the limit from which a customer is "near the limit" (proposal, pending approval).
    private const decimal NearLimitShare = 0.9m;

    // Active credit customers whose used credit (unpaid principal + remaining active reservations) reaches 90 % of the limit.
    private IQueryable<AlertRow> CreditLimitAlerts(Guid store) =>
        from p in db.FarmerCreditProfiles.AsNoTracking()
        where p.StoreId == store && p.Status == FarmerCreditProfileStatus.Active && p.CreditLimit > 0
        let balance = CreditPrincipal.ForStore(db, store).Where(x => x.FarmerId == p.FarmerProfileId).Sum(x => x.Amount)
        let reserved = CreditPrincipal.ActiveReservations(db, store).Where(r => r.FarmerCreditProfileId == p.Id)
            .Sum(r => (decimal?)(r.AmountReserved - r.AmountConsumed - r.AmountReleased)) ?? 0m
        where balance + reserved >= p.CreditLimit * NearLimitShare
        select new AlertRow
        {
            FarmerProfileId = p.FarmerProfileId, FullName = p.FarmerProfile.User.FullName,
            PhoneNumber = p.FarmerProfile.User.PhoneNumber, CreditLimit = p.CreditLimit, Used = balance + reserved,
        };

    private sealed class AlertRow
    {
        public Guid FarmerProfileId { get; init; } public string FullName { get; init; } = ""; public string? PhoneNumber { get; init; }
        public decimal CreditLimit { get; init; } public decimal Used { get; init; }
    }

    public async Task<Guid> OwnCustomerAsync(CancellationToken token)
    {
        var actor = currentUser.UserId ?? throw new AuthenticationFailedException("Authentication is required.");
        return await db.FarmerProfiles.AsNoTracking().Where(f => f.UserId == actor && f.User.Role.Code == RoleCode.Farmer)
            .Select(f => (Guid?)f.Id).SingleOrDefaultAsync(token) ?? throw new ForbiddenException();
    }
    public async Task RequireOwnedEntryAsync(Guid entryId, Guid farmerId, CancellationToken token)
    {
        var store = await ActiveStore.GetIdAsync(db, token);
        if (!await Rows(store).AnyAsync(e => e.Id == entryId && e.FarmerId == farmerId, token)) throw new NotFoundException("Debt entry", entryId);
    }
    public async Task<DebtEntryResponse> DisputeOwnAsync(Guid id, string reason, CancellationToken token)
    {
        var own = await OwnCustomerAsync(token); await RequireOwnedEntryAsync(id, own, token);
        return await ActionCoreAsync(id, "DISPUTE", reason, null, null, currentUser.UserId!.Value, token);
    }

    // The payments of one purchase share their interest, so the whole purchase of each listed debt is read.
    private async Task<Dictionary<Guid, decimal>> UpcomingInterestAsync(IReadOnlyCollection<EntryRow> rows, CancellationToken token)
    {
        var sources = rows.Where(e => e.Plan is not null and not CreditPlanType.EndOfMonth && e.Outstanding > 0 && e.Movement is not null)
            .Select(e => e.Movement).Distinct().ToList();
        var manualIds = rows.Where(e => e.Plan is not null && e.Outstanding > 0 && e.Movement == null).Select(e => e.Id).ToList();
        var result = new Dictionary<Guid, decimal>();
        if (sources.Count == 0 && manualIds.Count == 0) return result;
        var entries = await db.DebtEntries.AsNoTracking().Where(e => (sources.Contains(e.SourceStockMovementId) || manualIds.Contains(e.Id)) && e.PlanType != null
            && e.Status != DebtEntryStatus.Cancelled && e.Status != DebtEntryStatus.Disputed).ToListAsync(token);
        foreach (var purchase in entries.GroupBy(e => (e.SourceStockMovementId, e.DeliveryAttemptId, ManualId: e.SourceStockMovementId == null ? e.Id : (Guid?)null)))
        {
            if (purchase.Where(e => e.OutstandingAmount > 0).Max(e => e.InterestAccruedThrough) is not { } through) continue;
            var first = purchase.First();
            var interest = CreditInterest.Upcoming(first.Terms!, first.ReceivedOn!.Value, purchase.Select(e =>
                e.BalanceForInterest()).ToList(),
                through);
            foreach (var entry in purchase) result[entry.Id] = interest[entry.InstallmentNumber];
        }

        return result;
    }

    private static DebtEntryListItem Map(EntryRow e, DateOnly today, DecisionRule rule, DebtFollowUpSummary? lastFollowUp, decimal upcoming = 0) =>
        new(e.Id, e.Number, e.FarmerId, e.FullName, e.Phone,
        EnumText.Format(e.Source), e.OrderNumber, e.Original, e.Paid, e.Outstanding, e.Due, e.Outstanding > 0 && e.Due < today,
        e.Outstanding > 0 ? Math.Max(0, today.DayNumber - e.Due.DayNumber) : 0, EnumText.Format(e.Status), e.CreatedAt,
        e.OriginSeason, e.CollectionSeason, e.OriginalDue, e.Rollovers, e.Rollovers > 0, DueState(e.Outstanding, e.Due, today),
        rule.Applies(e), lastFollowUp, e.Reduced,
        new(e.Plan is { } plan ? EnumText.Format(plan) : null, e.InstallmentNumber, e.InstallmentCount, e.ReceivedOn,
            e.Outstanding - e.InterestOwed - e.OverdueInterestOwed, e.InterestOwed, e.OverdueInterestOwed, e.InterestTotal, e.OverdueInterestTotal, upcoming));
    private static DebtTransactionResponse MapTransaction(DebtTransaction t) => new(t.Id, t.DebtEntryId, EnumText.Format(t.TransactionType),
        t.AmountDelta, t.BalanceAfter - t.AmountDelta, t.BalanceAfter, t.OccurredAt, EnumText.Format(t.Status), t.PaymentAllocationId,
        t.SalesReturnId, t.DebtEntryActionId, t.Note, t.CreatedBy, t.PrincipalDelta, t.InterestDelta, t.OverdueInterestDelta);
    private sealed class EntryRow
    {
        public Guid Id { get; init; } public Guid AccountId { get; init; } public Guid FarmerId { get; init; }
        public string Number { get; init; } = ""; public string FullName { get; init; } = ""; public string? Phone { get; init; }
        public Guid? OrderId { get; init; } public string? OrderNumber { get; init; } public DebtEntrySourceType Source { get; init; }
        public decimal Original { get; init; } public decimal Paid { get; init; } public decimal Reduced { get; init; }
        public decimal Outstanding { get; init; }
        public DateOnly Due { get; init; } public DebtEntryStatus Status { get; init; } public DateTimeOffset CreatedAt { get; init; }
        public Guid? OriginSeasonId { get; init; } public Guid? CollectionSeasonId { get; init; } public DateOnly OriginalDue { get; init; }
        public Guid? Movement { get; init; }
        public CreditPlanType? Plan { get; init; } public int InstallmentNumber { get; init; } public int InstallmentCount { get; init; }
        public DateOnly? ReceivedOn { get; init; } public decimal InterestOwed { get; init; } public decimal OverdueInterestOwed { get; init; }
        public decimal InterestTotal { get; init; } public decimal OverdueInterestTotal { get; init; }
        public int Rollovers { get; init; } public DebtSeasonReference? OriginSeason { get; init; }
        public DebtSeasonReference? CollectionSeason { get; init; }
    }
}
