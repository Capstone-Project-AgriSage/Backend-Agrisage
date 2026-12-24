using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Payments;
using AgriSage.Domain.Common;
using AgriSage.Domain.Features.Deliveries.Enums;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Stores.Enums;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Deliveries;

public sealed record DeliveryScheduleRequest(DateTimeOffset? ScheduledAt = null, string? Note = null);
public sealed record ReceiveDeliveryRemainderRequest(string Reason, bool ReceivedAll);
public sealed class DeliveryScheduleValidator : AbstractValidator<DeliveryScheduleRequest>
{
    public DeliveryScheduleValidator() => RuleFor(r => r.Note).MaximumLength(1000);
}
public sealed class ReceiveDeliveryRemainderValidator : AbstractValidator<ReceiveDeliveryRemainderRequest>
{
    public ReceiveDeliveryRemainderValidator()
    {
        RuleFor(r => r.Reason).NotEmpty().MaximumLength(1000);
        RuleFor(r => r.ReceivedAll).Equal(true).WithMessage("Confirm physical receipt of every undelivered item.");
    }
}

public sealed class DeliveryPreparationService(IAgriSageDbContext db, DeliveryAccess access, IRowLockService locks,
    IDateTimeProvider clock, AuditTrail audit, DeliveryQueries queries, IPayOsPaymentService? payOs,
    AgriSage.Application.Features.Exchanges.ExchangeOneTrip? oneTrip = null)
{
    // Uses delivery permissions rather than exposing the staff-administration API to sales staff.
    public async Task<IReadOnlyList<DeliveryStaffReference>> DriversAsync(CancellationToken token)
    {
        var actor = await access.OperatorAsync(token);
        return await db.StoreMembers.AsNoTracking().Where(m => m.StoreId == actor.StoreId
            && m.Status == StoreMemberStatus.Active && m.User.Role.Code == RoleCode.DeliveryStaff && m.User.Status == UserStatus.Active)
            .OrderBy(m => m.User.FullName).Select(m => new DeliveryStaffReference(m.UserId, m.User.FullName, m.User.PhoneNumber)).ToListAsync(token);
    }

    public async Task<DeliveryResponse> ScheduleAsync(Guid id, DeliveryScheduleRequest request, CancellationToken token)
    {
        var actor = await access.OperatorAsync(token);

        await using var tx = await db.BeginTransactionAsync(token);
        await locks.LockDeliveryAsync(id, token);
        var delivery = await access.Scope(actor).SingleOrDefaultAsync(d => d.Id == id, token) ?? throw new NotFoundException("Delivery", id);
        if (request.ScheduledAt != delivery.ScheduledAt && request.ScheduledAt < clock.UtcNow.AddMinutes(-5))
            throw new BusinessRuleException("The appointment cannot be in the past.");
        delivery.ChangeSchedule(request.ScheduledAt, Texts.Clean(request.Note));
        audit.Record("DELIVERY_SCHEDULE_UPDATED", "DELIVERY", id, actor.StoreId, newValues: new { request.ScheduledAt, request.Note });
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return await queries.GetAsync(id, token);
    }

    public async Task<PayOsPaymentResponse> CodPaymentAsync(Guid id, CancellationToken token)
    {
        var actor = await access.ActorAsync(token);
        var delivery = await access.Scope(actor).AsNoTracking().Include(d => d.Items).SingleOrDefaultAsync(d => d.Id == id, token)
            ?? throw new NotFoundException("Delivery", id);
        if (delivery.Status != DeliveryStatus.OutForDelivery) throw new BusinessRuleException("COD payment is for an active trip.");
        var info = await CodService.PaymentInfoAsync(db, delivery, token);
        if (info.SettlementType != "COD" || info.AmountToCollect <= 0) throw new BusinessRuleException("There is no COD to collect.");
        return await (payOs ?? throw new BusinessRuleException("COD payment is unavailable."))
            .CreateAsync(new("ORDER_PAYMENT", delivery.OrderId, info.AmountToCollect), token);
    }

    // Receives goods physically back, then closes the old note. No cancellation path silently increases on-hand stock.
    public async Task<DeliveryResponse> ReceiveRemainderAsync(Guid id, ReceiveDeliveryRemainderRequest request, CancellationToken token)
    {
        if (!request.ReceivedAll) throw new BusinessRuleException("Physical receipt must be confirmed.");
        var actor = await access.OperatorAsync(token);
        await using var tx = await db.BeginTransactionAsync(token);
        var orderId = await access.Scope(actor).AsNoTracking().Where(d => d.Id == id).Select(d => (Guid?)d.OrderId).SingleOrDefaultAsync(token)
            ?? throw new NotFoundException("Delivery", id);
        await locks.LockOrderAsync(orderId, token);
        await locks.LockDeliveryAsync(id, token);
        var delivery = await access.Scope(actor).Include(d => d.Items).ThenInclude(i => i.LotAllocations)
            .Include(d => d.Attempts).SingleAsync(d => d.Id == id, token);
        if (delivery.StockReturnedAt is not null) return await queries.GetAsync(id, token);
        if (delivery.IssueStockMovementId is not { } issueId || delivery.RemainingBaseQuantity <= 0)
            throw new BusinessRuleException("This delivery has no issued goods to receive.");
        delivery.ConfirmStockReturned(clock.UtcNow); // rejects an active attempt
        var source = await db.StockMovements.AsNoTracking().Include(m => m.Items).SingleAsync(m => m.Id == issueId, token);
        var allocations = delivery.Items.Where(i => !i.IsDeleted).SelectMany(i => i.LotAllocations
            .Where(a => !a.IsDeleted && a.UndeliveredQuantity > 0).Select(a => (Item: i, Allocation: a))).ToList();
        var ids = allocations.Select(a => a.Allocation.InventoryLotId).Distinct().ToList();
        await locks.LockLotBalancesAsync(ids, token);
        var lots = await db.InventoryLots.Include(l => l.Balance).Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, token);
        var order = await db.Orders.Include(o => o.Items).SingleAsync(o => o.Id == orderId, token);
        var refusedExchange = await db.SalesExchanges.SingleOrDefaultAsync(e => e.ReplacementOrderId == orderId
            && e.OneTrip && e.Status == AgriSage.Domain.Features.Exchanges.Entities.ExchangeStatus.Rejected, token);
        var reservation = await db.InventoryReservations.Include(r => r.Items).SingleOrDefaultAsync(r => r.OrderId == orderId
            && (r.Status == InventoryReservationStatus.Active || r.Status == InventoryReservationStatus.PartiallyConsumed), token);
        if (reservation is null)
        {
            reservation = new InventoryReservation(actor.StoreId, orderId, actor.UserId, clock.UtcNow);
            if (refusedExchange is null && order.Items.Any(i => !i.IsDeleted && i.RemainingBaseQuantity > 0)) db.InventoryReservations.Add(reservation);
        }
        var movement = new StockMovement(actor.StoreId, await DocumentNumbers.NextMovementNumberAsync(db,
            BusinessCalendar.Today(clock.UtcNow), token), StockMovementType.ReturnIn, clock.UtcNow, actor.UserId,
            orderId: orderId, deliveryId: id, reasonCode: "DELIVERY_RETURN", reason: request.Reason.Trim());
        foreach (var entry in allocations)
        {
            var a = entry.Allocation;
            var line = order.Items.Single(i => i.Id == entry.Item.OrderItemId);
            var lot = lots[a.InventoryLotId];
            var original = source.Items.Where(i => i.InventoryLotId == lot.Id).ToList();
            // The cost of several units rarely divides evenly; a unit cost keeps 6 decimals.
            var unitCost = CostRounding.RoundUnitCost(original.Sum(i => i.TotalCostSnapshot) / original.Sum(i => -i.QuantityDeltaBase));
            var oldReservation = a.InventoryReservationItemId is { } reserved
                ? await db.InventoryReservationItems.AsNoTracking().SingleAsync(i => i.Id == reserved, token) : null;
            var kind = oldReservation?.PackagingKind ?? InventoryPackagingKind.Base;
            var change = kind == InventoryPackagingKind.Whole
                ? lot.ReceiveWholePackages(a.UndeliveredQuantity, unitCost, line.ProductPackagingId, line.ConversionToBaseSnapshot)
                : kind == InventoryPackagingKind.Loose ? lot.ReceiveLooseStock(a.UndeliveredQuantity, unitCost)
                : lot.ReceiveStock(a.UndeliveredQuantity, unitCost);
            movement.AddItem(lot.Id, change);
            // Returned expired/blocked goods remain in stock, unavailable for sale. They are never reserved again. Nor are goods
            // the order no longer needs: a credit order received once has its remainder cancelled.
            if (refusedExchange is null && line.RemainingBaseQuantity > 0 && lot.IsEligibleForSale(BusinessCalendar.Today(clock.UtcNow)))
            {
                lot.Reserve(a.UndeliveredQuantity, BusinessCalendar.Today(clock.UtcNow), kind);
                reservation.ReserveMore(line.Id, lot.Id, a.UndeliveredQuantity, kind);
            }
        }
        movement.Post(actor.UserId, clock.UtcNow);
        db.StockMovements.Add(movement);
        delivery.Cancel(actor.UserId, clock.UtcNow, request.Reason.Trim());
        order.ResumePreparationAfterReturn();
        if (refusedExchange is not null)
            await (oneTrip ?? throw new BusinessRuleException("Exchange return settlement is unavailable."))
                .VoidReplacementAsync(refusedExchange, actor.UserId, clock.UtcNow, request.Reason.Trim(), false, token, deliveryCancelled: true);
        audit.Record("DELIVERY_STOCK_RETURNED", "DELIVERY", id, actor.StoreId,
            newValues: new { movement.Id, movement.MovementNumber }, reason: request.Reason.Trim());
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return await queries.GetAsync(id, token);
    }
}
