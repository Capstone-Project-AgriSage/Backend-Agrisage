using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Debt;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Returns.Entities;
using AgriSage.Domain.Features.Returns.Enums;
using AgriSage.Domain.Features.Stores.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Returns;

// All mutations serialize on the original order, then the return. The order is read but never rewritten.
public sealed class SalesReturnService(IAgriSageDbContext context, IRowLockService locks, ICurrentUserService currentUser,
    IDateTimeProvider clock, AuditTrail audit, SalesReturnQueries queries, ReturnSources sources,
    IDebtReturnPosting debtPosting, AgriSage.Application.Features.Permissions.IPermissionEvaluator? permissions = null) : ISalesReturnService
{
    // Cancel reasons the store's screens show (Vietnamese, as the users read them).
    internal const string DropOffReason = "Khách tự mang hàng đến cửa hàng.";
    internal const string ReassignReason = "Đổi nhân viên đi lấy hàng.";
    // An appointment is for later; a few minutes of clock drift between browser and server are tolerated (as deliveries).
    private static readonly TimeSpan ScheduleClockTolerance = TimeSpan.FromMinutes(5);

    public Task<ReturnableResponse> ReturnableAsync(Guid orderId, CancellationToken token) => queries.ReturnableAsync(orderId, null, token);
    public Task<PagedResult<SalesReturnListItem>> ListAsync(SalesReturnListRequest request, CancellationToken token) => queries.ListAsync(request, null, token);
    public Task<SalesReturnResponse> GetAsync(Guid id, CancellationToken token) => queries.GetAsync(id, null, token);
    public Task<SalesReturnResponse> CreateAsync(CreateReturnRequest request, CancellationToken token) => CreateForAsync(request, null, token);

    internal async Task<SalesReturnResponse> CreateForAsync(CreateReturnRequest request, Guid? farmerId, CancellationToken token)
    {
        var actor = await ActorAsync(farmerId, false, null, token);
        var storeId = await ActiveStore.GetIdAsync(context, token);
        await using var transaction = await context.BeginTransactionAsync(token);
        await locks.LockOrderAsync(request.OrderId, token);
        var order = await queries.OrderAsync(request.OrderId, storeId, farmerId, false, token);
        var salesReturn = await CreateCoreAsync(order, request, actor, token);
        // A Farmer's request is collected by the store (FLOW_4 §6a); one who brings goods is served at the counter.
        if (farmerId is { } farmer) salesReturn.RequestStorePickup(await FarmerAddressAsync(farmer, request.PickupAddressId, token));
        context.SalesReturns.Add(salesReturn);
        audit.Record("RETURN_REQUESTED", "SALES_RETURN", salesReturn.Id, storeId);
        await context.SaveChangesAsync(token);
        var response = await queries.GetAsync(salesReturn.Id, farmerId, token);
        await transaction.CommitAsync(token);
        return response;
    }

    internal async Task<SalesReturn> CreateCoreAsync(Order order, CreateReturnRequest request, Guid actor, CancellationToken token)
    {
        var storeId = order.StoreId;
        var salesReturn = new SalesReturn(order,
            await DocumentNumbers.NextAsync(context.SalesReturns.IgnoreQueryFilters().AsNoTracking().Where(r => r.StoreId == storeId)
                .Select(r => r.ReturnNumber), DocumentNumbers.SalesReturn, BusinessCalendar.Today(clock.UtcNow), token),
            actor, clock.UtcNow, Texts.Clean(request.ReasonSummary), Texts.Clean(request.Note));
        await AddLinesAsync(salesReturn, order, request.Items, token);
        return salesReturn;
    }

    public Task<SalesReturnResponse> AddItemAsync(Guid id, ReturnItemRequest request, CancellationToken token) =>
        MutateAsync(id, null, false, async (r, order, _) => await AddLinesAsync(r, order, [request], token), token);

    public Task<SalesReturnResponse> RemoveItemAsync(Guid id, Guid itemId, CancellationToken token) =>
        MutateAsync(id, null, false, (r, _, actor) =>
        {
            RequireItem(r, itemId);
            r.RemoveItem(itemId, actor, clock.UtcNow);
            return Task.CompletedTask;
        }, token);

    public Task<SalesReturnResponse> ApproveAsync(Guid id, CancellationToken token) => MutateAsync(id, null, true, (r, _, actor) =>
    {
        r.Approve(actor, clock.UtcNow);
        audit.Record("RETURN_APPROVED", "SALES_RETURN", r.Id, r.StoreId);
        return Task.CompletedTask;
    }, token);
    public Task<SalesReturnResponse> RejectAsync(Guid id, ReturnReasonRequest request, CancellationToken token) =>
        MutateAsync(id, null, true, (r, _, _) =>
        {
            r.Reject();
            audit.Record("RETURN_REJECTED", "SALES_RETURN", r.Id, r.StoreId, reason: request.Reason.Trim());
            return Task.CompletedTask;
        }, token);

    public Task<SalesReturnResponse> CancelAsync(Guid id, ReturnReasonRequest request, CancellationToken token) => CancelForAsync(id, request, null, token);
    internal Task<SalesReturnResponse> CancelForAsync(Guid id, ReturnReasonRequest request, Guid? farmerId, CancellationToken token) =>
        MutateAsync(id, farmerId, false, (r, _, actor) =>
        {
            if (farmerId is not null && r.Status != SalesReturnStatus.Requested)
                throw new BusinessRuleException("A customer can cancel only a REQUESTED return.");
            var open = r.OpenPickup;
            r.Cancel(actor, clock.UtcNow, request.Reason.Trim());
            audit.Record("RETURN_CANCELLED", "SALES_RETURN", r.Id, r.StoreId, reason: request.Reason.Trim());
            if (open is { Status: ReturnPickupStatus.Cancelled }) RecordPickupCancelled(r, open);
            return Task.CompletedTask;
        }, token);
    public Task<SalesReturnResponse> ReceiveAsync(Guid id, CancellationToken token) => MutateAsync(id, null, false, (r, _, actor) =>
    {
        r.MarkReceived(actor, clock.UtcNow);
        return Task.CompletedTask;
    }, token);
    public Task<SalesReturnResponse> InspectAsync(Guid id, Guid itemId, ReturnInspectionRequest request, CancellationToken token) =>
        MutateAsync(id, null, false, (r, _, _) =>
        {
            RequireItem(r, itemId);
            EnumText.TryParse<ReturnConditionStatus>(request.ConditionStatus, out var condition);
            r.InspectItem(itemId, condition, Texts.Clean(request.InspectionNote));
            return Task.CompletedTask;
        }, token);

    public Task<SalesReturnResponse> CompleteInspectionAsync(Guid id, CancellationToken token) =>
        MutateAsync(id, null, true, (r, order, actor) => CompleteInspectionCoreAsync(r, order, actor, token), token);

    internal async Task CompleteInspectionCoreAsync(SalesReturn r, Order order, Guid actor, CancellationToken token)
    {
        if (r.Status != SalesReturnStatus.Received)
            throw new BusinessRuleException("Only a RECEIVED return can complete inspection.");
        var items = r.Items.Where(i => !i.IsDeleted).OrderBy(i => i.Id).ToList();
        var uninspected = items.Where(i => !i.IsInspected).ToDictionary(i => i.Id.ToString(), _ => new[] { "Inspect this return line first." });
        if (uninspected.Count > 0) throw new BusinessRuleException("Every return line must be inspected.", uninspected);
        var restock = items.Where(i => i.InventoryDisposition == InventoryDisposition.Restock).ToList();
        if (restock.Any(i => i.OriginalCogsUnitCost is null)) throw new BusinessRuleException("The original cost is required to restock returned goods.");
        if (r.FarmerProfileId is { } farmer) await locks.LockFarmerProfileAsync(farmer, token);
        var lotIds = restock.Select(i => i.InventoryLotId).Distinct().ToArray();
        await locks.LockLotBalancesAsync(lotIds, token);
        var lots = await context.InventoryLots.Include(l => l.Balance).Where(l => lotIds.Contains(l.Id) && l.StoreProduct.StoreId == r.StoreId)
            .ToDictionaryAsync(l => l.Id, token);
        if (lots.Count != lotIds.Length) throw new BusinessRuleException("An original lot is no longer available for restocking.");
        StockMovement? movement = null;
        if (restock.Count > 0)
        {
            movement = new StockMovement(r.StoreId,
                await DocumentNumbers.NextMovementNumberAsync(context, r.StoreId, BusinessCalendar.Today(clock.UtcNow), token),
                StockMovementType.ReturnIn, clock.UtcNow, actor, orderId: r.OrderId, salesReturnId: r.Id,
                reasonCode: "SALES_RETURN", reason: r.ReasonSummary);
            foreach (var item in restock.OrderBy(i => i.InventoryLotId).ThenBy(i => i.Id))
                movement.AddItem(item.InventoryLotId, lots[item.InventoryLotId].ReceiveStock(item.ReturnedBaseQuantity, item.OriginalCogsUnitCost!.Value));
            movement.Post(actor, clock.UtcNow);
            context.StockMovements.Add(movement);
        }
        var originalSources = await sources.LoadAsync(order, token, r.Id);
        // DebtReturnPosting is idempotent per return, so post the total once (also for multi-line exchanges).
        var sourceIds = items.Select(item => originalSources.SingleOrDefault(s => Matches(s, item.OrderItemId,
            item.DeliveryItemLotAllocationId, item.OriginalStockMovementItemId))?.MovementId).Distinct().ToList();
        var before = context.DebtTransactions.Local.Select(t => t.Id).ToHashSet();
        var debt = await debtPosting.ApplyReturnAsync(r.OrderId, r.Id, r.TotalReturnAmount, actor,
            sourceIds.Count == 1 ? sourceIds[0] : null, token);
        if (debt < 0 || debt > r.TotalReturnAmount) throw new BusinessRuleException("The debt posting returned an invalid adjustment amount.");
        var added = context.DebtTransactions.Local.FirstOrDefault(t => !before.Contains(t.Id) && t.SalesReturnId == r.Id);
        var links = debt > 0 && added is not null
            ? items.Select(item => (ItemId: item.Id, TransactionId: added.Id)).ToList()
            : new List<(Guid ItemId, Guid TransactionId)>();
        r.CompleteInspection(actor, clock.UtcNow, debt);
        if (movement is not null)
            foreach (var item in restock) r.LinkReturnStockMovement(item.Id, movement.Id);
        foreach (var link in links) r.LinkDebtAdjustmentTransaction(link.ItemId, link.TransactionId);
        r.FinishInspectionResolution(clock.UtcNow);
        audit.Record("RETURN_INSPECTION_COMPLETED", "SALES_RETURN", r.Id, r.StoreId,
            newValues: new { r.TotalReturnAmount, r.TotalDebtAdjustment, r.TotalRefundAmount, returnStockMovementId = movement?.Id });
    }

    public Task<SalesReturnResponse> ChangeReceiveMethodAsync(Guid id, ReceiveMethodRequest request, CancellationToken token) =>
        MutateAsync(id, null, false, (r, _, actor) =>
        {
            EnumText.TryParse<ReturnReceiveMethod>(request.ReceiveMethod, out var method);
            var before = r.ReceiveMethod;
            var cancelled = r.ChangeReceiveMethod(method, actor, clock.UtcNow, DropOffReason);
            audit.Record("RETURN_RECEIVE_METHOD_CHANGED", "SALES_RETURN", r.Id, r.StoreId,
                new { receiveMethod = EnumText.Format(before) }, new { receiveMethod = EnumText.Format(method) });
            if (cancelled is not null) RecordPickupCancelled(r, cancelled);
            return Task.CompletedTask;
        }, token);

    public Task<SalesReturnResponse> AssignPickupAsync(Guid id, AssignReturnPickupRequest request, CancellationToken token)
    {
        EnsureAppointment(request.ScheduledAt);
        return MutateAsync(id, null, false, async (r, _, actor) =>
        {
            var member = await DriverMemberAsync(r.StoreId, request.AssignedToUserId, token);
            var pickup = r.AssignPickup(member, Contact(request), request.ScheduledAt, request.Note, actor);
            RecordPickupAssigned(r, pickup);
        }, token);
    }

    public Task<SalesReturnResponse> ChangePickupAsync(Guid id, AssignReturnPickupRequest request, CancellationToken token)
    {
        EnsureAppointment(request.ScheduledAt);
        return MutateAsync(id, null, false, async (r, _, actor) =>
        {
            var member = await DriverMemberAsync(r.StoreId, request.AssignedToUserId, token);
            var (current, cancelled) = r.ChangePickup(member, Contact(request), request.ScheduledAt, request.Note, actor,
                clock.UtcNow, ReassignReason);
            if (cancelled is not null) RecordPickupCancelled(r, cancelled);
            RecordPickupAssigned(r, current);
        }, token);
    }

    public Task<SalesReturnResponse> CancelPickupAsync(Guid id, ReturnReasonRequest request, CancellationToken token) =>
        MutateAsync(id, null, false, (r, _, actor) =>
        {
            RecordPickupCancelled(r, r.CancelPickup(actor, clock.UtcNow, request.Reason.Trim()));
            return Task.CompletedTask;
        }, token);

    // The driver is told (RETURN_PICKUP_ASSIGNED, from the member snapshot) and so is the Farmer (RETURN_PICKUP_SCHEDULED).
    private void RecordPickupAssigned(SalesReturn r, SalesReturnPickup pickup)
    {
        audit.Record("RETURN_PICKUP_ASSIGNED", "SALES_RETURN", r.Id, r.StoreId,
            newValues: new { pickupId = pickup.Id, assignedToMemberId = pickup.AssignedToMemberId, scheduledAt = pickup.ScheduledAt });
        audit.Record("RETURN_PICKUP_SCHEDULED", "SALES_RETURN", r.Id, r.StoreId,
            newValues: new { pickupId = pickup.Id, scheduledAt = pickup.ScheduledAt });
    }

    private void RecordPickupCancelled(SalesReturn r, SalesReturnPickup pickup) =>
        audit.Record("RETURN_PICKUP_CANCELLED", "SALES_RETURN", r.Id, r.StoreId,
            newValues: new { pickupId = pickup.Id, assignedToMemberId = pickup.AssignedToMemberId }, reason: pickup.CancelReason);

    private void EnsureAppointment(DateTimeOffset? scheduledAt)
    {
        if (scheduledAt is { } at && at < clock.UtcNow - ScheduleClockTolerance)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["scheduledAt"] = ["The pickup appointment cannot be in the past."],
            });
    }

    private static ReturnPickupContact Contact(AssignReturnPickupRequest request) =>
        new(request.ContactName, request.ContactPhone, request.AddressLine, request.Ward, request.District, request.Province);

    // The client sends a staff user id; the server resolves the ACTIVE DELIVERY_STAFF store member (as deliveries, D2).
    private async Task<Guid> DriverMemberAsync(Guid storeId, Guid userId, CancellationToken token) =>
        await context.StoreMembers.AsNoTracking()
            .Where(m => m.StoreId == storeId && m.UserId == userId && m.Status == StoreMemberStatus.Active
                && m.User.Role.Code == RoleCode.DeliveryStaff && m.User.Status == UserStatus.Active)
            .Select(m => (Guid?)m.Id).FirstOrDefaultAsync(token)
        ?? throw new BusinessRuleException("Send an active DELIVERY_STAFF member of the store to collect the goods.",
            new Dictionary<string, string[]> { ["assignedToUserId"] = ["Not an active delivery staff member of the store."] });

    // The Farmer may name one of their own addresses for the pickup; none is fine (the store then uses the order's).
    private async Task<Guid?> FarmerAddressAsync(Guid farmerId, Guid? addressId, CancellationToken token)
    {
        if (addressId is not { } id) return null;
        var own = await (from f in context.FarmerProfiles.AsNoTracking()
                         join a in context.UserAddresses.AsNoTracking() on f.UserId equals a.UserId
                         where f.Id == farmerId && a.Id == id
                         select a.Id).AnyAsync(token);
        return own ? id : throw new BusinessRuleException("Choose one of your own addresses for the pickup.",
            new Dictionary<string, string[]> { ["pickupAddressId"] = ["Not one of your addresses."] });
    }

    private async Task AddLinesAsync(SalesReturn r, Order order, IReadOnlyList<ReturnItemRequest> requests, CancellationToken token)
    {
        if (r.Status != SalesReturnStatus.Requested) throw new BusinessRuleException("Lines can change only on a REQUESTED return.");
        var sourceRows = await sources.LoadAsync(order, token, r.Id);
        var returned = await sources.ReturnedByItemAsync(order.Id, r.Id, token);
        foreach (var request in requests)
        {
            var item = order.Items.SingleOrDefault(i => i.Id == request.OrderItemId && !i.IsDeleted)
                ?? throw new NotFoundException("Order item", request.OrderItemId);
            var source = sourceRows.SingleOrDefault(s => Matches(s, request.OrderItemId, request.DeliveryItemLotAllocationId, request.OriginalStockMovementItemId))
                ?? throw new BusinessRuleException("The fulfillment source does not belong to this fulfilled order item.");
            var onThisReturn = r.Items.Where(i => !i.IsDeleted && i.DeliveryItemLotAllocationId == source.AllocationId
                && i.OriginalStockMovementItemId == source.MovementItemId).Sum(i => i.ReturnedBaseQuantity);
            if (request.ReturnedBaseQuantity > source.Fulfilled - source.Returned - onThisReturn)
                throw new BusinessRuleException("The returned quantity exceeds the fulfillment source's remaining quantity.");
            r.AddItem(order, item, request.ReturnedBaseQuantity, returned.GetValueOrDefault(item.Id), source.LotId,
                request.ReasonCode.Trim().ToUpperInvariant(), source.DeliveryItemId, source.AllocationId, source.MovementItemId, source.Cost);
        }
    }

    private static bool Matches(ReturnSources.Source s, Guid itemId, Guid? allocationId, Guid? movementItemId) =>
        s.OrderItemId == itemId && s.AllocationId == allocationId && s.MovementItemId == movementItemId;
    private static void RequireItem(SalesReturn r, Guid itemId)
    {
        if (!r.Items.Any(i => i.Id == itemId && !i.IsDeleted)) throw new NotFoundException("Return item", itemId);
    }
    private async Task<Guid> ActorAsync(Guid? farmerId, bool manage, string? permission, CancellationToken token)
    {
        var id = currentUser.UserId ?? throw new AuthenticationFailedException("Authentication is required.");
        var allowed = farmerId is not null ? currentUser.Role == "FARMER" :
            currentUser.Role is "ADMIN" or "STORE_OWNER" || (currentUser.Role == "SALES_STAFF" && (!manage || (permissions is not null && permission is not null && await permissions.HasAsync(permission, token))));
        if (!allowed) throw new ForbiddenException();
        return id;
    }
    private async Task<SalesReturnResponse> MutateAsync(Guid id, Guid? farmerId, bool manage,
        Func<SalesReturn, Order, Guid, Task> change, CancellationToken token,
        [System.Runtime.CompilerServices.CallerMemberName] string operation = "")
    {
        var permission = operation switch { "ApproveAsync" => "RETURNS.APPROVE", "RejectAsync" => "RETURNS.REJECT", "CompleteInspectionAsync" => "RETURNS.COMPLETE_INSPECTION", _ => null };
        var actor = await ActorAsync(farmerId, manage, permission, token);
        var storeId = await ActiveStore.GetIdAsync(context, token);
        await using var transaction = await context.BeginTransactionAsync(token);
        var orderId = await context.SalesReturns.AsNoTracking().Where(r => r.Id == id && r.StoreId == storeId
            && (farmerId == null || r.FarmerProfileId == farmerId)).Select(r => (Guid?)r.OrderId).SingleOrDefaultAsync(token)
            ?? throw new NotFoundException("Sales return", id);
        await locks.LockOrderAsync(orderId, token);
        await locks.LockSalesReturnAsync(id, token);
        var r = await context.SalesReturns.Include(r => r.Items).Include(r => r.Refunds).Include(r => r.Pickups)
            .SingleOrDefaultAsync(r => r.Id == id && r.StoreId == storeId && (farmerId == null || r.FarmerProfileId == farmerId), token)
            ?? throw new NotFoundException("Sales return", id);
        if (await context.SalesExchanges.AnyAsync(e => e.SalesReturnId == id, token))
            throw new BusinessRuleException("Use the exchange workflow for this return.");
        var order = await queries.OrderAsync(orderId, storeId, farmerId, false, token);
        await change(r, order, actor);
        await context.SaveChangesAsync(token);
        var response = await queries.GetAsync(id, farmerId, token);
        await transaction.CommitAsync(token);
        return response;
    }
}
