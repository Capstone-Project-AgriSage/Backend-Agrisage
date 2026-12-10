using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Credit;
using AgriSage.Application.Features.Payments;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Orders.Entities;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Orders;

// Shared step (api-flows README §3.2 / §4.9; task F1.6, FLOW_1 §8), also used by the Farmer's own cancel (F2.3) after
// its ownership check. On a tracked order with its items loaded, inside the caller's transaction (the order is locked);
// it never saves:
//   order.Cancel → give the stock reservation back → IOrderSettlementGuard.ReleaseAsync (credit reservation) →
//   IOrderPaymentCancellation (cancel pending payments, give prepayment back, request the refunds).
// Only before anything was fulfilled (PENDING_CONFIRMATION … READY_FOR_FULFILLMENT); afterwards the rest of a line is
// cancelled with cancel-remaining.
public sealed class OrderCanceller(
    IAgriSageDbContext context,
    IRowLockService locks,
    IOrderSettlementGuard settlementGuard,
    IOrderPaymentCancellation paymentCancellation)
{
    public async Task<IReadOnlyList<CancellationRefundInfo>> CancelAsync(
        Order order, Guid actorId, DateTimeOffset at, string reason, CancellationToken cancellationToken,
        bool exchangeVoid = false)
    {
        // The replacement of an exchange holds exchange credit: it is never cancelled (EXCHANGES.md, exchange at home).
        // A failed delivery is attempted again instead. Only the exchange workflow voids it (`exchangeVoid`), when a one-trip
        // exchange is cancelled, refused at the door or not paid in time: the exchange credit is given back as a noncash refund.
        if (!exchangeVoid && await context.SalesExchanges.AsNoTracking().AnyAsync(e => e.ReplacementOrderId == order.Id, cancellationToken))
        {
            throw new AgriSage.Application.Common.Exceptions.BusinessRuleException(
                "Đơn thay thế của đổi hàng không thể hủy; nếu giao không thành công, hãy giao lại.");
        }

        var notes = await context.Deliveries.Include(d => d.Items).ThenInclude(i => i.LotAllocations)
            .Include(d => d.Attempts).Where(d => d.OrderId == order.Id).ToListAsync(cancellationToken);
        // Use the tracked state: physical receipt and cancellation may be steps of this same transaction.
        if (notes.Any(d => d.IssueStockMovementId != null && d.StockReturnedAt == null
            && d.Items.Any(i => i.PlannedBaseQuantity > i.DeliveredBaseQuantity + i.CancelledBaseQuantity)))
            throw new AgriSage.Application.Common.Exceptions.BusinessRuleException("Receive undelivered goods from the driver before cancellation.");
        foreach (var note in notes.Where(d => d.Status != AgriSage.Domain.Features.Deliveries.Enums.DeliveryStatus.Delivered
            && d.Status != AgriSage.Domain.Features.Deliveries.Enums.DeliveryStatus.Cancelled))
        { await locks.LockDeliveryAsync(note.Id, cancellationToken); note.Cancel(actorId, at, reason); }
        order.Cancel(actorId, at, reason);
        if (order.FarmerProfileId is { } farmer) await locks.LockFarmerProfileAsync(farmer, cancellationToken);

        await ReleaseReservationAsync(order, actorId, at, reason, cancellationToken);
        await settlementGuard.ReleaseAsync(order, actorId, reason, cancellationToken);

        return await paymentCancellation.ReverseForCancelledOrderAsync(order, actorId, reason, cancellationToken);
    }

    private async Task ReleaseReservationAsync(Order order, Guid actorId, DateTimeOffset at, string reason, CancellationToken cancellationToken)
    {
        var reservation = await context.InventoryReservations.Include(r => r.Items)
            .FirstOrDefaultAsync(
                r => r.OrderId == order.Id
                    && (r.Status == InventoryReservationStatus.Active || r.Status == InventoryReservationStatus.PartiallyConsumed),
                cancellationToken);
        if (reservation is null)
        {
            return; // a PENDING order holds no stock
        }

        var open = reservation.Items.Where(i => !i.IsDeleted && i.RemainingQuantity > 0).ToList();
        var lotIds = open.Select(i => i.InventoryLotId).Distinct().ToList();
        await locks.LockLotBalancesAsync(lotIds, cancellationToken);
        var lots = await context.InventoryLots.Include(l => l.Balance)
            .Where(l => lotIds.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, cancellationToken);

        foreach (var line in open)
        {
            lots[line.InventoryLotId].ReleaseReservation(line.RemainingQuantity, line.PackagingKind);
        }

        if (reservation.Items.Any(i => i.BaseQuantityConsumed > 0))
            reservation.ReleaseRemaining(actorId, at, reason); // dispatch already consumed stock before a physical return
        else reservation.Cancel(actorId, at, reason);
    }
}
