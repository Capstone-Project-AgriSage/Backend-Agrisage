using AgriSage.Domain.Common;
using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Deliveries;
using AgriSage.Application.Features.Orders;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Stores.Enums;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Returns.Entities;
using AgriSage.Domain.Features.Returns.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Returns;

// All mutations serialize on the original order, then the return. The order is read but never rewritten.
public sealed class SalesReturnService(IAgriSageDbContext context, IRowLockService locks, ICurrentUserService currentUser,
    IDateTimeProvider clock, AuditTrail audit, SalesReturnQueries queries, ReturnSources sources,
    IDebtReturnPosting debtPosting,
    AgriSage.Application.Features.Permissions.IPermissionEvaluator? permissions = null,
    DeliveryProofUrls? proofUrls = null) : ISalesReturnService
{
    public Task<ReturnableResponse> ReturnableAsync(Guid orderId, CancellationToken token) => queries.ReturnableAsync(orderId, null, token);
    public Task<PagedResult<SalesReturnListItem>> ListAsync(SalesReturnListRequest request, CancellationToken token) => queries.ListAsync(request, null, token);
    public Task<SalesReturnResponse> GetAsync(Guid id, CancellationToken token) => queries.GetAsync(id, null, token);
    public Task<SalesReturnResponse> CreateAsync(CreateReturnRequest request, CancellationToken token) => CreateForAsync(request, null, token);

    public async Task<IReadOnlyList<ReturnPickupStaff>> PickupStaffAsync(CancellationToken token)
    {
        await ActorAsync(null, true, "RETURNS.APPROVE", token);
        var store = await ActiveStore.GetIdAsync(context, token);
        return await context.StoreMembers.AsNoTracking()
            .Where(m => m.StoreId == store && m.Status == StoreMemberStatus.Active && m.User.Status == UserStatus.Active
                && m.User.Role.Code == RoleCode.DeliveryStaff)
            .OrderBy(m => m.User.FullName).ThenBy(m => m.Id)
            .Select(m => new ReturnPickupStaff(m.Id, m.User.FullName, m.User.PhoneNumber)).ToListAsync(token);
    }

    // Each call is one pickup attempt (FLOW_4 §6 pickup attempts): another staff member cancels the ASSIGNED attempt,
    // the same one only changes the appointment and note.
    public Task<SalesReturnResponse> AssignPickupAsync(Guid id, AssignReturnPickupRequest request, CancellationToken token)
    {
        EnsureAppointment(request.ScheduledAt);
        return MutateAsync(id, null, true, (r, _, actor) => AssignPickupCoreAsync(r, request, actor, false, token), token);
    }

    public Task<SalesReturnResponse> CancelPickupAsync(Guid id, ReturnReasonRequest request, CancellationToken token) =>
        MutateAsync(id, null, true, (r, _, actor) =>
        {
            CancelPickupCore(r, request.Reason, actor, false);
            return Task.CompletedTask;
        }, token);

    // Staff may update collection while REQUESTED or APPROVED; customer-created returns remain pickup-only.
    public Task<SalesReturnResponse> ChangeCollectionMethodAsync(Guid id, CollectionMethodRequest request, CancellationToken token) =>
        MutateAsync(id, null, false, async (r, _, actor) => {
            var customerCreated = await context.FarmerProfiles.AnyAsync(f => f.Id == r.FarmerProfileId && f.UserId == r.RequestedBy, token);
            if (customerCreated && request.CollectionMethod.Trim().ToUpperInvariant() != SalesReturn.StaffPickup)
                throw new BusinessRuleException("Yêu cầu trả hàng của khách phải do nhân viên cửa hàng đến lấy.");
            await ChangeCollectionCoreAsync(r, request, actor, false, token);
        }, token);

    // Pickup steps on a return the caller has loaded (with its pickups) and locked (order → return). They do not save.
    // The exchange workflow reuses them for the return of an AT_HOME exchange (`exchange` marks its notifications).
    internal async Task AssignPickupCoreAsync(SalesReturn r, AssignReturnPickupRequest request, Guid actor, bool exchange,
        CancellationToken token)
    {
        EnsureAppointment(request.ScheduledAt);
        var eligible = await context.StoreMembers.AsNoTracking().AnyAsync(m => m.Id == request.StoreMemberId
            && m.StoreId == r.StoreId && m.Status == StoreMemberStatus.Active && m.User.Status == UserStatus.Active
            && m.User.Role.Code == RoleCode.DeliveryStaff, token);
        if (!eligible) throw new BusinessRuleException("Pickup assignee must be active delivery staff of this store.");
        var (current, cancelled) = r.AssignPickup(request.StoreMemberId, actor, clock.UtcNow, request.ScheduledAt,
            Texts.Clean(request.Note), ReassignReason);
        if (cancelled is not null) RecordPickupCancelled(r, cancelled, exchange);
        RecordPickupAssigned(r, current, exchange);
    }

    internal void CancelPickupCore(SalesReturn r, string reason, Guid actor, bool exchange) =>
        RecordPickupCancelled(r, r.CancelPickup(actor, clock.UtcNow, reason.Trim()), exchange);

    internal async Task ChangeCollectionCoreAsync(SalesReturn r, CollectionMethodRequest request, Guid actor, bool exchange,
        CancellationToken token)
    {
        var before = r.CollectionMethod;
        if (request.CollectionMethod.Trim().ToUpperInvariant() == SalesReturn.StaffPickup)
        {
            var customerUser = await context.FarmerProfiles.AsNoTracking().Where(f => f.Id == r.FarmerProfileId)
                .Select(f => (Guid?)f.UserId).SingleOrDefaultAsync(token);
            var (address, _) = await DeliveryAddressResolver.ResolveDeliveryAddressAsync(context, customerUser,
                request.PickupAddressId, request.PickupAddress, token);
            r.ChangeToStaffPickup(address);
        }
        else if (r.ChangeToDropOff(actor, clock.UtcNow, DropOffReason) is { } cancelled)
        {
            RecordPickupCancelled(r, cancelled, exchange);
        }

        audit.Record("RETURN_COLLECTION_METHOD_CHANGED", "SALES_RETURN", r.Id, r.StoreId,
            new { collectionMethod = before }, new { collectionMethod = r.CollectionMethod });
    }

    // Cancel reasons the store's screens show (Vietnamese, as the users read them).
    internal const string DropOffReason = "Khách tự mang hàng đến cửa hàng.";
    internal const string ReassignReason = "Đổi nhân viên đi lấy hàng.";
    // An appointment is for later; a few minutes of clock drift between browser and server are tolerated (as deliveries).
    private static readonly TimeSpan ScheduleClockTolerance = TimeSpan.FromMinutes(5);

    // The staff member is told (RETURN_PICKUP_ASSIGNED, from the member snapshot) and so is the Farmer
    // (RETURN_PICKUP_SCHEDULED).
    // `exchange` = the return belongs to an AT_HOME exchange; its notifications then speak of exchanged goods.
    private void RecordPickupAssigned(SalesReturn r, SalesReturnPickup pickup, bool exchange)
    {
        audit.Record("RETURN_PICKUP_ASSIGNED", "SALES_RETURN", r.Id, r.StoreId, newValues: exchange
            ? (object)new { pickupId = pickup.Id, assignedToMemberId = pickup.AssignedToMemberId, scheduledAt = pickup.ScheduledAt, exchange = true }
            : new { pickupId = pickup.Id, assignedToMemberId = pickup.AssignedToMemberId, scheduledAt = pickup.ScheduledAt });
        audit.Record("RETURN_PICKUP_SCHEDULED", "SALES_RETURN", r.Id, r.StoreId, newValues: exchange
            ? (object)new { pickupId = pickup.Id, scheduledAt = pickup.ScheduledAt, exchange = true }
            : new { pickupId = pickup.Id, scheduledAt = pickup.ScheduledAt });
    }

    internal void RecordPickupCancelled(SalesReturn r, SalesReturnPickup pickup, bool exchange = false) =>
        audit.Record("RETURN_PICKUP_CANCELLED", "SALES_RETURN", r.Id, r.StoreId, newValues: exchange
            ? (object)new { pickupId = pickup.Id, assignedToMemberId = pickup.AssignedToMemberId, exchange = true }
            : new { pickupId = pickup.Id, assignedToMemberId = pickup.AssignedToMemberId }, reason: pickup.CancelReason);

    internal void EnsureAppointment(DateTimeOffset? scheduledAt)
    {
        if (scheduledAt is { } at && at < clock.UtcNow - ScheduleClockTolerance)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["scheduledAt"] = ["The pickup appointment cannot be in the past."],
            });
    }

    internal async Task<SalesReturnResponse> CreateForAsync(CreateReturnRequest request, Guid? farmerId, CancellationToken token)
    {
        var actor = await ActorAsync(farmerId, false, null, token);
        if (farmerId != null && string.IsNullOrWhiteSpace(request.EvidenceImageUrl))
            throw new BusinessRuleException("Vui lòng gửi ảnh tình trạng hàng trả để cửa hàng xem trước khi duyệt.");
        var storeId = await ActiveStore.GetIdAsync(context, token);
        await using var transaction = await context.BeginTransactionAsync(token);
        Payments.FinancialWriteReplay<object>? replay = null;
        if (request.OperationKey is { } key)
        {
            await locks.LockStoreAsync(storeId, token);
            replay = new(context, storeId, actor, "RETURN_CREATE", key, new { actor, farmerId, request });
            if (await replay.FindAsync(token) is { } previous)
                return await queries.GetAsync(previous.ResultId, farmerId, token);
        }
        await locks.LockOrderAsync(request.OrderId, token);
        var order = await queries.OrderAsync(request.OrderId, storeId, farmerId, false, token);
        if (farmerId != null && request.CollectionMethod.Trim().ToUpperInvariant() != SalesReturn.StaffPickup)
            throw new BusinessRuleException("Yêu cầu trả hàng trên ứng dụng chỉ hỗ trợ nhân viên cửa hàng đến lấy. Nếu mang đến quầy, nhân viên sẽ lập phiếu trả từ đơn gốc.");
        // One exchange only: AfterSalesLock also blocks returns on the replacement order.
        if (AfterSalesLock.ReturnReason(await AfterSalesLock.LoadAsync(context, order.Id, token), false, false) is { } blocked)
            throw new BusinessRuleException(blocked);
        var salesReturn = await CreateCoreAsync(order, request, actor, token);
        context.SalesReturns.Add(salesReturn);
        replay?.Record(salesReturn.Id, clock.UtcNow);
        audit.Record("RETURN_REQUESTED", "SALES_RETURN", salesReturn.Id, storeId);
        await context.SaveChangesAsync(token);
        var response = await queries.GetAsync(salesReturn.Id, farmerId, token);
        await transaction.CommitAsync(token);
        return response;
    }

    internal async Task<SalesReturn> CreateCoreAsync(Order order, CreateReturnRequest request, Guid actor, CancellationToken token)
    {
        var validation = new CreateReturnRequestValidator().Validate(request);
        if (!validation.IsValid) throw new BusinessRuleException(string.Join(" ", validation.Errors.Select(e => e.ErrorMessage)));
        var storeId = order.StoreId;
        var salesReturn = new SalesReturn(order,
            await DocumentNumbers.NextAsync(context.SalesReturns.IgnoreQueryFilters().AsNoTracking().Where(r => r.StoreId == storeId)
                .Select(r => r.ReturnNumber), DocumentNumbers.SalesReturn, BusinessCalendar.Today(clock.UtcNow), token),
            actor, clock.UtcNow, Texts.Clean(request.ReasonSummary), Texts.Clean(request.Note),
            string.IsNullOrWhiteSpace(request.EvidenceImageUrl) ? null
                : (proofUrls ?? throw new InvalidOperationException("Return evidence storage is not configured."))
                    .Accept(request.EvidenceImageUrl, "evidenceImageUrl"));
        if (request.CollectionMethod.Trim().ToUpperInvariant() == "STAFF_PICKUP")
        {
            var customerUser = await context.FarmerProfiles.AsNoTracking().Where(f => f.Id == order.FarmerProfileId)
                .Select(f => (Guid?)f.UserId).SingleOrDefaultAsync(token);
            var (address, _) = await DeliveryAddressResolver.ResolveDeliveryAddressAsync(context, customerUser,
                request.PickupAddressId, request.PickupAddress, token);
            salesReturn.RequestStaffPickup(address);
        }
        await AddLinesAsync(salesReturn, order, request.Items, token);
        salesReturn.EnsureWholeSellingUnits();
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
        r.EnsureWholeSellingUnits(); // store return policy: lines may have changed since create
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
            var calledOff = r.Cancel(actor, clock.UtcNow, request.Reason.Trim());
            audit.Record("RETURN_CANCELLED", "SALES_RETURN", r.Id, r.StoreId, reason: request.Reason.Trim());
            if (calledOff is not null) RecordPickupCancelled(r, calledOff);
            return Task.CompletedTask;
        }, token);
    public Task<SalesReturnResponse> ReceiveAsync(Guid id, CancellationToken token) => MutateAsync(id, null, false, (r, _, actor) =>
    {
        r.MarkReceived(actor, clock.UtcNow);
        return Task.CompletedTask;
    }, token);
    public Task<SalesReturnResponse> InspectAsync(Guid id, Guid itemId, ReturnInspectionRequest request, CancellationToken token) =>
        MutateAsync(id, null, false, async (r, _, _) =>
        {
            RequireItem(r, itemId);
            var (condition, note) = ReturnInspectionPolicy.Resolve(request);
            r.InspectItem(itemId, condition, note);
            await AllocateAcceptedValuesAsync(r, token);
        }, token);

    public Task<SalesReturnResponse> CompleteInspectionAsync(Guid id, CancellationToken token) =>
        MutateAsync(id, null, true, (r, order, actor) => CompleteInspectionCoreAsync(r, order, actor, token), token);

    // `debtCap`: an exchange posts to the original debt only the value its replacement does not use (EXCHANGES.md,
    // 2026-12-07); a plain return posts its whole value (null).
    internal async Task CompleteInspectionCoreAsync(SalesReturn r, Order order, Guid actor, CancellationToken token,
        decimal? debtCap = null)
    {
        if (r.Status != SalesReturnStatus.Received)
            throw new BusinessRuleException("Only a RECEIVED return can complete inspection.");
        var items = r.Items.Where(i => !i.IsDeleted).OrderBy(i => i.Id).ToList();
        var uninspected = items.Where(i => !i.IsInspected || i.RequiresCompensationReview)
            .ToDictionary(i => i.Id.ToString(), _ => new[] { "Inspect this line under the current policy; explicitly confirm store responsibility for unsellable goods." });
        if (uninspected.Count > 0) throw new BusinessRuleException("Every return line must be inspected.", uninspected);
        await AllocateAcceptedValuesAsync(r, token);
        if (items.All(i => !i.IsAccepted))
        {
            r.CompleteInspection(actor, clock.UtcNow, 0m);
            audit.Record("RETURN_INSPECTION_REJECTED", "SALES_RETURN", r.Id, r.StoreId,
                newValues: new { r.TotalReturnAmount, r.TotalDebtAdjustment, r.TotalRefundAmount },
                reason: "No inspected goods qualify for compensation.");
            return;
        }
        var originalSources = await sources.LoadAsync(order, token, r.Id);
        var previousCosts = await (from previous in context.SalesReturns.AsNoTracking()
            join line in context.SalesReturnItems.AsNoTracking() on previous.Id equals line.SalesReturnId
            where previous.OrderId == r.OrderId && previous.Id != r.Id
                && (previous.Status == SalesReturnStatus.Inspected || previous.Status == SalesReturnStatus.PartiallyResolved || previous.Status == SalesReturnStatus.Completed)
                && (line.InventoryDisposition == InventoryDisposition.Restock || line.InventoryDisposition == InventoryDisposition.WriteOff)
            select new { line.OriginalStockMovementItemId, line.DeliveryItemLotAllocationId,
                line.ReturnedBaseQuantity, line.ReturnInventoryCostValue }).ToListAsync(token);
        foreach (var group in items.Where(i => i.IsAccepted).GroupBy(i => (i.OriginalStockMovementItemId, i.DeliveryItemLotAllocationId)))
        {
            var source = originalSources.FirstOrDefault(s => s.MovementItemId == group.Key.OriginalStockMovementItemId
                && s.AllocationId == group.Key.DeliveryItemLotAllocationId)
                ?? throw new BusinessRuleException("The original return cost source is missing.");
            var previous = previousCosts.Where(i => i.OriginalStockMovementItemId == group.Key.OriginalStockMovementItemId
                && i.DeliveryItemLotAllocationId == group.Key.DeliveryItemLotAllocationId).ToList();
            if (previous.Any(i => i.ReturnInventoryCostValue is null))
                throw new BusinessRuleException("Historical returned cost requires manual reconciliation.");
            var quantity = previous.Sum(i => i.ReturnedBaseQuantity);
            var allocated = previous.Sum(i => i.ReturnInventoryCostValue!.Value);
            foreach (var item in group.OrderBy(i => i.Id))
            {
                var cost = CostRounding.AllocateReturnedCost(source.TotalCost, source.Fulfilled, quantity, allocated, item.ReturnedBaseQuantity);
                r.AllocateInventoryCost(item.Id, cost);
                quantity += item.ReturnedBaseQuantity;
                allocated += cost;
            }
        }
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
                await DocumentNumbers.NextMovementNumberAsync(context, BusinessCalendar.Today(clock.UtcNow), token),
                StockMovementType.ReturnIn, clock.UtcNow, actor, orderId: r.OrderId, salesReturnId: r.Id,
                reasonCode: "SALES_RETURN", reason: r.ReasonSummary);
            foreach (var item in restock.OrderBy(i => i.InventoryLotId).ThenBy(i => i.Id))
                movement.AddItem(item.InventoryLotId, lots[item.InventoryLotId].ReceiveReturnedStock(item.ReturnedBaseQuantity,
                    item.OriginalCogsUnitCost!.Value, item.ConversionToBaseSnapshot, item.ReturnInventoryCostValue));
            movement.Post(actor, clock.UtcNow);
            context.StockMovements.Add(movement);
        }
        // DebtReturnPosting is idempotent per return, so post the total once (also for multi-line exchanges).
        var sourceIds = items.Select(item => originalSources.SingleOrDefault(s => Matches(s, item.OrderItemId,
            item.DeliveryItemLotAllocationId, item.OriginalStockMovementItemId))?.MovementId).Distinct().ToList();
        var before = context.DebtTransactions.Local.Select(t => t.Id).ToHashSet();
        var debt = await debtPosting.ApplyReturnAsync(r.OrderId, r.Id,
            debtCap is { } cap ? Math.Min(Math.Max(0m, cap), r.TotalReturnAmount) : r.TotalReturnAmount, actor,
            sourceIds.Count == 1 ? sourceIds[0] : null, token);
        if (debt < 0 || debt > r.TotalReturnAmount) throw new BusinessRuleException("The debt posting returned an invalid adjustment amount.");
        var added = context.DebtTransactions.Local.FirstOrDefault(t => !before.Contains(t.Id) && t.SalesReturnId == r.Id);
        var links = debt > 0 && added is not null
            ? items.Where(item => item.IsAccepted).Select(item => (ItemId: item.Id, TransactionId: added.Id)).ToList()
            : new List<(Guid ItemId, Guid TransactionId)>();
        r.CompleteInspection(actor, clock.UtcNow, debt);
        if (movement is not null)
            foreach (var item in restock) r.LinkReturnStockMovement(item.Id, movement.Id);
        foreach (var link in links) r.LinkDebtAdjustmentTransaction(link.ItemId, link.TransactionId);
        r.FinishInspectionResolution(clock.UtcNow);
        audit.Record("RETURN_INSPECTION_COMPLETED", "SALES_RETURN", r.Id, r.StoreId,
            newValues: new { r.TotalReturnAmount, r.TotalDebtAdjustment, r.TotalRefundAmount, returnStockMovementId = movement?.Id });
    }

    internal async Task AllocateAcceptedValuesAsync(SalesReturn current, CancellationToken token)
    {
        // The caller holds the order lock, serializing compensation across returns and exchanges.
        var settled = await (from r in context.SalesReturns.AsNoTracking()
            join i in context.SalesReturnItems.AsNoTracking() on r.Id equals i.SalesReturnId
            where r.OrderId == current.OrderId && r.Id != current.Id
                && (r.Status == SalesReturnStatus.Inspected || r.Status == SalesReturnStatus.PartiallyResolved || r.Status == SalesReturnStatus.Completed)
                && (i.InventoryDisposition == InventoryDisposition.Restock || i.InventoryDisposition == InventoryDisposition.WriteOff)
            group i by i.OrderItemId into g
            select new { Id = g.Key, Quantity = g.Sum(i => i.ReturnedBaseQuantity), Value = g.Sum(i => i.ReturnValue) })
            .ToListAsync(token);
        current.AllocateAcceptedValues(settled.ToDictionary(i => i.Id, i => (i.Quantity, i.Value)));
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
            if (!ReturnPolicy.IsOpen(source.ReceivedAt, clock.UtcNow))
                throw new BusinessRuleException(
                    $"The {ReturnPolicy.WindowDays}-day return window after receipt has passed (last day {ReturnPolicy.Deadline(source.ReceivedAt):yyyy-MM-dd}).");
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
        var permission = operation switch { "AssignPickupAsync" or "CancelPickupAsync" => "RETURNS.APPROVE", "ApproveAsync" => "RETURNS.APPROVE", "RejectAsync" => "RETURNS.REJECT", "CompleteInspectionAsync" => "RETURNS.COMPLETE_INSPECTION", _ => null };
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
