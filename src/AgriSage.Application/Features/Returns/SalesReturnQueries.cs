using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Orders;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Returns.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Returns;

public sealed class SalesReturnQueries(IAgriSageDbContext context, ReturnSources sources, IDateTimeProvider clock)
{
    public async Task<Order> OrderAsync(Guid id, Guid storeId, Guid? farmerId, bool tracked, CancellationToken token)
    {
        var query = context.Orders.Include(o => o.Items).Where(o => o.Id == id && o.StoreId == storeId);
        if (farmerId is { } farmer) query = query.Where(o => o.FarmerProfileId == farmer);
        return await (tracked ? query : query.AsNoTracking()).SingleOrDefaultAsync(token) ?? throw new NotFoundException("Order", id);
    }

    // forExchange: the exchangeable view (its lock reason zeroes the quantities); otherwise the returnable view.
    public async Task<ReturnableResponse> ReturnableAsync(Guid id, Guid? farmerId, CancellationToken token, bool forExchange = false)
    {
        var order = await OrderAsync(id, await ActiveStore.GetIdAsync(context, token), farmerId, false, token);
        var rows = await sources.LoadAsync(order, token);
        var returned = await sources.ReturnedByItemAsync(id, null, token);
        var now = clock.UtcNow;
        var anyLeft = false;
        var items = order.Items.Where(i => !i.IsDeleted).Select(i =>
        {
            var used = returned.GetValueOrDefault(i.Id);
            var available = Math.Max(0, i.FulfilledBaseQuantity - used);
            var itemSources = rows.Where(s => s.OrderItemId == i.Id).OrderBy(s => s.LotId).ThenBy(s => s.MovementItemId).ToList();
            var left = itemSources.Where(s => s.Fulfilled - s.Returned > 0).ToList();
            anyLeft |= available > 0 && left.Count > 0;
            // A source past its 7-day window offers nothing (store policy, FLOW_4 §6).
            var open = left.Where(s => ReturnPolicy.IsOpen(s.ReceivedAt, now)).Sum(s => s.Fulfilled - s.Returned);
            return new ReturnableOrderItem(i.Id, i.ProductSkuSnapshot, i.ProductNameSnapshot,
                i.FulfilledBaseQuantity, used, Math.Min(available, open), i.UnitPrice, i.ConversionToBaseSnapshot,
                itemSources.Select(s => new ReturnableSource(s.DeliveryItemId, s.AllocationId, s.MovementItemId, s.LotId, s.LotNumber, s.ExpiryDate,
                    s.Fulfilled, s.Returned, ReturnPolicy.IsOpen(s.ReceivedAt, now) ? Math.Min(available, Math.Max(0, s.Fulfilled - s.Returned)) : 0,
                    i.UnitPrice, i.ConversionToBaseSnapshot, s.Cost, ReturnPolicy.Deadline(s.ReceivedAt))).ToList(),
                left.Count == 0 ? null : left.Max(s => ReturnPolicy.Deadline(s.ReceivedAt)), i.StoreProductId);
        }).OrderBy(i => i.Sku).ThenBy(i => i.OrderItemId).ToList();
        var closed = anyLeft && items.All(i => i.ReturnableBaseQuantity == 0);
        var state = await AfterSalesLock.LoadAsync(context, order.Id, token);
        var nothingLeft = items.All(i => i.ReturnableBaseQuantity < i.ConversionToBase);
        var returnReason = AfterSalesLock.ReturnReason(state, closed, nothingLeft);
        var exchangeReason = forExchange ? AfterSalesLock.ExchangeReason(state, closed) : null;
        if ((forExchange ? exchangeReason : returnReason) is not null)
            items = items.Select(i => i with
            {
                ReturnableBaseQuantity = 0,
                Sources = i.Sources.Select(s => s with { ReturnableBaseQuantity = 0 }).ToList(),
            }).ToList();
        return new(order.Id, order.OrderNumber, EnumText.Format(order.FulfillmentType), items,
            ExchangeBlockedReason: exchangeReason, ReturnBlockedReason: returnReason,
            ReplacementOrderId: state.Completed?.ReplacementOrderId, ReplacementOrderNumber: state.Completed?.ReplacementOrderNumber);
    }

    public async Task<PagedResult<SalesReturnListItem>> ListAsync(SalesReturnListRequest request, Guid? farmerId, CancellationToken token)
    {
        var storeId = await ActiveStore.GetIdAsync(context, token);
        var query = from r in context.SalesReturns.AsNoTracking()
                    join o in context.Orders.IgnoreQueryFilters().AsNoTracking() on r.OrderId equals o.Id
                    where r.DeletedAt == null && r.StoreId == storeId && (!context.SalesExchanges.Any(e => e.SalesReturnId == r.Id)
                        || request.IncludeExchangeRefunds && context.SalesExchanges.Any(e => e.SalesReturnId == r.Id
                            && e.Method == AgriSage.Domain.Features.Exchanges.Entities.ExchangeMethod.InStore
                            && e.Status == AgriSage.Domain.Features.Exchanges.Entities.ExchangeStatus.Completed && e.Difference < 0))
                    select new { Return = r, o.OrderNumber, o.CustomerNameSnapshot };
        if (farmerId is { } own) query = query.Where(x => x.Return.FarmerProfileId == own);
        if (request.FarmerProfileId is { } farmer) query = query.Where(x => x.Return.FarmerProfileId == farmer);
        if (request.OrderId is { } order) query = query.Where(x => x.Return.OrderId == order);
        if (EnumText.TryParse<SalesReturnStatus>(request.Status, out var status)) query = query.Where(x => x.Return.Status == status);
        if (EnumText.TryParse<ReturnPickupStatus>(request.PickupStatus, out var pickupStatus))
            query = query.Where(x => context.SalesReturnPickups.Where(p => p.SalesReturnId == x.Return.Id)
                .OrderByDescending(p => p.CreatedAt).ThenBy(p => p.Id).Select(p => (ReturnPickupStatus?)p.Status).FirstOrDefault() == pickupStatus);
        if (request.FromDate is { } from) { var start = BusinessCalendar.StartOfDay(from); query = query.Where(x => x.Return.RequestedAt >= start); }
        if (request.ToDate is { } to) { var end = BusinessCalendar.StartOfDay(to.AddDays(1)); query = query.Where(x => x.Return.RequestedAt < end); }
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim().ToLowerInvariant();
            query = query.Where(x => x.Return.ReturnNumber.ToLower().Contains(term) || x.OrderNumber.ToLower().Contains(term)
                || x.CustomerNameSnapshot.ToLower().Contains(term));
        }
        var total = await query.LongCountAsync(token);
        var rows = await query.OrderByDescending(x => x.Return.RequestedAt).ThenBy(x => x.Return.Id).Skip(request.Skip).Take(request.PageSize)
            .Select(x => new
            {
                x.Return.Id,
                x.Return.ReturnNumber,
                x.Return.OrderId,
                x.OrderNumber,
                x.Return.FarmerProfileId,
                x.CustomerNameSnapshot,
                x.Return.Status,
                x.Return.TotalReturnAmount,
                TotalRefundAmount = x.Return.TotalRefundAmount - (request.IncludeExchangeRefunds
                    ? context.Refunds.Where(f => f.SalesReturnId == x.Return.Id && f.RefundMethod == RefundMethod.ExchangeCredit
                        && f.Status == RefundStatus.Completed).Sum(f => (decimal?)f.Amount) ?? 0m : 0m),
                x.Return.RequestedAt,
                x.Return.CollectionMethod,
                // The latest attempt says where the pickup stands (FLOW_4 §6 pickup attempts).
                PickupStatus = context.SalesReturnPickups.Where(p => p.SalesReturnId == x.Return.Id)
                    .OrderByDescending(p => p.CreatedAt).ThenBy(p => p.Id).Select(p => (ReturnPickupStatus?)p.Status).FirstOrDefault()
            }).ToListAsync(token);
        return new(rows.Select(x => new SalesReturnListItem(x.Id, x.ReturnNumber, x.OrderId, x.OrderNumber, x.FarmerProfileId,
            x.CustomerNameSnapshot, EnumText.Format(x.Status), x.TotalReturnAmount, x.TotalRefundAmount, x.RequestedAt,
            x.CollectionMethod, x.PickupStatus is { } s ? EnumText.Format(s) : null)).ToList(), request.Page, request.PageSize, total);
    }

    public async Task<SalesReturnResponse> GetAsync(Guid id, Guid? farmerId, CancellationToken token)
    {
        var storeId = await ActiveStore.GetIdAsync(context, token);
        var header = await context.SalesReturns.AsNoTracking().Where(r => r.Id == id && r.StoreId == storeId
            && (farmerId == null || r.FarmerProfileId == farmerId)).SingleOrDefaultAsync(token) ?? throw new NotFoundException("Sales return", id);
        var order = await context.Orders.IgnoreQueryFilters().AsNoTracking().Where(o => o.Id == header.OrderId)
            .Select(o => new { o.OrderNumber, o.CustomerNameSnapshot,
                RequiresStaffPickup = context.FarmerProfiles.Any(f => f.Id == header.FarmerProfileId && f.UserId == header.RequestedBy)
            }).SingleAsync(token);
        var items = await context.SalesReturnItems.AsNoTracking().Where(i => i.SalesReturnId == id).OrderBy(i => i.CreatedAt).ThenBy(i => i.Id)
            .Select(i => new
            {
                i.Id,
                i.OrderItemId,
                i.DeliveryItemId,
                i.DeliveryItemLotAllocationId,
                i.OriginalStockMovementItemId,
                i.InventoryLotId,
                i.ReturnedBaseQuantity,
                i.SellingUnitPriceSnapshot,
                i.ConversionToBaseSnapshot,
                i.ReturnValue,
                i.OriginalCogsUnitCost,
                i.ReturnInventoryCostValue,
                i.ReasonCode,
                i.ConditionStatus,
                i.InventoryDisposition,
                i.InspectionNote,
                i.ReturnStockMovementId,
                i.DebtAdjustmentTransactionId
            }).ToListAsync(token);
        var refunds = await context.Refunds.AsNoTracking().Where(r => r.SalesReturnId == id).OrderBy(r => r.RequestedAt).ThenBy(r => r.Id).ToListAsync(token);
        var assigned = header.PickupAssignedStoreMemberId is { } member
            ? await context.StoreMembers.IgnoreQueryFilters().AsNoTracking().Where(m => m.Id == member && m.StoreId == storeId)
                .Select(m => new ReturnPickupStaff(m.Id, m.User.FullName, m.User.PhoneNumber)).SingleOrDefaultAsync(token)
            : null;
        // Every attempt to collect the goods, newest first (FLOW_4 §6 pickup attempts).
        var attempts = await (from p in context.SalesReturnPickups.AsNoTracking()
                              join m in context.StoreMembers.IgnoreQueryFilters().AsNoTracking() on p.AssignedToMemberId equals m.Id
                              where p.SalesReturnId == id
                              orderby p.CreatedAt descending, p.Id
                              select new { Pickup = p, m.User.FullName, m.User.PhoneNumber }).ToListAsync(token);
        var pickups = attempts.Select(a => new ReturnPickupAttemptResponse(a.Pickup.Id, EnumText.Format(a.Pickup.Status),
            new ReturnPickupStaff(a.Pickup.AssignedToMemberId, a.FullName, a.PhoneNumber), a.Pickup.ScheduledAt, a.Pickup.Note,
            a.Pickup.PickedUpAt, a.Pickup.ProofImageUrl, a.Pickup.FailedAt, a.Pickup.FailureReason, a.Pickup.CancelledAt,
            a.Pickup.CancelReason, a.Pickup.CreatedAt)).ToList();
        var collection = new ReturnCollectionResponse(header.CollectionMethod,
            header.CollectionMethod == "STAFF_PICKUP" ? new DeliveryAddressRequest(header.PickupRecipientName!,
                header.PickupRecipientPhone!, header.PickupAddressLine!, header.PickupProvince!, header.PickupWard,
                header.PickupDistrict, header.PickupLatitude, header.PickupLongitude) : null, assigned, header.PickupAssignedAt,
            pickups);
        return new(header.Id, header.StoreId, header.ReturnNumber, header.OrderId, order.OrderNumber, header.FarmerProfileId,
            order.CustomerNameSnapshot, EnumText.Format(header.Status), header.RequestedBy, header.RequestedAt, header.ApprovedBy,
            header.ApprovedAt, header.ReceivedBy, header.ReceivedAt, header.InspectedBy, header.InspectedAt, header.CompletedAt,
            header.CancelledBy, header.CancelledAt, header.CancelReason, header.ReasonSummary, header.Note,
            header.TotalReturnAmount, header.TotalDebtAdjustment, header.TotalRefundAmount,
            items.Select(i => new SalesReturnItemResponse(i.Id, i.OrderItemId, i.DeliveryItemId, i.DeliveryItemLotAllocationId,
                i.OriginalStockMovementItemId, i.InventoryLotId, i.ReturnedBaseQuantity, i.SellingUnitPriceSnapshot,
                i.ConversionToBaseSnapshot, i.ReturnValue, i.OriginalCogsUnitCost, i.ReturnInventoryCostValue, i.ReasonCode,
                EnumText.Format(i.ConditionStatus), EnumText.Format(i.InventoryDisposition), i.InspectionNote,
                i.ReturnStockMovementId, i.DebtAdjustmentTransactionId)).ToList(), refunds.Select(RefundResponse.From).ToList(), collection, header.EvidenceImageUrl, order.RequiresStaffPickup);
    }
}
