using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Inventory;
using AgriSage.Application.Features.Permissions;
using AgriSage.Domain.Features.Deliveries.Entities;
using AgriSage.Domain.Features.Deliveries.Enums;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Deliveries;

// FLOW_2 §8 (task F2.6): delivery incidents. Every resolution is recorded here. A resolution must fit the incident and the
// delivery (RETRY_DELIVERY needs goods left to deliver, CANCEL_REMAINDER a cancelled delivery, WRITE_OFF / REPLACE_GOODS a
// posted ADJUSTMENT_OUT of the affected lot that no other incident uses). Damaged goods are written off in one step with
// WriteOffAsync, which also frees them from the order's reservation; an open incident stops the next dispatch.
// A customer refusing goods before handover is an incident (CUSTOMER_REFUSED), not a sales return.
public sealed class DeliveryIncidentService(
    IAgriSageDbContext context,
    DeliveryAccess access,
    DeliveryProofUrls proofUrls,
    IRowLockService locks,
    IDateTimeProvider clock,
    AuditTrail audit,
    StockAdjustmentPosting posting,
    ICurrentUserService currentUser,
    IPermissionEvaluator? permissions = null) : IDeliveryIncidentService
{
    public async Task<DeliveryIncidentResponse> ReportAsync(Guid deliveryId, ReportIncidentRequest request, CancellationToken cancellationToken)
    {
        var actor = await access.ActorAsync(cancellationToken);
        var evidence = proofUrls.Accept(request.EvidenceImageUrl, "evidenceImageUrl");
        EnumText.TryParse<DeliveryIncidentType>(request.IncidentType, out var type);

        await using var transaction = await context.BeginTransactionAsync(cancellationToken);
        await locks.LockDeliveryAsync(deliveryId, cancellationToken);
        var delivery = await access.Scope(actor).AsNoTracking()
                .Include(d => d.Items).ThenInclude(i => i.LotAllocations)
                .Include(d => d.Attempts)
                .FirstOrDefaultAsync(d => d.Id == deliveryId, cancellationToken)
            ?? throw new NotFoundException("Delivery", deliveryId);

        if (request.DeliveryAttemptId is { } attemptId && delivery.Attempts.All(a => a.Id != attemptId || a.IsDeleted))
        {
            throw new BusinessRuleException("The attempt is not part of this delivery.");
        }

        if (request.AllocationId is { } allocationId)
        {
            var allocation = delivery.Items.Where(i => !i.IsDeleted).SelectMany(i => i.LotAllocations)
                    .FirstOrDefault(a => a.Id == allocationId && !a.IsDeleted)
                ?? throw new BusinessRuleException("The lot allocation is not part of this delivery.");
            // Goods already handed over are a sales return, not a delivery incident.
            if (request.AffectedBaseQuantity > allocation.UndeliveredQuantity)
            {
                throw new BusinessRuleException(
                    $"The affected quantity exceeds the {allocation.UndeliveredQuantity} base units of that lot not yet delivered.");
            }
        }

        var incident = new DeliveryIncident(delivery.Id, type, request.Description.Trim(), actor.UserId, clock.UtcNow,
            request.DeliveryAttemptId, request.AllocationId, request.AffectedBaseQuantity, evidence);
        context.DeliveryIncidents.Add(incident);
        audit.Record("DELIVERY_INCIDENT_REPORTED", "DELIVERY", delivery.Id, delivery.StoreId, null,
            new { incident.Id, incidentType = EnumText.Format(type), request.AffectedBaseQuantity });
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return ToResponse(incident);
    }

    public async Task<IReadOnlyList<DeliveryIncidentResponse>> ListAsync(Guid deliveryId, CancellationToken cancellationToken)
    {
        var actor = await access.ActorAsync(cancellationToken);
        await access.EnsureVisibleAsync(actor, deliveryId, cancellationToken);

        var incidents = await context.DeliveryIncidents.AsNoTracking()
            .Where(i => i.DeliveryId == deliveryId)
            .OrderBy(i => i.ReportedAt).ThenBy(i => i.Id)
            .ToListAsync(cancellationToken);

        return incidents.Select(ToResponse).ToList();
    }

    public async Task<DeliveryIncidentResponse> ResolveAsync(
        Guid deliveryId, Guid incidentId, ResolveIncidentRequest request, CancellationToken cancellationToken)
    {
        var actor = await access.OperatorAsync(cancellationToken);
        EnumText.TryParse<DeliveryIncidentResolutionType>(request.ResolutionType, out var resolution);

        await using var transaction = await context.BeginTransactionAsync(cancellationToken);
        await locks.LockDeliveryAsync(deliveryId, cancellationToken);
        var delivery = await access.Scope(actor).AsNoTracking()
                .Include(d => d.Items).ThenInclude(i => i.LotAllocations)
                .FirstOrDefaultAsync(d => d.Id == deliveryId, cancellationToken)
            ?? throw new NotFoundException("Delivery", deliveryId);
        var incident = await context.DeliveryIncidents
                .FirstOrDefaultAsync(i => i.Id == incidentId && i.DeliveryId == deliveryId, cancellationToken)
            ?? throw new NotFoundException("Delivery incident", incidentId);

        EnsureFitsDelivery(resolution, incident, delivery);
        if (request.RelatedStockMovementId is { } movementId)
        {
            await EnsureLinkableMovementAsync(movementId, resolution, incident, delivery, actor.StoreId, cancellationToken);
        }
        else if (resolution is DeliveryIncidentResolutionType.WriteOff or DeliveryIncidentResolutionType.ReplaceGoods)
        {
            throw new BusinessRuleException(
                $"{EnumText.Format(resolution)} needs the posted stock adjustment that took the damaged goods out (relatedStockMovementId), " +
                "or use POST /api/deliveries/{id}/incidents/{incidentId}/write-off.");
        }

        incident.Resolve(resolution, actor.UserId, clock.UtcNow, Texts.Clean(request.ResolutionNote), request.RelatedStockMovementId);
        audit.Record("DELIVERY_INCIDENT_RESOLVED", "DELIVERY", deliveryId, actor.StoreId, null,
            new { incident.Id, resolutionType = EnumText.Format(resolution), request.RelatedStockMovementId });
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return ToResponse(incident);
    }

    // One transaction (locks: order → delivery → lots): the damaged goods leave stock as a posted ADJUSTMENT_OUT (reason
    // DAMAGED) linked to the incident, which is resolved. What the delivery keeps:
    //  - ReplacementLotId: that lot is reserved and allocated for the damaged quantity → REPLACE_GOODS;
    //  - else, when the damaged lot itself has that much free, sellable stock, the delivery keeps its allocation and sound
    //    goods of the same lot go instead → REPLACE_GOODS;
    //  - else the quantity leaves the delivery and the order's reservation → WRITE_OFF; the delivery cannot be dispatched
    //    until the lots are changed or it is cancelled.
    public async Task<DeliveryIncidentResponse> WriteOffAsync(
        Guid deliveryId, Guid incidentId, WriteOffIncidentRequest request, CancellationToken cancellationToken)
    {
        var actor = await access.OperatorAsync(cancellationToken);
        await InventoryActors.RequireManagerAsync(currentUser, permissions, "STOCK_ADJUSTMENTS.CREATE", cancellationToken);
        var now = clock.UtcNow;
        var today = BusinessCalendar.Today(now);
        var note = Texts.Clean(request.Note);
        if (await context.Deliveries.AnyAsync(d => d.Id == deliveryId && d.IssueStockMovementId != null
            && d.StockReturnedAt == null, cancellationToken))
            throw new BusinessRuleException("Receive and inspect the driver's goods before writing them off from store stock.");

        await using var transaction = await context.BeginTransactionAsync(cancellationToken);
        var orderId = await access.Scope(actor).AsNoTracking().Where(d => d.Id == deliveryId).Select(d => (Guid?)d.OrderId)
                .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("Delivery", deliveryId);
        await locks.LockOrderAsync(orderId, cancellationToken);
        await locks.LockDeliveryAsync(deliveryId, cancellationToken);
        var delivery = await access.Scope(actor)
                .Include(d => d.Items).ThenInclude(i => i.LotAllocations)
                .FirstAsync(d => d.Id == deliveryId, cancellationToken);
        var incident = await context.DeliveryIncidents
                .FirstOrDefaultAsync(i => i.Id == incidentId && i.DeliveryId == deliveryId, cancellationToken)
            ?? throw new NotFoundException("Delivery incident", incidentId);
        if (incident.Status != DeliveryIncidentStatus.Open)
        {
            throw new BusinessRuleException("The incident is already resolved.");
        }

        if (incident.IncidentType is not (DeliveryIncidentType.Damaged or DeliveryIncidentType.Other))
        {
            throw new BusinessRuleException("Only goods of a DAMAGED (or OTHER) incident are written off.");
        }

        if (delivery.Status == DeliveryStatus.OutForDelivery)
        {
            throw new BusinessRuleException(
                "The goods are still on the road: finish the delivery attempt so the damaged goods come back before writing them off.");
        }

        var allocationId = Pick(incident.DeliveryItemLotAllocationId, request.AllocationId, "allocationId", "lot allocation");
        var quantity = Pick(incident.AffectedBaseQuantity, request.BaseQuantity, "baseQuantity", "damaged quantity");
        var item = delivery.Items.Where(i => !i.IsDeleted).FirstOrDefault(i => i.LotAllocations.Any(a => a.Id == allocationId && !a.IsDeleted))
            ?? throw new BusinessRuleException("The lot allocation is not part of this delivery.");
        var allocation = item.LotAllocations.Single(a => a.Id == allocationId);
        if (delivery.StockReturnedAt is not null
            && (incident.DeliveryItemLotAllocationId is null || incident.AffectedBaseQuantity is null))
            throw new BusinessRuleException("Returned goods inspection requires an incident with its lot allocation and affected quantity.");
        var availableForInspection = delivery.StockReturnedAt is not null
            ? allocation.ReleasedBaseQuantity - await context.DeliveryIncidents
                .Where(i => i.DeliveryId == deliveryId && i.DeliveryItemLotAllocationId == allocationId
                    && i.Status == DeliveryIncidentStatus.Resolved && i.RelatedStockMovementId != null)
                .SumAsync(i => i.AffectedBaseQuantity ?? 0, cancellationToken)
            : allocation.UndeliveredQuantity;
        if (quantity > availableForInspection)
        {
            throw new BusinessRuleException(
                $"Only {allocation.UndeliveredQuantity} base units of that lot are still on this delivery; {quantity} cannot be written off.");
        }

        var damagedLotId = allocation.InventoryLotId;
        var replacementLotId = request.ReplacementLotId;
        if (replacementLotId == damagedLotId)
        {
            throw new BusinessRuleException("The replacement lot must differ from the damaged lot; leave it empty to replace from the same lot.");
        }

        var lotIds = replacementLotId is { } replacement ? new List<Guid> { damagedLotId, replacement } : [damagedLotId];
        await locks.LockLotBalancesAsync(lotIds, cancellationToken);
        var lots = await context.InventoryLots.Include(l => l.Balance)
            .Where(l => lotIds.Contains(l.Id) && l.StoreProduct.StoreId == actor.StoreId)
            .ToDictionaryAsync(l => l.Id, cancellationToken);
        var damagedLot = lots[damagedLotId];
        // The goods left as whole packages or as loose units; every reservation and stock change below follows that kind.
        var kind = await PackagingKindAsync(allocation, item.OrderItemId, cancellationToken);

        var reason = $"Hàng hỏng trên phiếu giao {delivery.DeliveryNumber}";
        DeliveryIncidentResolutionType resolution;
        if (delivery.StockReturnedAt is not null)
        {
            // The old delivery is closed. Adjust its physically returned goods and the order reservation;
            // a later delivery note will allocate sound goods from that reservation. An order that needs nothing more (its
            // remainder was cancelled) holds no reservation: the goods only leave stock.
            var needed = (await context.Orders.AsNoTracking().Include(o => o.Items).SingleAsync(o => o.Id == orderId, cancellationToken))
                .Items.Any(i => i.Id == item.OrderItemId && i.RemainingBaseQuantity > 0);
            var reservation = needed ? await OpenReservationAsync(orderId, cancellationToken) : null;
            var line = reservation is null ? null : ReservationLine(reservation, allocation, item.OrderItemId);
            if (reservation is null || line is null)
                resolution = DeliveryIncidentResolutionType.WriteOff;
            else if (replacementLotId is { } returnedReplacement)
            {
                if (!lots.TryGetValue(returnedReplacement, out var replacementLot)
                    || replacementLot.StoreProductId != damagedLot.StoreProductId || !replacementLot.IsEligibleForSale(today))
                    throw new BusinessRuleException("The replacement lot is not sellable for this product.");
                replacementLot.Reserve(quantity, today, kind);
                reservation.ReserveMore(item.OrderItemId, returnedReplacement, quantity, kind);
                reservation.Release(line.Id, quantity, actor.UserId, now, reason);
                ReleaseDamaged(damagedLot, quantity, kind);
                resolution = DeliveryIncidentResolutionType.ReplaceGoods;
            }
            else if (damagedLot.IsEligibleForSale(today) && damagedLot.CanIssueUnreserved(quantity, kind))
                resolution = DeliveryIncidentResolutionType.ReplaceGoods;
            else
            {
                reservation.Release(line.Id, quantity, actor.UserId, now, reason);
                ReleaseDamaged(damagedLot, quantity, kind);
                resolution = DeliveryIncidentResolutionType.WriteOff;
            }
        }
        else if (replacementLotId is { } replacementId)
        {
            if (!lots.TryGetValue(replacementId, out var replacementLot))
            {
                throw new NotFoundException("Inventory lot", replacementId);
            }

            if (replacementLot.StoreProductId != damagedLot.StoreProductId || !replacementLot.IsEligibleForSale(today))
            {
                throw new BusinessRuleException(
                    $"Lot '{replacementLot.LotNumber}' cannot replace the goods (another product, or status {EnumText.Format(replacementLot.Status)}, expiry {replacementLot.ExpiryDate:yyyy-MM-dd}).");
            }

            var reservation = await OpenReservationAsync(orderId, cancellationToken);
            var line = ReservationLine(reservation, allocation, item.OrderItemId);
            replacementLot.Reserve(quantity, today, kind);
            var newLine = reservation.ReserveMore(item.OrderItemId, replacementId, quantity, kind);
            delivery.WriteOffAllocation(allocationId, quantity);
            delivery.AllocateLot(item.Id, replacementId, quantity, newLine.Id);
            reservation.Release(line.Id, quantity, actor.UserId, now, reason);
            ReleaseDamaged(damagedLot, quantity, kind);
            resolution = DeliveryIncidentResolutionType.ReplaceGoods;
        }
        else if (damagedLot.IsEligibleForSale(today) && damagedLot.CanIssueUnreserved(quantity, kind))
        {
            // Sound goods of the same lot go instead: the delivery and the reservation stay as they are.
            resolution = DeliveryIncidentResolutionType.ReplaceGoods;
        }
        else
        {
            var reservation = await OpenReservationAsync(orderId, cancellationToken);
            if (reservation.RemainingQuantity <= quantity)
            {
                throw new BusinessRuleException(
                    "The order would keep no reserved goods: choose a replacement lot, or cancel the delivery and the rest of the order first.");
            }

            var line = ReservationLine(reservation, allocation, item.OrderItemId);
            delivery.WriteOffAllocation(allocationId, quantity);
            reservation.Release(line.Id, quantity, actor.UserId, now, reason);
            ReleaseDamaged(damagedLot, quantity, kind);
            resolution = DeliveryIncidentResolutionType.WriteOff;
        }

        var before = new { damagedLot.Id, damagedLot.Balance.QuantityOnHand, damagedLot.Balance.TotalCostValue };
        var movement = (await posting.PostAsync(actor.StoreId, actor.UserId,
            [new StockAdjustmentPosting.Line(damagedLot, -quantity, null, note, kind)], "DAMAGED", reason, null, cancellationToken)).Single();
        incident.Resolve(resolution, actor.UserId, now, note ?? reason, movement.Id);

        audit.Record("INVENTORY_ADJUSTED", "STOCK_MOVEMENT", movement.Id, actor.StoreId, new { lots = new[] { before } },
            new
            {
                movement.MovementNumber, reasonCode = "DAMAGED", deliveryId, incidentId,
                lots = new[] { new { damagedLot.Id, damagedLot.Balance.QuantityOnHand, damagedLot.Balance.TotalCostValue } },
            }, reason);
        audit.Record("DELIVERY_INCIDENT_RESOLVED", "DELIVERY", deliveryId, actor.StoreId, null,
            new
            {
                incident.Id, resolutionType = EnumText.Format(resolution), relatedStockMovementId = movement.Id, writtenOff = quantity,
                replacementLotId,
            });
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return ToResponse(incident);
    }

    // The value on the incident wins; the request only fills it in, and may not contradict it.
    private static T Pick<T>(T? onIncident, T? requested, string field, string label) where T : struct
    {
        if (onIncident is { } value)
        {
            if (requested is { } other && !EqualityComparer<T>.Default.Equals(value, other))
            {
                throw new BusinessRuleException($"The {label} differs from the one on the incident.",
                    new Dictionary<string, string[]> { [field] = [$"Leave it empty or use the incident's {label}."] });
            }

            return value;
        }

        return requested ?? throw new BusinessRuleException($"The incident names no {label}: give it.",
            new Dictionary<string, string[]> { [field] = [$"The {label} is required."] });
    }

    private static void EnsureFitsDelivery(DeliveryIncidentResolutionType resolution, DeliveryIncident incident, Delivery delivery)
    {
        var problem = resolution switch
        {
            DeliveryIncidentResolutionType.RetryDelivery when delivery.Status is DeliveryStatus.Delivered or DeliveryStatus.Cancelled
                    || delivery.RemainingBaseQuantity == 0 =>
                "The delivery has nothing left to deliver again; cancel the remainder instead.",
            DeliveryIncidentResolutionType.CancelRemainder when delivery.CancelledAt is null =>
                "Cancel the delivery (POST /api/deliveries/{id}/cancel) first, then resolve the incident as CANCEL_REMAINDER.",
            DeliveryIncidentResolutionType.ReturnToStore when delivery.Status == DeliveryStatus.OutForDelivery =>
                "The goods are still on the road: finish the delivery attempt first.",
            // Resolved now, the damaged goods would come back as sellable stock with no incident left to write them off.
            DeliveryIncidentResolutionType.ReturnToStore when incident.IncidentType == DeliveryIncidentType.Damaged
                    && delivery.HasGoodsWithDriver =>
                "Receive the driver's goods at the store first, then write off the damaged goods or resolve the incident.",
            _ => null,
        };
        if (problem is not null)
        {
            throw new BusinessRuleException(problem);
        }
    }

    // WRITE_OFF / REPLACE_GOODS: a posted ADJUSTMENT_OUT of this store that takes out at least the affected quantity of the
    // incident's lot; OTHER: any posted adjustment. Never one already linked to another incident.
    private async Task EnsureLinkableMovementAsync(Guid movementId, DeliveryIncidentResolutionType resolution, DeliveryIncident incident,
        Delivery delivery, Guid storeId, CancellationToken cancellationToken)
    {
        if (resolution is not (DeliveryIncidentResolutionType.WriteOff or DeliveryIncidentResolutionType.ReplaceGoods
            or DeliveryIncidentResolutionType.Other))
        {
            throw new BusinessRuleException($"{EnumText.Format(resolution)} moves no stock: leave relatedStockMovementId empty.");
        }

        var movement = await context.StockMovements.AsNoTracking().Include(m => m.Items)
            .FirstOrDefaultAsync(m => m.Id == movementId && m.StoreId == storeId
                && (m.MovementType == StockMovementType.AdjustmentIn || m.MovementType == StockMovementType.AdjustmentOut)
                && m.Status == StockMovementStatus.Posted, cancellationToken);
        if (movement is null)
        {
            throw new BusinessRuleException(
                "relatedStockMovementId must be a posted stock adjustment of this store (POST /api/inventory/adjustments).");
        }

        if (await context.DeliveryIncidents.AsNoTracking()
                .AnyAsync(i => i.RelatedStockMovementId == movementId && i.Id != incident.Id, cancellationToken))
        {
            throw new BusinessRuleException("That stock adjustment is already linked to another delivery incident.");
        }

        if (resolution == DeliveryIncidentResolutionType.Other)
        {
            return;
        }

        if (movement.MovementType != StockMovementType.AdjustmentOut)
        {
            throw new BusinessRuleException("Damaged goods leave stock: link a stock adjustment that decreases it.");
        }

        if (incident.DeliveryItemLotAllocationId is { } allocationId
            && delivery.Items.SelectMany(i => i.LotAllocations).FirstOrDefault(a => a.Id == allocationId)?.InventoryLotId is { } lotId)
        {
            var taken = -movement.Items.Where(i => i.InventoryLotId == lotId).Sum(i => i.QuantityDeltaBase);
            if (taken < (incident.AffectedBaseQuantity ?? 1))
            {
                throw new BusinessRuleException(
                    $"The adjustment takes {taken} base units out of the incident's lot; {incident.AffectedBaseQuantity ?? 1} were damaged.");
            }
        }
    }

    private async Task<InventoryReservation> OpenReservationAsync(Guid orderId, CancellationToken cancellationToken) =>
        await context.InventoryReservations.Include(r => r.Items)
            .FirstOrDefaultAsync(r => r.OrderId == orderId
                && (r.Status == InventoryReservationStatus.Active || r.Status == InventoryReservationStatus.PartiallyConsumed),
                cancellationToken)
        ?? throw new BusinessRuleException("The order has no open stock reservation.");

    private async Task<InventoryPackagingKind> PackagingKindAsync(DeliveryItemLotAllocation allocation, Guid orderItemId,
        CancellationToken cancellationToken)
    {
        var lines = context.InventoryReservationItems.AsNoTracking();
        return await (allocation.InventoryReservationItemId is { } lineId
                ? lines.Where(i => i.Id == lineId)
                : lines.Where(i => i.OrderItemId == orderItemId && i.InventoryLotId == allocation.InventoryLotId))
            .OrderByDescending(i => i.CreatedAt).Select(i => i.PackagingKind).FirstOrDefaultAsync(cancellationToken);
    }

    private static void ReleaseDamaged(InventoryLot lot, long quantity, InventoryPackagingKind kind)
    {
        // The rest of a broken package cannot stay reserved as a whole one.
        if (kind == InventoryPackagingKind.Whole && lot.Balance.StockPackagingConversion is { } conversion && quantity % conversion != 0)
            throw new BusinessRuleException(
                $"The goods are reserved as whole packages of {conversion}; write off whole packages, or replace from the same lot.");
        lot.ReleaseReservation(quantity, kind);
    }

    private static InventoryReservationItem ReservationLine(InventoryReservation reservation, DeliveryItemLotAllocation allocation, Guid orderItemId) =>
        (allocation.InventoryReservationItemId is { } lineId
            ? reservation.Items.FirstOrDefault(i => i.Id == lineId && !i.IsDeleted && i.RemainingQuantity > 0)
            : null)
        ?? reservation.Items.FirstOrDefault(i => !i.IsDeleted && i.OrderItemId == orderItemId && i.InventoryLotId == allocation.InventoryLotId
            && i.RemainingQuantity > 0)
        ?? throw new BusinessRuleException("The damaged goods are no longer reserved for the order.");

    private static DeliveryIncidentResponse ToResponse(DeliveryIncident i) => new(
        i.Id, i.DeliveryId, i.DeliveryAttemptId, i.DeliveryItemLotAllocationId, EnumText.Format(i.IncidentType),
        i.AffectedBaseQuantity, i.Description, EnumText.Format(i.Status),
        i.ResolutionType is { } resolution ? EnumText.Format(resolution) : null, i.ResolutionNote, i.EvidenceImageUrl,
        i.RelatedStockMovementId, i.ReportedBy, i.ReportedAt, i.ResolvedBy, i.ResolvedAt);
}
