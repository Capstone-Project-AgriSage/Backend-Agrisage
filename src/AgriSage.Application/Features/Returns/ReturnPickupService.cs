using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Deliveries;
using AgriSage.Domain.Features.Returns.Entities;
using AgriSage.Domain.Features.Returns.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Returns;

// The staff member's side of a return pickup (FLOW_4 §6 pickup attempts). DELIVERY_STAFF see and complete only the
// attempts assigned to them; Admin, Store Owner and Sales Staff see all of the store's (and may complete for them).
// Mutations lock the order, then the return, like every other return change; a pickup moves no stock, debt or money.
public sealed class ReturnPickupService(IAgriSageDbContext context, IRowLockService locks, ICurrentUserService currentUser,
    IDateTimeProvider clock, AuditTrail audit, DeliveryProofUrls proofUrls) : IReturnPickupService
{
    private sealed record Viewer(Guid UserId, Guid StoreId, bool OwnOnly);

    public async Task<PagedResult<ReturnPickupListItem>> ListAsync(ReturnPickupListRequest request, CancellationToken token)
    {
        var viewer = await ViewerAsync(token);
        var query = Rows(viewer);
        if (EnumText.TryParse<ReturnPickupStatus>(request.Status, out var status)) query = query.Where(x => x.Pickup.Status == status);
        var total = await query.LongCountAsync(token);
        // Pickups still to do first, by appointment; then the rest, newest first.
        var rows = await query
            .OrderBy(x => x.Pickup.Status == ReturnPickupStatus.Assigned ? 0 : 1)
            .ThenBy(x => x.Pickup.Status == ReturnPickupStatus.Assigned ? x.Pickup.ScheduledAt ?? x.Pickup.CreatedAt : DateTimeOffset.MinValue)
            .ThenByDescending(x => x.Pickup.CreatedAt).ThenBy(x => x.Pickup.Id)
            .Skip(request.Skip).Take(request.PageSize).ToListAsync(token);
        return new(rows.Select(ListItem).ToList(), request.Page, request.PageSize, total);
    }

    public async Task<ReturnPickupDetailResponse> GetAsync(Guid id, CancellationToken token) =>
        await DetailAsync(await ViewerAsync(token), id, token);

    public async Task<ReturnPickupDetailResponse> PickedUpAsync(Guid id, ReturnPickedUpRequest request, CancellationToken token)
    {
        var proof = proofUrls.Accept(request.ProofImageUrl, "proofImageUrl")
            ?? throw new BusinessRuleException("A photo of the collected goods is required.",
                new Dictionary<string, string[]> { ["proofImageUrl"] = ["Take a photo of the goods you collected."] });
        return await MutateAsync(id, (r, pickup, exchange) =>
        {
            r.CompletePickup(pickup.Id, clock.UtcNow, proof);
            audit.Record("RETURN_PICKUP_COMPLETED", "SALES_RETURN", r.Id, r.StoreId, newValues: exchange
                ? new { pickupId = pickup.Id, exchange = true } : (object)new { pickupId = pickup.Id });
        }, token);
    }

    public Task<ReturnPickupDetailResponse> FailAsync(Guid id, ReturnReasonRequest request, CancellationToken token) =>
        MutateAsync(id, (r, pickup, exchange) =>
        {
            var reason = request.Reason.Trim();
            r.FailPickup(pickup.Id, clock.UtcNow, reason);
            audit.Record("RETURN_PICKUP_FAILED", "SALES_RETURN", r.Id, r.StoreId, newValues: exchange
                ? new { pickupId = pickup.Id, exchange = true } : (object)new { pickupId = pickup.Id }, reason: reason);
        }, token);

    // `exchange` = the return belongs to an AT_HOME exchange (its notifications speak of exchanged goods).
    private async Task<ReturnPickupDetailResponse> MutateAsync(Guid id, Action<SalesReturn, SalesReturnPickup, bool> change,
        CancellationToken token)
    {
        var viewer = await ViewerAsync(token);
        await using var transaction = await context.BeginTransactionAsync(token);
        var target = await Rows(viewer).Where(x => x.Pickup.Id == id).Select(x => new { x.Return.Id, x.Return.OrderId })
            .SingleOrDefaultAsync(token) ?? throw new NotFoundException("Return pickup", id);
        await locks.LockOrderAsync(target.OrderId, token);
        await locks.LockSalesReturnAsync(target.Id, token);
        var salesReturn = await context.SalesReturns.Include(r => r.Pickups)
            .SingleAsync(r => r.Id == target.Id && r.StoreId == viewer.StoreId, token);
        var pickup = salesReturn.Pickups.SingleOrDefault(p => p.Id == id && !p.IsDeleted)
            ?? throw new NotFoundException("Return pickup", id);
        var exchange = await context.SalesExchanges.AsNoTracking().AnyAsync(e => e.SalesReturnId == salesReturn.Id, token);
        change(salesReturn, pickup, exchange);
        await context.SaveChangesAsync(token);
        var response = await DetailAsync(viewer, id, token);
        await transaction.CommitAsync(token);
        return response;
    }

    private async Task<ReturnPickupDetailResponse> DetailAsync(Viewer viewer, Guid id, CancellationToken token)
    {
        var row = await Rows(viewer).Where(x => x.Pickup.Id == id).SingleOrDefaultAsync(token)
            ?? throw new NotFoundException("Return pickup", id);
        var items = await (from i in context.SalesReturnItems.AsNoTracking()
                           join o in context.OrderItems.IgnoreQueryFilters().AsNoTracking() on i.OrderItemId equals o.Id
                           where i.SalesReturnId == row.Return.Id
                           orderby i.CreatedAt, i.Id
                           select new ReturnPickupItemResponse(o.ProductNameSnapshot, o.ProductSkuSnapshot, o.PackagingNameSnapshot,
                               i.ReturnedBaseQuantity, o.ConversionToBaseSnapshot)).ToListAsync(token);
        var item = ListItem(row);
        return new ReturnPickupDetailResponse(item.Id, item.SalesReturnId, item.ReturnNumber, item.OrderNumber, item.Status,
            item.CustomerName, item.ContactName, item.ContactPhone, item.AddressLine, item.Ward, item.District, item.Province,
            item.ScheduledAt, item.ItemCount, item.AssignedToName, item.CreatedAt, row.Pickup.Note, row.Pickup.PickedUpAt,
            row.Pickup.ProofImageUrl, row.Pickup.FailedAt, row.Pickup.FailureReason, EnumText.Format(row.Return.Status), items,
            row.Return.PickupLatitude, row.Return.PickupLongitude, item.Kind);
    }

    // A class with init properties (not a positional record) so EF can keep composing the query after the projection.
    private sealed class Row
    {
        public SalesReturnPickup Pickup { get; init; } = null!;
        public SalesReturn Return { get; init; } = null!;
        public string OrderNumber { get; init; } = null!;
        public string CustomerName { get; init; } = null!;
        public string StaffName { get; init; } = null!;
        public int ItemCount { get; init; }
        public bool IsExchange { get; init; }
    }

    private IQueryable<Row> Rows(Viewer viewer) =>
        from p in context.SalesReturnPickups.AsNoTracking()
        join r in context.SalesReturns.AsNoTracking() on p.SalesReturnId equals r.Id
        join o in context.Orders.IgnoreQueryFilters().AsNoTracking() on r.OrderId equals o.Id
        join m in context.StoreMembers.IgnoreQueryFilters().AsNoTracking() on p.AssignedToMemberId equals m.Id
        join u in context.Users.IgnoreQueryFilters().AsNoTracking() on m.UserId equals u.Id
        where p.StoreId == viewer.StoreId && (!viewer.OwnOnly || m.UserId == viewer.UserId)
        select new Row
        {
            Pickup = p,
            Return = r,
            OrderNumber = o.OrderNumber,
            CustomerName = o.CustomerNameSnapshot,
            StaffName = u.FullName,
            ItemCount = context.SalesReturnItems.Count(i => i.SalesReturnId == r.Id),
            IsExchange = context.SalesExchanges.Any(e => e.SalesReturnId == r.Id),
        };

    // The return's address snapshot; an attempt only exists for a STAFF_PICKUP return, whose snapshot is complete. If
    // the store later switched to drop-off, the cancelled attempt keeps empty contact fields.
    private static ReturnPickupListItem ListItem(Row x) => new(x.Pickup.Id, x.Return.Id, x.Return.ReturnNumber, x.OrderNumber,
        EnumText.Format(x.Pickup.Status), x.CustomerName, x.Return.PickupRecipientName ?? "", x.Return.PickupRecipientPhone ?? "",
        x.Return.PickupAddressLine ?? "", x.Return.PickupWard, x.Return.PickupDistrict, x.Return.PickupProvince ?? "",
        x.Pickup.ScheduledAt, x.ItemCount, x.StaffName, x.Pickup.CreatedAt, x.IsExchange ? "EXCHANGE" : "RETURN");

    private async Task<Viewer> ViewerAsync(CancellationToken token)
    {
        var user = currentUser.UserId ?? throw new AuthenticationFailedException("Authentication is required.");
        var ownOnly = currentUser.Role switch
        {
            "DELIVERY_STAFF" => true,
            "ADMIN" or "STORE_OWNER" or "SALES_STAFF" => false,
            _ => throw new ForbiddenException(),
        };
        return new Viewer(user, await ActiveStore.GetIdAsync(context, token), ownOnly);
    }
}
