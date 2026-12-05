using AgriSage.Application.Common;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Payments.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Orders;

// P3 (FLOW_2 §5, 2026-12-05): a Farmer's online FULL_PAYMENT order that nobody pays does not wait for ever. Once it has
// stayed PENDING_CONFIRMATION for UnpaidHours after it was placed and after the last payment attempt (so no payOS link
// can still be open: links last PayOS:LinkExpiryMinutes), with no money in (no PAID, PARTIALLY_REFUNDED or REFUNDED
// payment), it is cancelled with L1's OrderCanceller. A payment still PENDING is closed by the canceller, which first asks
// payOS: a link payOS reports PAID stops the cancellation (the order is retried after the payment is synced).
// ORDER_CANCELLED (automatic = true) tells the Farmer and the store team. Run by the background worker; one order per
// transaction, re-checked under the order lock.
public sealed class UnpaidOrderExpiryService(
    IAgriSageDbContext context,
    IRowLockService locks,
    OrderCanceller canceller,
    IDateTimeProvider clock,
    AuditTrail audit)
{
    public const int UnpaidHours = 24;
    public const string Reason = "Tự động hủy: đơn chưa được thanh toán sau 24 giờ.";

    public async Task<IReadOnlyList<Guid>> DueAsync(int batchSize, CancellationToken cancellationToken)
    {
        var cutoff = clock.UtcNow.AddHours(-UnpaidHours);
        return await Due(cutoff).OrderBy(o => o.CreatedAt).Take(batchSize).Select(o => o.Id).ToListAsync(cancellationToken);
    }

    // True when the order was cancelled; false when it no longer qualifies (paid, confirmed, cancelled meanwhile).
    public async Task<bool> ExpireAsync(Guid orderId, CancellationToken cancellationToken)
    {
        await using var transaction = await context.BeginTransactionAsync(cancellationToken);
        await locks.LockOrderAsync(orderId, cancellationToken);
        var now = clock.UtcNow;
        if (!await Due(now.AddHours(-UnpaidHours)).AnyAsync(o => o.Id == orderId, cancellationToken))
        {
            return false;
        }

        var order = await context.Orders.Include(o => o.Items).SingleAsync(o => o.Id == orderId, cancellationToken);
        // There is no system user: the order is cancelled in the name of the Farmer who placed it; the audit row has no
        // actor and says automatic = true.
        await canceller.CancelAsync(order, order.CreatedBy, now, Reason, cancellationToken);
        audit.Record("ORDER_CANCELLED", "ORDER", order.Id, order.StoreId,
            new { status = EnumText.Format(OrderStatus.PendingConfirmation) },
            new { status = EnumText.Format(order.Status), automatic = true, unpaidHours = UnpaidHours, order.OrderNumber },
            Reason);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private IQueryable<Domain.Features.Orders.Entities.Order> Due(DateTimeOffset cutoff) =>
        context.Orders.AsNoTracking().Where(o =>
            o.Status == OrderStatus.PendingConfirmation
            && o.SettlementType == SettlementType.FullPayment
            && (o.Source == OrderSource.FarmerWeb || o.Source == OrderSource.FarmerMobile)
            && o.CreatedAt <= cutoff
            && !context.SalesExchanges.Any(e => e.ReplacementOrderId == o.Id)
            && !context.Payments.Any(p => p.OrderId == o.Id
                && (p.CreatedAt > cutoff || p.Status == PaymentStatus.Paid
                    || p.Status == PaymentStatus.PartiallyRefunded || p.Status == PaymentStatus.Refunded)));
}
