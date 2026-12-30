using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Customers;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Debt.Enums;
using AgriSage.Domain.Features.Payments.Entities;
using AgriSage.Domain.Features.Payments.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Payments;

public sealed record ReverseDebtReceiptRequest(string Reason, long AccountVersion, Guid? OperationKey = null);
public sealed record ReverseDebtReceiptLine(string EntryNumber, decimal Principal, decimal Interest, decimal OverdueInterest);
public sealed record ReverseDebtReceiptPreview(Guid PaymentId, long AccountVersion, decimal Before, decimal After,
    IReadOnlyList<ReverseDebtReceiptLine> Lines, string? BlockedReason);

public sealed class DebtReceiptReversals(IAgriSageDbContext db, IRowLockService locks, CustomerWrites access,
    IDateTimeProvider clock, PaymentQueries queries, AuditTrail audit)
{
    private sealed record Review(Payment Receipt, DebtAccount Account, List<DebtTransaction> Sources,
        Dictionary<Guid, DebtEntry> Entries, ReverseDebtReceiptPreview Preview);

    public async Task<ReverseDebtReceiptPreview> PreviewAsync(Guid id, CancellationToken token)
    {
        await access.OwnerActorAsync("DEBT.ADJUST", token);
        await access.OwnerActorAsync("PAYMENTS.READ", token);
        var store = await ActiveStore.GetIdAsync(db, token);
        await using var snapshot = await db.BeginSnapshotReadAsync(token);
        return (await InspectAsync(store, id, false, token)).Preview;
    }

    public async Task<PaymentResponse> ReverseAsync(Guid id, ReverseDebtReceiptRequest request, CancellationToken token)
    {
        var actor = await access.OwnerActorAsync("DEBT.ADJUST", token);
        await access.OwnerActorAsync("PAYMENTS.READ", token);
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 500 || request.OperationKey is not { } key)
            throw new BusinessRuleException("Nhập lý do hủy phiếu, tối đa 500 ký tự.");
        var store = await ActiveStore.GetIdAsync(db, token);
        await using var tx = await db.BeginTransactionAsync(token);
        await locks.LockStoreAsync(store, token);
        var replay = new FinancialWriteReplay<object>(db, store, actor, "DEBT_CASH_REVERSAL", key, new { id, request });
        if (await replay.FindAsync(token) is { } prior) return await queries.GetAsync(prior.ResultId, null, token);
        var r = await InspectAsync(store, id, true, token);
        if (r.Preview.BlockedReason is { } reason) throw new BusinessRuleException(reason);
        if (r.Account.Version != request.AccountVersion)
            throw new ConflictException("Sổ nợ đã thay đổi. Hãy xem lại phiếu.");
        var now = clock.UtcNow;
        if (BusinessCalendar.Today(now) != BusinessCalendar.Today(r.Receipt.ConfirmedAt!.Value))
            throw new BusinessRuleException("Đã sang ngày mới. Vui lòng đối soát phiếu.");
        foreach (var source in r.Sources)
        {
            var line = r.Account.RestorePayment(r.Entries[source.DebtEntryId!.Value], source, request.Reason.Trim(), actor, now);
            db.DebtTransactions.Add(line);
        }
        r.Receipt.CancelIncorrectDebtReceipt(actor, now, request.Reason.Trim());
        audit.Record("DEBT_CASH_REVERSED", "PAYMENT", id, store, newValues: r.Preview, reason: request.Reason.Trim());
        replay.Record(id, now);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return await queries.GetAsync(id, null, token);
    }

    private async Task<Review> InspectAsync(Guid store, Guid id, bool write, CancellationToken token)
    {
        if (write) await locks.LockPaymentAsync(id, token);
        var payment = await db.Payments.Include(p => p.Allocations)
            .SingleOrDefaultAsync(p => p.Id == id && p.StoreId == store && p.PaymentContext == PaymentContext.DebtRepayment, token)
            ?? throw new NotFoundException("Payment", id);
        var farmer = payment.PayerFarmerProfileId ?? throw new BusinessRuleException("Thiếu thông tin người trả.");
        if (write) await locks.LockFarmerProfileAsync(farmer, token);
        var account = await db.DebtAccounts.SingleAsync(a => a.StoreId == store && a.FarmerProfileId == farmer, token);
        var allocationIds = payment.Allocations.Select(a => a.Id).ToArray();
        var sources = await db.DebtTransactions.Where(t => t.DebtAccountId == account.Id &&
            t.PaymentAllocationId.HasValue && allocationIds.Contains(t.PaymentAllocationId.Value)
            && t.TransactionType == DebtTransactionType.Payment && t.Status == DebtTransactionStatus.Posted)
            .OrderBy(t => t.OccurredAt).ThenBy(t => t.Id).ToListAsync(token);
        var ids = sources.Select(s => s.DebtEntryId).OfType<Guid>().Distinct().ToArray();
        var entries = await db.DebtEntries.Where(e => e.DebtAccountId == account.Id && ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, token);
        Review Result(string? blocked)
        {
            var lines = sources.Where(t => t.DebtEntryId.HasValue && entries.ContainsKey(t.DebtEntryId.Value))
                .Select(t => new ReverseDebtReceiptLine(entries[t.DebtEntryId!.Value].EntryNumber,
                    -t.PrincipalDelta, -t.InterestDelta, -t.OverdueInterestDelta)).ToList();
            return new(payment, account, sources, entries, new(id, account.Version, account.CurrentBalance,
                account.CurrentBalance + (blocked is null ? payment.Amount : 0), lines, blocked));
        }

        if (payment.Status != PaymentStatus.Paid) return Result("Phiếu chưa thu hoặc đã hủy. Xem lịch sử phiếu để đối chiếu.");
        if (payment.PaymentMethod != PaymentMethod.Cash)
            return Result("Đối chiếu mã giao dịch, sao kê và chứng từ với chủ cửa hàng. Không tự động hoàn tiền.");
        if (payment.ConfirmedAt is not { } at || BusinessCalendar.Today(at) != BusinessCalendar.Today(clock.UtcNow))
            return Result("Phiếu khác ngày. Cần đối soát với chủ cửa hàng trước khi điều chỉnh.");
        if (sources.Count == 0 || sources.Count != allocationIds.Length || entries.Count != sources.Count
            || sources.Any(t => t.PreviousDebtStatus is null || !payment.Allocations.Any(a =>
                a.Id == t.PaymentAllocationId && a.DebtEntryId == t.DebtEntryId && a.AllocatedAmount == -t.AmountDelta && a.IsActive))
            || sources.Sum(t => -t.AmountDelta) != payment.Amount)
            return Result("Không đủ lịch sử phân bổ để khôi phục an toàn. Hãy đối soát thủ công.");

        var seasons = entries.Values.SelectMany(e => new[] { e.CollectionCropSeasonId, e.OriginCropSeasonId }).OfType<Guid>().Distinct().ToArray();
        if (await db.CropSeasons.CountAsync(s => seasons.Contains(s.Id) && s.StoreId == store && s.ClosedAt == null, token) != seasons.Length)
            return Result("Vụ liên quan đã khóa hoặc không còn khả dụng. Hãy đối soát thủ công.");

        var sourceIds = sources.Select(t => t.Id).ToArray();
        var last = sources[^1];
        if (account.CurrentBalance != last.BalanceAfter ||
            await db.DebtTransactions.AnyAsync(t => t.DebtAccountId == account.Id &&
                ((t.ReversalOfTransactionId.HasValue && sourceIds.Contains(t.ReversalOfTransactionId.Value))
                  || t.OccurredAt > last.OccurredAt || t.OccurredAt == last.OccurredAt && t.Id.CompareTo(last.Id) > 0), token)
            || await db.DebtEntryActions.AnyAsync(a => ids.Contains(a.DebtEntryId) && a.CreatedAt >= at, token)
            || await db.DebtExtensionRequests.AnyAsync(r => ids.Contains(r.DebtEntryId) && (r.RequestedAt >= at || r.DecidedAt >= at), token)
            || await db.Refunds.AnyAsync(r => r.OriginalPaymentId == id, token)
            || await db.CreditReservations.AnyAsync(r => r.StoreId == store && r.ReservedAt > at &&
                db.FarmerCreditProfiles.Any(p => p.Id == r.FarmerCreditProfileId && p.FarmerProfileId == farmer), token))
            return Result("Đã có nghiệp vụ liên quan sau lần thu. Hãy đối soát thủ công trước khi điều chỉnh.");
        return Result(null);
    }
}
