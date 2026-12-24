using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Orders;
using AgriSage.Domain.Common;
using AgriSage.Domain.Features.Deliveries.Entities;
using AgriSage.Domain.Features.Deliveries.Enums;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Orders;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Stores.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Deliveries;

// FLOW_2 §7 (task F2.5): delivery notes. Several notes per order = several trips. Lots come from the order's stock
// reservation (F1.4); a delivery note never reserves or issues stock on its own except when its lots are changed, where
// the reservation follows the lots. Locks: order first, then the delivery.
public sealed class DeliveryService(
    IAgriSageDbContext context,
    DeliveryAccess access,
    DeliveryQueries queries,
    IRowLockService locks,
    IDateTimeProvider clock,
    IDatabaseErrorClassifier databaseErrors,
    AuditTrail audit,
    AgriSage.Application.Features.Payments.IOrderPrepaymentLedger prepayments,
    FulfillmentPostingService posting,
    AgriSage.Application.Features.Permissions.IPermissionEvaluator? permissions = null) : IDeliveryService
{
    private static readonly OrderStatus[] DeliverableOrderStatuses =
        [OrderStatus.OutForDelivery, OrderStatus.Confirmed, OrderStatus.Preparing, OrderStatus.ReadyForFulfillment, OrderStatus.PartiallyFulfilled];

    private static readonly TimeSpan ScheduleClockTolerance = TimeSpan.FromMinutes(5);

    public async Task<DeliveryResponse> CreateAsync(CreateDeliveryRequest request, CancellationToken cancellationToken)
    {
        var actor = await access.OperatorAsync(cancellationToken);
        var now = clock.UtcNow;
        // An appointment is for later (FLOW_2 §7): a time already gone is a typing mistake. A few minutes of clock drift
        // between the browser and the server are tolerated.
        if (request.ScheduledAt is { } scheduledAt && scheduledAt < now - ScheduleClockTolerance)
        {
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["scheduledAt"] = ["The delivery appointment cannot be in the past."],
            });
        }

        await using var transaction = await context.BeginTransactionAsync(cancellationToken);
        await locks.LockStoreAsync(actor.StoreId, cancellationToken);
        var replay = request.OperationKey is { } key
            ? new AgriSage.Application.Features.Payments.FinancialWriteReplay<CreateDeliveryRequest>(context,
                actor.StoreId, actor.UserId, "CREATE_DELIVERY", key, request) : null;
        if (replay is not null && await replay.FindAsync(cancellationToken) is { } previous)
            return await queries.GetAsync(previous.ResultId, cancellationToken);
        await locks.LockOrderAsync(request.OrderId, cancellationToken);

        var order = await context.Orders.Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Id == request.OrderId && o.StoreId == actor.StoreId, cancellationToken)
            ?? throw new NotFoundException("Order", request.OrderId);
        if (order.FulfillmentType != FulfillmentType.Delivery)
        {
            throw new BusinessRuleException($"Order '{order.OrderNumber}' is a PICKUP order; it is handed over at the counter.");
        }

        if (!DeliverableOrderStatuses.Contains(order.Status))
        {
            throw new BusinessRuleException(
                $"Order '{order.OrderNumber}' is {EnumText.Format(order.Status)}; delivery notes are made for confirmed orders only.");
        }

        var reservation = await OpenReservationAsync(order, cancellationToken);
        var others = await context.Deliveries.AsNoTracking()
            .Include(d => d.Items).ThenInclude(i => i.LotAllocations)
            .Where(d => d.OrderId == order.Id && d.Status != DeliveryStatus.Cancelled)
            .ToListAsync(cancellationToken);
        var otherItems = others.SelectMany(d => d.Items).Where(i => !i.IsDeleted).ToList();
        // Reserved stock already promised to other delivery notes and not delivered yet.
        var heldElsewhere = others.Where(d => d.IssueStockMovementId == null).SelectMany(d => d.Items).Where(i => !i.IsDeleted).SelectMany(i => i.LotAllocations)
            .Where(a => !a.IsDeleted && a.InventoryReservationItemId != null && a.UndeliveredQuantity > 0)
            .GroupBy(a => a.InventoryReservationItemId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(a => a.UndeliveredQuantity));
        var lotIds = reservation.Items.Select(i => i.InventoryLotId).Distinct().ToList();
        var expiries = await context.InventoryLots.AsNoTracking().Where(l => lotIds.Contains(l.Id)
            && l.Status == InventoryLotStatus.Active && (l.ExpiryDate == null || l.ExpiryDate >= BusinessCalendar.Today(now)))
            .ToDictionaryAsync(l => l.Id, l => l.ExpiryDate, cancellationToken);

        var errors = new Dictionary<string, string[]>();
        var plans = new List<(OrderItem Item, long Quantity, List<(InventoryReservationItem Line, long Take)> Lots)>();
        for (var index = 0; index < request.Items.Count; index++)
        {
            var line = request.Items[index];
            var orderItem = order.Items.FirstOrDefault(i => i.Id == line.OrderItemId && !i.IsDeleted);
            if (orderItem is null)
            {
                errors[$"items[{index}]"] = ["The item is not on this order."];
                continue;
            }

            var planned = checked(line.PlannedQuantity * orderItem.ConversionToBaseSnapshot);
            var onOtherNotes = otherItems.Where(i => i.OrderItemId == orderItem.Id).Sum(i => i.RemainingBaseQuantity);
            var free = orderItem.RemainingBaseQuantity - onOtherNotes;
            if (planned > free)
            {
                errors[$"items[{index}]"] =
                    [$"{orderItem.ProductSkuSnapshot}: {planned} base units exceed the {Math.Max(free, 0)} not yet planned on another delivery."];
                continue;
            }

            // FEFO over the order's reservation lines of this item, minus what other notes already hold.
            var candidates = reservation.Items
                .Where(i => !i.IsDeleted && i.OrderItemId == orderItem.Id && i.RemainingQuantity > 0 && expiries.ContainsKey(i.InventoryLotId))
                .Select(i => (Line: i, Free: i.RemainingQuantity - heldElsewhere.GetValueOrDefault(i.Id)))
                .Where(c => c.Free > 0)
                .OrderBy(c => expiries.GetValueOrDefault(c.Line.InventoryLotId) ?? DateOnly.MaxValue)
                .ThenBy(c => c.Line.InventoryLotId)
                .ToList();
            // A write-off can leave less reserved than the outstanding order quantity. Staff selecting
            // replacement lots may reserve the missing quantity while creating the new delivery.
            if (candidates.Sum(c => c.Free) < planned && line.Lots is { Count: > 0 })
            {
                if (permissions is not null && !await permissions.HasAsync("DELIVERIES.UPDATE", cancellationToken))
                    throw new ForbiddenException("DELIVERIES.UPDATE is required.");
                if (line.Lots.Sum(l => l.BaseQuantity) != planned)
                    throw new BusinessRuleException("Selected lots must cover the planned quantity.");
                var selectedIds = line.Lots.Select(l => l.InventoryLotId).Distinct().ToList();
                await locks.LockLotBalancesAsync(selectedIds, cancellationToken);
                var selectedLots = await context.InventoryLots.Include(l => l.Balance)
                    .Where(l => selectedIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, cancellationToken);
                var modes = await AgriSage.Application.Features.Inventory.LotPackagingPolicy.LoadAsync(context,
                    [orderItem.StoreProductId], cancellationToken);
                var missing = planned - candidates.Sum(c => c.Free);
                foreach (var selected in line.Lots)
                {
                    if (!selectedLots.TryGetValue(selected.InventoryLotId, out var lot)
                        || lot.StoreProductId != orderItem.StoreProductId || !lot.IsEligibleForSale(BusinessCalendar.Today(now)))
                        throw new BusinessRuleException("Selected replacement lot is not sellable for this product.");
                    var extra = Math.Min(missing, Math.Max(0, selected.BaseQuantity
                        - candidates.Where(c => c.Line.InventoryLotId == lot.Id).Sum(c => c.Free)));
                    if (extra <= 0) continue;
                    var kind = AgriSage.Application.Features.Inventory.LotPackagingPolicy.Kind(lot, orderItem.ProductPackagingId,
                        orderItem.ConversionToBaseSnapshot, modes);
                    lot.Reserve(extra, BusinessCalendar.Today(now), kind);
                    var reserved = reservation.ReserveMore(orderItem.Id, lot.Id, extra, kind);
                    var existingIndex = candidates.FindIndex(c => c.Line.Id == reserved.Id);
                    if (existingIndex >= 0) candidates[existingIndex] = (reserved, candidates[existingIndex].Free + extra);
                    else candidates.Add((reserved, extra));
                    missing -= extra;
                    if (missing == 0) break;
                }
            }
            if (candidates.Sum(c => c.Free) < planned)
            {
                errors[$"items[{index}]"] =
                    [$"{orderItem.ProductSkuSnapshot}: only {candidates.Sum(c => c.Free)} reserved base units are free for a new delivery."];
                continue;
            }

            var take = new List<(InventoryReservationItem Line, long Take)>();
            var left = planned;
            foreach (var (reserved, available) in candidates)
            {
                if (left == 0)
                {
                    break;
                }

                var quantity = Math.Min(left, available);
                if (reserved.PackagingKind == InventoryPackagingKind.Whole)
                    quantity -= quantity % orderItem.ConversionToBaseSnapshot;
                if (quantity == 0) continue;
                take.Add((reserved, quantity));
                left -= quantity;
            }

            if (left > 0)
            {
                errors[$"items[{index}]"] = ["The reserved lots cannot cover whole packages without mixing loose goods."];
                continue;
            }
            plans.Add((orderItem, line.PlannedQuantity, take));
        }

        if (errors.Count > 0)
        {
            throw new BusinessRuleException($"{errors.Count} line(s) cannot be planned; nothing was saved.", errors);
        }

        // A credit order with a plan is received once, so its one note carries everything that is left.
        if (order.CreditPlan is not null && order.Items.Any(i => !i.IsDeleted
            && i.RemainingBaseQuantity != plans.Where(p => p.Item.Id == i.Id).Sum(p => p.Lots.Sum(l => l.Take))))
        {
            throw new BusinessRuleException(
                $"Đơn mua chịu {order.OrderNumber} chỉ giao một lần: phiếu giao phải có đủ toàn bộ hàng của đơn.");
        }

        var number = await DocumentNumbers.NextAsync(
            context.Deliveries.IgnoreQueryFilters().AsNoTracking().Where(d => d.StoreId == actor.StoreId).Select(d => d.DeliveryNumber),
            DocumentNumbers.Delivery, BusinessCalendar.Today(now), cancellationToken);
        var delivery = new Delivery(order, number, Address(request.DeliveryAddress, order), actor.UserId, request.ScheduledAt,
            Texts.Clean(request.Note));
        foreach (var (orderItem, quantity, lots) in plans)
        {
            var item = delivery.AddItem(orderItem, quantity);
            foreach (var (reserved, take) in lots)
            {
                delivery.AllocateLot(item.Id, reserved.InventoryLotId, take, reserved.Id);
            }
        }

        foreach (var requestedLine in request.Items.Where(i => i.Lots is { Count: > 0 }))
        {
            if (permissions is not null && !await permissions.HasAsync("DELIVERIES.UPDATE", cancellationToken))
                throw new ForbiddenException("DELIVERIES.UPDATE is required.");
            var item = delivery.Items.Single(i => i.OrderItemId == requestedLine.OrderItemId);
            await ChangeLotsCoreAsync(actor, delivery, order.Id, item.Id, new(requestedLine.Lots!), cancellationToken);
        }
        if (request.AssignedToUserId is { } driver)
        {
            if (permissions is not null && !await permissions.HasAsync("DELIVERIES.ASSIGN", cancellationToken))
                throw new ForbiddenException("DELIVERIES.ASSIGN is required.");
            delivery.Assign(await DriverMemberAsync(actor.StoreId, driver, cancellationToken));
            audit.Record("DELIVERY_ASSIGNED", "DELIVERY", delivery.Id, delivery.StoreId,
                newValues: new { assignedToMemberId = delivery.AssignedToMemberId, assignedToUserId = driver });
        }
        context.Deliveries.Add(delivery);
        replay?.Record(delivery.Id, now);
        audit.Record("DELIVERY_CREATED", "DELIVERY", delivery.Id, delivery.StoreId, null,
            new { delivery.DeliveryNumber, order.OrderNumber });
        await SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return await queries.GetAsync(delivery.Id, cancellationToken);
    }

    public async Task<PagedResult<DeliveryListItem>> ListAsync(DeliveryListRequest request, CancellationToken cancellationToken)
    {
        var actor = await access.ActorAsync(cancellationToken);
        var query = access.Scope(actor).AsNoTracking();

        if (EnumText.TryParse<DeliveryStatus>(request.Status, out var status))
        {
            query = query.Where(d => d.Status == status);
        }

        if (request.OrderId is { } orderId)
        {
            query = query.Where(d => d.OrderId == orderId);
        }

        if (request.AssignedToUserId is { } userId)
        {
            query = query.Where(d => d.AssignedToMember != null && d.AssignedToMember.UserId == userId);
        }

        if (request.FromDate is { } from)
        {
            var start = BusinessCalendar.StartOfDay(from);
            query = query.Where(d => (d.ScheduledAt ?? d.CreatedAt) >= start);
        }

        if (request.ToDate is { } to)
        {
            var end = BusinessCalendar.StartOfDay(to.AddDays(1));
            query = query.Where(d => (d.ScheduledAt ?? d.CreatedAt) < end);
        }

        if (Texts.Clean(request.Search) is { } search)
        {
            var term = search.ToLower();
            query = query.Where(d => d.DeliveryNumber.ToLower().Contains(term)
                || d.RecipientNameSnapshot.ToLower().Contains(term)
                || d.RecipientPhoneSnapshot.Contains(term)
                || context.Orders.Any(o => o.Id == d.OrderId && o.OrderNumber.ToLower().Contains(term)));
        }

        var total = await query.LongCountAsync(cancellationToken);
        var page = query.OrderByDescending(d => d.CreatedAt).ThenByDescending(d => d.DeliveryNumber)
            .Skip(request.Skip).Take(request.PageSize);

        return new PagedResult<DeliveryListItem>(await queries.ListItemsAsync(page, cancellationToken), request.Page, request.PageSize, total);
    }

    public async Task<DeliveryResponse> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var actor = await access.ActorAsync(cancellationToken);
        await access.EnsureVisibleAsync(actor, id, cancellationToken);

        return await queries.GetAsync(id, cancellationToken);
    }

    public async Task<IReadOnlyList<DeliveryListItem>> ListForOrderAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var actor = await access.OperatorAsync(cancellationToken);
        if (!await context.Orders.AsNoTracking().AnyAsync(o => o.Id == orderId && o.StoreId == actor.StoreId, cancellationToken))
        {
            throw new NotFoundException("Order", orderId);
        }

        return await queries.ListItemsAsync(
            context.Deliveries.Where(d => d.OrderId == orderId).OrderBy(d => d.CreatedAt).ThenBy(d => d.DeliveryNumber),
            cancellationToken);
    }

    // The client sends a staff user id; the server resolves the ACTIVE DELIVERY_STAFF store member (decision D2).
    public async Task<DeliveryResponse> AssignAsync(Guid id, AssignDeliveryRequest request, CancellationToken cancellationToken)
    {
        var actor = await access.OperatorAsync(cancellationToken);

        await using var transaction = await context.BeginTransactionAsync(cancellationToken);
        var delivery = await LockAndLoadAsync(actor, id, cancellationToken);
        var memberId = await context.StoreMembers.AsNoTracking()
                .Where(m => m.StoreId == actor.StoreId && m.UserId == request.AssignedToUserId && m.Status == StoreMemberStatus.Active
                    && m.User.Role.Code == RoleCode.DeliveryStaff && m.User.Status == UserStatus.Active)
                .Select(m => (Guid?)m.Id).FirstOrDefaultAsync(cancellationToken)
            ?? throw new BusinessRuleException("Assign the delivery to an active DELIVERY_STAFF member of the store.");

        var before = delivery.AssignedToMemberId;
        delivery.Assign(memberId);
        audit.Record("DELIVERY_ASSIGNED", "DELIVERY", delivery.Id, delivery.StoreId,
            new { assignedToMemberId = before }, new { assignedToMemberId = memberId, assignedToUserId = request.AssignedToUserId });
        await SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return await queries.GetAsync(id, cancellationToken);
    }

    // Replaces the undelivered allocations of one item before dispatch. The old allocations are released (kept as
    // history) and the order's reservation follows the lots in the same transaction: the new lots are reserved first,
    // then the old ones released, so the reservation never runs empty in between and a lot kept in the new set only
    // changes by the difference.
    public async Task<DeliveryResponse> ChangeLotsAsync(Guid id, Guid itemId, ChangeLotsRequest request, CancellationToken cancellationToken)
    {
        var actor = await access.OperatorAsync(cancellationToken);
        var now = clock.UtcNow;
        var today = BusinessCalendar.Today(now);

        await using var transaction = await context.BeginTransactionAsync(cancellationToken);
        var orderId = await access.Scope(actor).AsNoTracking().Where(d => d.Id == id).Select(d => (Guid?)d.OrderId)
                .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("Delivery", id);
        await locks.LockOrderAsync(orderId, cancellationToken);
        var delivery = await LockAndLoadAsync(actor, id, cancellationToken);

        await ChangeLotsCoreAsync(actor, delivery, orderId, itemId, request, cancellationToken);
        await SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return await queries.GetAsync(id, cancellationToken);
    }

    // Shared preparation step: create + selected physical lots + driver assignment remain one transaction.
    private async Task ChangeLotsCoreAsync(DeliveryAccess.Actor actor, Delivery delivery, Guid orderId,
        Guid itemId, ChangeLotsRequest request, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var today = BusinessCalendar.Today(now);
        var item = delivery.Items.FirstOrDefault(i => i.Id == itemId && !i.IsDeleted)
            ?? throw new NotFoundException("Delivery item", itemId);
        var requested = request.Lots.Sum(l => l.BaseQuantity);
        if (requested != item.RemainingBaseQuantity)
        {
            throw new BusinessRuleException(
                $"The lots must add up to the {item.RemainingBaseQuantity} base units of this item not yet delivered (got {requested}).");
        }

        var order = await context.Orders.AsNoTracking().Include(o => o.Items).FirstAsync(o => o.Id == orderId, cancellationToken);
        var orderItem = order.Items.First(i => i.Id == item.OrderItemId);
        var reservation = await OpenReservationAsync(order, cancellationToken);

        var oldAllocations = item.LotAllocations.Where(a => !a.IsDeleted && a.UndeliveredQuantity > 0).ToList();
        var oldByLot = oldAllocations.GroupBy(a => a.InventoryLotId).ToDictionary(g => g.Key, g => g.Sum(a => a.UndeliveredQuantity));
        var newByLot = request.Lots.ToDictionary(l => l.InventoryLotId, l => l.BaseQuantity);
        var lotIds = oldByLot.Keys.Concat(newByLot.Keys).Distinct().ToList();
        await locks.LockLotBalancesAsync(lotIds, cancellationToken);
        var lots = await context.InventoryLots.Include(l => l.Balance).Where(l => lotIds.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, cancellationToken);

        foreach (var lotId in newByLot.Keys)
        {
            var problem = !lots.TryGetValue(lotId, out var lot) ? "does not exist"
                : lot.StoreProductId != orderItem.StoreProductId ? "belongs to another product"
                : !lot.IsEligibleForSale(today) ? $"cannot be sold (status {EnumText.Format(lot.Status)}, expiry {lot.ExpiryDate:yyyy-MM-dd})"
                : null;
            if (problem is not null)
            {
                throw new BusinessRuleException($"Lot '{lot?.LotNumber ?? lotId.ToString()}' {problem}.");
            }
        }

        var reason = $"Lots changed on delivery {delivery.DeliveryNumber}.";
        var packagingModes = await AgriSage.Application.Features.Inventory.LotPackagingPolicy.LoadAsync(context,
            [orderItem.StoreProductId], cancellationToken);
        var newLines = new Dictionary<Guid, InventoryReservationItem>();
        foreach (var (lotId, quantity) in newByLot)
        {
            var kind = AgriSage.Application.Features.Inventory.LotPackagingPolicy.Kind(lots[lotId], orderItem.ProductPackagingId,
                orderItem.ConversionToBaseSnapshot, packagingModes);
            if (kind == InventoryPackagingKind.Whole && quantity % orderItem.ConversionToBaseSnapshot != 0)
                throw new BusinessRuleException("Mỗi lô xuất bao nguyên phải đủ số bao nguyên theo quy cách.");
            var extra = quantity - oldByLot.GetValueOrDefault(lotId);
            if (extra > 0)
            {
                lots[lotId].Reserve(extra, today, kind);
            }

            newLines[lotId] = reservation.ReserveMore(orderItem.Id, lotId, quantity, kind);
        }

        foreach (var allocation in oldAllocations)
        {
            var quantity = allocation.UndeliveredQuantity;
            var line = allocation.InventoryReservationItemId is { } lineId
                ? reservation.Items.First(i => i.Id == lineId)
                : reservation.Items.First(i => !i.IsDeleted && i.OrderItemId == orderItem.Id && i.InventoryLotId == allocation.InventoryLotId);
            delivery.ReleaseAllocation(allocation.Id);
            reservation.Release(line.Id, quantity, actor.UserId, now, reason);
        }

        foreach (var (lotId, quantity) in oldByLot)
        {
            var less = quantity - newByLot.GetValueOrDefault(lotId);
            if (less > 0)
            {
                var oldKind = reservation.Items.First(i => i.OrderItemId == orderItem.Id && i.InventoryLotId == lotId).PackagingKind;
                lots[lotId].ReleaseReservation(less, oldKind);
            }
        }

        foreach (var (lotId, quantity) in newByLot)
        {
            delivery.AllocateLot(item.Id, lotId, quantity, newLines[lotId].Id);
        }

        audit.Record("DELIVERY_LOTS_CHANGED", "DELIVERY", delivery.Id, delivery.StoreId,
            new { itemId, lots = oldByLot.Select(l => new { inventoryLotId = l.Key, baseQuantity = l.Value }) },
            new { itemId, lots = newByLot.Select(l => new { inventoryLotId = l.Key, baseQuantity = l.Value }) });
    }

    // Refused while an incident of the delivery is open, while an item is short of allocated lots (after a write-off), and
    // while a FULL_PAYMENT order is not fully paid (D1, FLOW_2 §7).
    public async Task<DeliveryResponse> DispatchAsync(Guid id, CancellationToken cancellationToken)
    {
        var actor = await access.OperatorAsync(cancellationToken);

        await using var transaction = await context.BeginTransactionAsync(cancellationToken);
        var orderId = await access.Scope(actor).AsNoTracking().Where(d => d.Id == id).Select(d => (Guid?)d.OrderId)
            .SingleOrDefaultAsync(cancellationToken) ?? throw new NotFoundException("Delivery", id);
        await locks.LockOrderAsync(orderId, cancellationToken);
        var delivery = await LockAndLoadAsync(actor, id, cancellationToken);
        if (await context.SalesExchanges.AnyAsync(e => e.ReplacementOrderId == orderId && e.OneTrip
            && e.Status == AgriSage.Domain.Features.Exchanges.Entities.ExchangeStatus.Rejected, cancellationToken))
            throw new BusinessRuleException("The exchange was refused; receive the driver's goods before closing the delivery.");
        if (delivery.Status == DeliveryStatus.OutForDelivery) return await queries.GetAsync(id, cancellationToken);
        if (await context.Orders.AnyAsync(o => o.Id == orderId && o.CreditPlan != null && o.Status == OrderStatus.PartiallyCancelled, cancellationToken))
            throw new BusinessRuleException("Đơn mua chịu chỉ nhận hàng một lần và đã nhận xong. Hãy nhận lại phần hàng còn trên xe.");
        // An open incident is a decision the store still owes (FLOW_2 §8): no trip leaves until it is resolved.
        var open = await context.DeliveryIncidents.AsNoTracking()
            .CountAsync(i => i.DeliveryId == id && i.Status == DeliveryIncidentStatus.Open, cancellationToken);
        if (open > 0)
        {
            throw new BusinessRuleException(
                $"Delivery '{delivery.DeliveryNumber}' has {open} open incident(s): resolve them before dispatching it again.");
        }

        // Damaged goods the store decided to take back never leave again on the same note.
        if (delivery.HasGoodsWithDriver && await context.DeliveryIncidents.AsNoTracking()
                .AnyAsync(i => i.DeliveryId == id && i.IncidentType == DeliveryIncidentType.Damaged
                    && i.ResolutionType == DeliveryIncidentResolutionType.ReturnToStore, cancellationToken))
        {
            throw new BusinessRuleException(
                "Damaged goods of this delivery go back to the store: receive the driver's goods, then deliver sound goods on a new delivery note.");
        }

        await EnsurePaidBeforeDispatchAsync(delivery, cancellationToken);

        var before = delivery.Status;
        var alreadyDispatched = delivery.DispatchedAt is not null;
        delivery.Dispatch(clock.UtcNow);
        // Old dispatched notes retain their historic completion posting. New notes issue only once.
        if (!alreadyDispatched && delivery.IssueStockMovementId is null)
        {
            var order = await context.Orders.Include(o => o.Items).SingleAsync(o => o.Id == orderId, cancellationToken);
            var result = await posting
                .PostAsync(order, delivery.Items.Where(i => !i.IsDeleted).SelectMany(i => i.LotAllocations
                    .Where(a => !a.IsDeleted && a.UndeliveredQuantity > 0)
                    .Select(a => new FulfillmentLine(i.OrderItemId, a.InventoryLotId, a.UndeliveredQuantity))).ToList(),
                    AgriSage.Application.Features.Debt.FulfillmentSource.Delivery, delivery.Id, null, actor.UserId,
                    clock.UtcNow, cancellationToken, issueOnly: true);
            delivery.LinkIssueStockMovement(result.Movement.Id);
            order.MarkOutForDelivery();
        }
        // Dispatch hands the goods to the driver; the driver starts the attempt in the app (FE_GUIDE_FLOW_2 D2), which
        // records the real departure time and starts the live location sharing.
        audit.Record("DELIVERY_DISPATCHED", "DELIVERY", delivery.Id, delivery.StoreId,
            new { status = EnumText.Format(before) }, new { status = EnumText.Format(delivery.Status) });
        await SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return await queries.GetAsync(id, cancellationToken);
    }

    // Only when no attempt is IN_PROGRESS. The undelivered remainder is released from the note; the order keeps its stock
    // reservation, so another delivery note (or cancel-remaining) can take it.
    public async Task<DeliveryResponse> CancelAsync(Guid id, CancelDeliveryRequest request, CancellationToken cancellationToken)
    {
        var actor = await access.OperatorAsync(cancellationToken);
        var reason = request.Reason.Trim();

        await using var transaction = await context.BeginTransactionAsync(cancellationToken);
        var delivery = await LockAndLoadAsync(actor, id, cancellationToken);
        var before = delivery.Status;
        delivery.Cancel(actor.UserId, clock.UtcNow, reason);
        audit.Record("DELIVERY_CANCELLED", "DELIVERY", delivery.Id, delivery.StoreId,
            new { status = EnumText.Format(before) }, new { status = EnumText.Format(delivery.Status) }, reason);
        await RecordFollowUpIfNeededAsync(delivery, reason, cancellationToken);
        await SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return await queries.GetAsync(id, cancellationToken);
    }

    // D1 (FLOW_2 §7, 2026-12-05): a FULL_PAYMENT order has no debt, so its goods leave only when the money is in. The
    // paid money still available on the order (payOS, cash or transfer recorded by the store, exchange credit) must cover
    // the value of everything not yet handed over, valued like the fulfillment posting does. Otherwise the handover would
    // fail later with an unpaid full-payment fulfillment.
    private async Task EnsurePaidBeforeDispatchAsync(Delivery delivery, CancellationToken cancellationToken)
    {
        var order = await context.Orders.AsNoTracking().Include(o => o.Items)
            .FirstAsync(o => o.Id == delivery.OrderId, cancellationToken);
        if (order.SettlementType != SettlementType.FullPayment)
        {
            return;
        }

        var toHandOver = order.Items.Where(i => !i.IsDeleted && i.RemainingBaseQuantity > 0)
            .Sum(i => CostRounding.RoundMoney(i.RemainingBaseQuantity * i.UnitPrice / i.ConversionToBaseSnapshot));
        var available = await prepayments.GetAvailableAsync(order.Id, cancellationToken);
        var missing = toHandOver - available;
        if (missing > 0)
        {
            throw new BusinessRuleException(
                $"Đơn {order.OrderNumber} chưa thanh toán đủ: còn thiếu {Money(missing)} (giá trị hàng chưa giao {Money(toHandOver)}, "
                + $"đã trả còn dùng được {Money(available)}). Hãy thu đủ tiền (payOS, tiền mặt hoặc chuyển khoản) trước khi xuất giao.");
        }
    }

    // D6 (FLOW_2 §7, 2026-12-05): after a delivery note is cancelled the order keeps its stock reservation and the money
    // already paid. When no other open note carries the rest, nobody would see it: the store owners and sales staff are
    // told (DELIVERY_FOLLOW_UP_REQUIRED, never the Farmer) to create a new note or cancel the rest of the order.
    private async Task RecordFollowUpIfNeededAsync(Delivery delivery, string reason, CancellationToken cancellationToken)
    {
        var order = await context.Orders.AsNoTracking().Include(o => o.Items)
            .FirstAsync(o => o.Id == delivery.OrderId, cancellationToken);
        if (!DeliverableOrderStatuses.Contains(order.Status) || !order.Items.Any(i => !i.IsDeleted && i.RemainingBaseQuantity > 0))
        {
            return;
        }

        var otherOpen = await context.Deliveries.AsNoTracking().AnyAsync(d => d.OrderId == order.Id && d.Id != delivery.Id
            && d.Status != DeliveryStatus.Delivered && d.Status != DeliveryStatus.Cancelled, cancellationToken);
        if (otherOpen)
        {
            return;
        }

        var paidAvailable = await prepayments.GetAvailableAsync(order.Id, cancellationToken);
        audit.Record("DELIVERY_FOLLOW_UP_REQUIRED", "DELIVERY", delivery.Id, delivery.StoreId, null,
            new { delivery.DeliveryNumber, order.OrderNumber, orderId = order.Id, paidAvailable }, reason);
    }

    private async Task<Guid> DriverMemberAsync(Guid storeId, Guid driver, CancellationToken token) =>
        await context.StoreMembers.AsNoTracking().Where(m => m.StoreId == storeId && m.UserId == driver
            && m.Status == StoreMemberStatus.Active && m.User.Role.Code == RoleCode.DeliveryStaff
            && m.User.Status == UserStatus.Active).Select(m => (Guid?)m.Id).SingleOrDefaultAsync(token)
        ?? throw new BusinessRuleException("Assign an active driver of this store.");

    private static string Money(decimal amount) => AgriSage.Application.Features.Notifications.BusinessNotificationPolicy.Money(amount);

    private async Task<Delivery> LockAndLoadAsync(DeliveryAccess.Actor actor, Guid id, CancellationToken cancellationToken)
    {
        await locks.LockDeliveryAsync(id, cancellationToken);

        return await access.Scope(actor)
                .Include(d => d.Items).ThenInclude(i => i.LotAllocations)
                .Include(d => d.Attempts).ThenInclude(a => a.Items)
                .FirstOrDefaultAsync(d => d.Id == id, cancellationToken)
            ?? throw new NotFoundException("Delivery", id);
    }

    private async Task<InventoryReservation> OpenReservationAsync(Order order, CancellationToken cancellationToken) =>
        await context.InventoryReservations.Include(r => r.Items)
            .FirstOrDefaultAsync(
                r => r.OrderId == order.Id
                    && (r.Status == InventoryReservationStatus.Active || r.Status == InventoryReservationStatus.PartiallyConsumed),
                cancellationToken)
        ?? throw new BusinessRuleException($"Order '{order.OrderNumber}' has no open stock reservation.");

    // The typed address (phone normalized), or a snapshot of the order's own address.
    private static DeliveryAddress Address(DeliveryAddressRequest? typed, Order order)
    {
        if (typed is null)
        {
            return new DeliveryAddress(
                order.RecipientNameSnapshot!, order.RecipientPhoneSnapshot!, order.DeliveryAddressLine!, order.DeliveryProvince!,
                order.DeliveryWard, order.DeliveryDistrict, order.DeliveryLatitude, order.DeliveryLongitude);
        }

        if (!ContactNormalizer.TryNormalizePhone(typed.RecipientPhone, out var phone))
        {
            throw new BusinessRuleException("The recipient phone must be a valid Vietnamese mobile number.");
        }

        return new DeliveryAddress(typed.RecipientName.Trim(), phone!, typed.AddressLine.Trim(), typed.Province.Trim(),
            Texts.Clean(typed.Ward), Texts.Clean(typed.District), typed.Latitude, typed.Longitude);
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (databaseErrors.IsUniqueViolation(exception))
        {
            // Two delivery notes raced for the same number; the unique index decided.
            throw new ConflictException("Another delivery was created at the same time; try again.");
        }
    }
}
