using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Auth;
using AgriSage.Application.Features.Customers;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Debt.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Debt;

public sealed class DebtExtensionService(
    IAgriSageDbContext db,
    IRowLockService locks,
    CustomerWrites access,
    ICurrentUserService currentUser,
    AuditTrail audit,
    IDateTimeProvider clock,
    IDebtService debts) : IDebtExtensionService
{
    private const int MinNote = 5, MaxNote = 500, MaxRows = 200;

    public async Task<DebtExtensionRequestResponse> RequestOwnAsync(Guid debtEntryId, DebtExtensionRequestInput input, CancellationToken token)
    {
        var farmer = await debts.OwnCustomerAsync(token);
        await debts.RequireOwnedEntryAsync(debtEntryId, farmer, token);
        if (!EnumText.TryParse<DebtReasonCode>(input.ReasonCode, out var code) || !DebtReasonCodes.AllowsRollover(code))
            throw new BusinessRuleException("The reason must be one of MAT_MUA, THIEN_TAI, KHO_KHAN or KHAC.");
        var note = (input.Note ?? "").Trim();
        if (note.Length < MinNote || note.Length > MaxNote)
            throw new BusinessRuleException($"The note must be {MinNote} to {MaxNote} characters.");

        var store = await ActiveStore.GetIdAsync(db, token);
        var actor = currentUser.UserId ?? throw new AuthenticationFailedException("Authentication is required.");
        await using var tx = await db.BeginTransactionAsync(token);
        await locks.LockFarmerProfileAsync(farmer, token);
        var entry = await (from e in db.DebtEntries.AsNoTracking()
                           join a in db.DebtAccounts.AsNoTracking() on e.DebtAccountId equals a.Id
                           where e.Id == debtEntryId && a.StoreId == store && a.FarmerProfileId == farmer
                           select new { e.Id, e.EntryNumber, e.OutstandingAmount, e.DueDate, e.Status, e.PlanType }).SingleOrDefaultAsync(token)
            ?? throw new NotFoundException("Debt entry", debtEntryId);
        if (entry.OutstandingAmount <= 0 || entry.Status is DebtEntryStatus.Paid or DebtEntryStatus.Cancelled)
            throw new BusinessRuleException("Only a debt that still has money owed can be extended.");
        if (entry.Status == DebtEntryStatus.Disputed)
            throw new BusinessRuleException("A debt under dispute cannot be extended until the dispute is settled.");
        if (entry.PlanType is not (null or CreditPlanType.SeasonEnd))
            throw new BusinessRuleException("Only a debt paid at the season end can be extended; ask the store about this due date.");
        if (await db.DebtExtensionRequests.AnyAsync(r => r.DebtEntryId == debtEntryId && r.Status == DebtExtensionRequest.Pending, token))
            throw new BusinessRuleException("There is already an open extension request for this debt entry.");

        var request = new DebtExtensionRequest(store, debtEntryId, farmer, EnumText.Format(code), note, actor, clock.UtcNow);
        db.DebtExtensionRequests.Add(request);
        audit.Record("DEBT_EXTENSION_REQUESTED", "DEBT_ENTRY", debtEntryId, store, null,
            new { entry.OutstandingAmount, entry.DueDate, ReasonCode = request.ReasonCode, RequestId = request.Id }, note);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return await OneAsync(request.Id, token);
    }

    public async Task<IReadOnlyList<DebtExtensionRequestResponse>> ListOwnAsync(DebtExtensionListRequest request, CancellationToken token)
    {
        var farmer = await debts.OwnCustomerAsync(token);
        return await QueryAsync(request, farmer, token);
    }

    public async Task<IReadOnlyList<DebtExtensionRequestResponse>> ListAsync(DebtExtensionListRequest request, CancellationToken token)
    {
        await access.ActorAsync("DEBT.READ", token);
        return await QueryAsync(request, null, token);
    }

    public async Task<DebtExtensionRequestResponse> RejectAsync(Guid requestId, DebtExtensionRejectRequest request, CancellationToken token)
    {
        var actor = await access.ActorAsync("DEBT.ROLLOVER", token);
        if (string.IsNullOrWhiteSpace(request.Note)) throw new BusinessRuleException("Rejecting an extension request needs a note.");
        var store = await ActiveStore.GetIdAsync(db, token);
        await using var tx = await db.BeginTransactionAsync(token);
        var existing = await db.DebtExtensionRequests.AsNoTracking().Where(r => r.Id == requestId && r.StoreId == store)
            .Select(r => new { r.FarmerProfileId }).SingleOrDefaultAsync(token) ?? throw new NotFoundException("Extension request", requestId);
        await locks.LockFarmerProfileAsync(existing.FarmerProfileId, token);
        var entity = await db.DebtExtensionRequests.SingleAsync(r => r.Id == requestId, token);
        if (!entity.IsPending) throw new BusinessRuleException("The extension request was already answered.");
        entity.Reject(actor, clock.UtcNow, request.Note);
        audit.Record("DEBT_EXTENSION_REJECTED", "DEBT_ENTRY", entity.DebtEntryId, store, null,
            new { RequestId = entity.Id, entity.ReasonCode }, request.Note.Trim());
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return await OneAsync(requestId, token);
    }

    private async Task<DebtExtensionRequestResponse> OneAsync(Guid id, CancellationToken token)
    {
        var rows = await ProjectAsync(db.DebtExtensionRequests.AsNoTracking().Where(r => r.Id == id), token);
        return rows.Single();
    }

    private async Task<IReadOnlyList<DebtExtensionRequestResponse>> QueryAsync(DebtExtensionListRequest request, Guid? farmer, CancellationToken token)
    {
        var store = await ActiveStore.GetIdAsync(db, token);
        var q = db.DebtExtensionRequests.AsNoTracking().Where(r => r.StoreId == store);
        if (farmer is { } f) q = q.Where(r => r.FarmerProfileId == f);
        if (request.DebtEntryId is { } entry) q = q.Where(r => r.DebtEntryId == entry);
        if (!string.IsNullOrWhiteSpace(request.Status)) { var s = request.Status.Trim().ToUpperInvariant(); q = q.Where(r => r.Status == s); }
        return await ProjectAsync(q.OrderByDescending(r => r.RequestedAt).Take(MaxRows), token);
    }

    private async Task<IReadOnlyList<DebtExtensionRequestResponse>> ProjectAsync(IQueryable<DebtExtensionRequest> q, CancellationToken token)
    {
        var rows = await (from r in q
                          join e in db.DebtEntries.AsNoTracking() on r.DebtEntryId equals e.Id
                          join f in db.FarmerProfiles.AsNoTracking() on r.FarmerProfileId equals f.Id
                          orderby r.RequestedAt descending
                          select new { r, e.EntryNumber, e.OutstandingAmount, e.DueDate, f.User.FullName }).ToListAsync(token);
        return rows.Select(x => new DebtExtensionRequestResponse(x.r.Id, x.r.DebtEntryId, x.EntryNumber, x.r.FarmerProfileId, x.FullName,
            x.OutstandingAmount, x.DueDate, x.r.ReasonCode, x.r.Note, x.r.Status, x.r.RequestedAt, x.r.DecidedAt, x.r.DecisionNote)).ToList();
    }
}

internal static class DebtExtensionApproval
{
    // The store extended the entry (rollover or new due date): the open request, if any, is answered "yes".
    public static async Task ApproveOpenAsync(this IAgriSageDbContext db, Guid debtEntryId, Guid actor, DateTimeOffset at, CancellationToken token)
    {
        var open = await db.DebtExtensionRequests.SingleOrDefaultAsync(r => r.DebtEntryId == debtEntryId && r.Status == DebtExtensionRequest.Pending, token);
        open?.Approve(actor, at, "Cửa hàng đã gia hạn khoản nợ");
    }

    // D2: an entry with nothing left to pay (paid, returned, reduced to zero or written off) needs no extension: its open
    // request is closed so it no longer waits for an answer. Call after the entries changed, before saving.
    public static async Task CloseSettledAsync(this IAgriSageDbContext db, IEnumerable<DebtEntry> entries, DateTimeOffset at,
        CancellationToken token)
    {
        var settled = entries.Where(e => e.OutstandingAmount == 0).Select(e => e.Id).Distinct().ToList();
        if (settled.Count == 0) return;
        var open = await db.DebtExtensionRequests
            .Where(r => settled.Contains(r.DebtEntryId) && r.Status == DebtExtensionRequest.Pending).ToListAsync(token);
        foreach (var request in open) request.Close(at, "Khoản nợ không còn tiền phải trả nên yêu cầu gia hạn tự đóng");
    }
}
