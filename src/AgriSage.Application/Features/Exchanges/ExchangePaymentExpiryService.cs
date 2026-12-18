using AgriSage.Application.Common;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Exchanges.Entities;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Payments.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Exchanges;

// One-trip exchange at home (EXCHANGES.md, 2026-12-07): a positive difference is paid by payOS within 3 days of approval.
// After 1 day without payment the Farmer is reminded once (EXCHANGE_PAYMENT_REQUIRED); after 3 days the replacement order
// and the exchange are cancelled. Nothing has moved yet, so nothing is refunded except the noncash exchange credit.
// A payOS link payOS reports PAID stops the cancellation (OrderPaymentCancellation), and the exchange is retried later.
// Run by the background worker; one exchange per transaction, re-checked under the locks.
public sealed class ExchangePaymentExpiryService(IAgriSageDbContext db, IRowLockService locks, ExchangeOneTrip oneTrip,
    IDateTimeProvider clock, AuditTrail audit)
{
    public const string Reason = "Tự động hủy đổi hàng: chưa thanh toán phần chênh lệch sau 3 ngày.";

    public async Task<int> RemindAsync(int batchSize, CancellationToken token)
    {
        var now = clock.UtcNow;
        var due = await Waiting().Where(e => e.PaymentRemindedAt == null
                // a day after approval: due − 3 days + 1 day ≤ now
                && e.PaymentDueAt <= now.AddDays(ExchangeOneTrip.PaymentDays - ExchangeOneTrip.ReminderAfterDays)
                && e.PaymentDueAt > now)
            .OrderBy(e => e.PaymentDueAt).Take(batchSize).Select(e => e.Id).ToListAsync(token);
        foreach (var id in due)
        {
            await using var transaction = await db.BeginTransactionAsync(token);
            var e = await db.SalesExchanges.SingleAsync(x => x.Id == id, token);
            if (e.Status != ExchangeStatus.Approved || e.PaymentRemindedAt is not null) continue;
            var order = await db.Orders.AsNoTracking().Where(o => o.Id == e.ReplacementOrderId)
                .Select(o => new { o.Id, o.OrderNumber }).SingleAsync(token);
            e.MarkPaymentReminded(now);
            audit.Record("EXCHANGE_PAYMENT_REQUIRED", "ORDER", order.Id, e.StoreId,
                newValues: new { amount = e.Difference, orderNumber = order.OrderNumber, dueAt = e.PaymentDueAt, reminder = true });
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
        }

        return due.Count;
    }

    public Task<List<Guid>> DueAsync(int batchSize, CancellationToken token)
    {
        var now = clock.UtcNow;
        return Waiting().Where(e => e.PaymentDueAt <= now).OrderBy(e => e.PaymentDueAt).Take(batchSize).Select(e => e.Id).ToListAsync(token);
    }

    // True when the exchange was cancelled; false when it no longer qualifies (paid, confirmed or cancelled meanwhile).
    public async Task<bool> ExpireAsync(Guid exchangeId, CancellationToken token)
    {
        await using var transaction = await db.BeginTransactionAsync(token);
        var header = await db.SalesExchanges.AsNoTracking().Where(e => e.Id == exchangeId)
            .Select(e => new { e.OrderId, e.SalesReturnId }).SingleAsync(token);
        await locks.LockOrderAsync(header.OrderId, token);
        await locks.LockSalesReturnAsync(header.SalesReturnId, token);
        var now = clock.UtcNow;
        if (!await Waiting().AnyAsync(e => e.Id == exchangeId && e.PaymentDueAt <= now, token)) return false;

        var e = await db.SalesExchanges.Include(x => x.Items).SingleAsync(x => x.Id == exchangeId, token);
        var r = await db.SalesReturns.Include(x => x.Items).Include(x => x.Refunds).Include(x => x.Pickups)
            .SingleAsync(x => x.Id == e.SalesReturnId, token);
        // No system user: cancelled in the name of the Farmer who asked, as unpaid orders are (the audit says automatic).
        await oneTrip.VoidReplacementAsync(e, e.RequestedBy, now, Reason, true, token);
        e.Cancel();
        r.Cancel(e.RequestedBy, now, Reason);
        audit.Record("EXCHANGE_EXPIRED", "EXCHANGE", e.Id, e.StoreId,
            newValues: new { e.Status, e.ReplacementOrderId, automatic = true, paymentDays = ExchangeOneTrip.PaymentDays }, reason: Reason);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return true;
    }

    // Approved one-trip exchanges whose replacement still waits for the difference: no money in except exchange credit.
    private IQueryable<SalesExchange> Waiting() =>
        db.SalesExchanges.AsNoTracking().Where(e => e.OneTrip && e.Status == ExchangeStatus.Approved && e.PaymentDueAt != null
            && db.Orders.Any(o => o.Id == e.ReplacementOrderId && o.Status == OrderStatus.PendingConfirmation)
            && !db.Payments.Any(p => p.OrderId == e.ReplacementOrderId && p.PaymentMethod != PaymentMethod.ExchangeCredit
                && (p.Status == PaymentStatus.Paid || p.Status == PaymentStatus.PartiallyRefunded || p.Status == PaymentStatus.Refunded)));
}
