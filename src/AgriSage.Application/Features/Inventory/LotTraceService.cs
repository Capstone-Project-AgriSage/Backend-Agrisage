using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Permissions;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Returns.Enums;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Inventory;

// HoldingOnly: only the orders whose customer still has goods of the lot (whom to call when the lot is recalled).
public sealed record LotTraceRequest : PaginationRequest
{
    public bool HoldingOnly { get; init; }
}

public sealed class LotTraceRequestValidator : AbstractValidator<LotTraceRequest>
{
    public LotTraceRequestValidator() => Include(new Common.Validators.PaginationRequestValidator());
}

// All quantities are base units. OnHand = Received - Issued + Restocked + Adjusted + Unrecorded: Unrecorded is stock the lot
// holds without a movement (opening stock entered before the ledger); 0 for a lot received through goods receipts.
// WithCustomers = Issued - Restocked - WrittenOffReturns - InDelivery.
public sealed record LotTraceTotals(long Received, long Issued, long Restocked, long WrittenOffReturns, long InDelivery,
    long WithCustomers, long Adjusted, long Unrecorded, long OnHand, int OrderCount, int HoldingOrderCount);

// Quantity: what this receipt left in the lot, after a cancelled receipt or goods sent back to the supplier.
public sealed record LotTraceReceipt(Guid ReceiptId, string ReceiptNumber, string Status, DateTimeOffset ReceivedAt,
    string? SupplierInvoiceNumber, Guid SupplierId, string SupplierName, string? SupplierPhone, long Quantity);

public sealed record LotTraceOrder(Guid OrderId, string OrderNumber, string OrderStatus, string CustomerType,
    Guid? FarmerProfileId, string CustomerName, string? CustomerPhone, DateTimeOffset LastIssuedAt,
    long Issued, long Returned, long InDelivery, long WithCustomer);

public sealed record LotTraceResponse(InventoryLotResponse Lot, string BaseUnit, LotTraceTotals Totals,
    IReadOnlyList<LotTraceReceipt> Receipts, PagedResult<LotTraceOrder> Orders);

// Where a lot came from and who has it now, read from the posted stock ledger (FLOW_4 §3.1). It writes nothing.
public sealed class LotTraceService(IAgriSageDbContext context, IInventoryService inventory, IPermissionEvaluator permissions)
{
    private sealed record OrderQuantities(Guid OrderId, DateTimeOffset LastIssuedAt, long Issued, long Restocked, long WrittenOff,
        long InDelivery)
    {
        public long WithCustomer => Issued - Restocked - WrittenOff - InDelivery;
    }

    public async Task<LotTraceResponse> GetAsync(Guid lotId, LotTraceRequest request, CancellationToken token)
    {
        // The answer names customers and their phone numbers, so reading stock alone is not enough.
        if (!await permissions.HasAsync("ORDERS.READ", token)) throw new ForbiddenException("Permission ORDERS.READ is required.");
        var lot = await inventory.GetLotAsync(lotId, token); // 404 for a lot of another store
        var baseUnit = await context.InventoryLots.AsNoTracking().Where(l => l.Id == lotId)
            .Select(l => l.StoreProduct.Product.Packagings.Where(p => p.IsBaseUnit).Select(p => p.Unit.Code).FirstOrDefault())
            .FirstOrDefaultAsync(token) ?? "";

        // A reversed movement and its reversal are both in the ledger and cancel out.
        var ledger = from item in context.StockMovementItems.AsNoTracking()
                     join movement in context.StockMovements.AsNoTracking() on item.StockMovementId equals movement.Id
                     where item.InventoryLotId == lotId
                         && (movement.Status == StockMovementStatus.Posted || movement.Status == StockMovementStatus.Reversed)
                     select new
                     {
                         movement.OrderId, movement.GoodsReceiptId, Quantity = item.QuantityDeltaBase,
                         At = movement.PostedAt ?? movement.OccurredAt,
                     };

        var received = await ledger.Where(l => l.GoodsReceiptId != null).GroupBy(l => l.GoodsReceiptId!.Value)
            .Select(g => new { ReceiptId = g.Key, Quantity = g.Sum(l => l.Quantity) }).ToDictionaryAsync(g => g.ReceiptId, g => g.Quantity, token);
        var adjusted = await ledger.Where(l => l.GoodsReceiptId == null && l.OrderId == null).SumAsync(l => l.Quantity, token);
        var orders = await OrdersAsync(ledger.Where(l => l.OrderId != null)
            .Select(l => new OrderLine(l.OrderId!.Value, l.Quantity, l.At)), lotId, token);

        var receiptIds = received.Keys.ToArray();
        var receipts = await context.GoodsReceipts.AsNoTracking().IgnoreQueryFilters().Where(r => receiptIds.Contains(r.Id))
            .OrderByDescending(r => r.ReceivedAt).ThenBy(r => r.Id)
            .Select(r => new
            {
                r.Id, r.ReceiptNumber, r.Status, r.ReceivedAt, r.SupplierInvoiceNumber, r.SupplierId,
                SupplierName = r.Supplier.Name, SupplierPhone = r.Supplier.PhoneNumber,
            }).ToListAsync(token);

        var shown = orders.Where(o => !request.HoldingOnly || o.WithCustomer > 0)
            .OrderByDescending(o => o.LastIssuedAt).ThenBy(o => o.OrderId).ToList();
        var page = shown.Skip(request.Skip).Take(request.PageSize).ToList();
        var orderIds = page.Select(o => o.OrderId).ToArray();
        var details = await context.Orders.AsNoTracking().IgnoreQueryFilters().Where(o => orderIds.Contains(o.Id))
            .Select(o => new { o.Id, o.OrderNumber, o.Status, o.CustomerType, o.FarmerProfileId, o.CustomerNameSnapshot, o.CustomerPhoneSnapshot })
            .ToDictionaryAsync(o => o.Id, token);

        var issued = orders.Sum(o => o.Issued);
        var restocked = orders.Sum(o => o.Restocked);
        var totals = new LotTraceTotals(received.Values.Sum(), issued, restocked, orders.Sum(o => o.WrittenOff),
            orders.Sum(o => o.InDelivery), orders.Sum(o => o.WithCustomer), adjusted,
            lot.QuantityOnHand - (received.Values.Sum() - issued + restocked + adjusted), lot.QuantityOnHand,
            orders.Count, orders.Count(o => o.WithCustomer > 0));
        return new(lot, baseUnit, totals,
            receipts.Select(r => new LotTraceReceipt(r.Id, r.ReceiptNumber, EnumText.Format(r.Status), r.ReceivedAt,
                r.SupplierInvoiceNumber, r.SupplierId, r.SupplierName, r.SupplierPhone, received[r.Id])).ToList(),
            new PagedResult<LotTraceOrder>(page.Select(o =>
            {
                var d = details[o.OrderId];
                return new LotTraceOrder(d.Id, d.OrderNumber, EnumText.Format(d.Status), EnumText.Format(d.CustomerType),
                    d.FarmerProfileId, d.CustomerNameSnapshot, d.CustomerPhoneSnapshot, o.LastIssuedAt,
                    o.Issued, o.Restocked + o.WrittenOff, o.InDelivery, o.WithCustomer);
            }).ToList(), request.Page, request.PageSize, shown.Count));
    }

    private sealed record OrderLine(Guid OrderId, long Quantity, DateTimeOffset At);

    // One small row per order that ever took goods of the lot.
    private async Task<List<OrderQuantities>> OrdersAsync(IQueryable<OrderLine> lines, Guid lotId, CancellationToken token)
    {
        var moved = await lines.ToListAsync(token);

        // Goods the store took back but did not put into stock again (its own fault) have no movement.
        var writtenOff = await (from item in context.SalesReturnItems.AsNoTracking()
                                join r in context.SalesReturns.AsNoTracking() on item.SalesReturnId equals r.Id
                                where item.InventoryLotId == lotId && item.InventoryDisposition == InventoryDisposition.WriteOff
                                    && r.Status != SalesReturnStatus.Cancelled && r.Status != SalesReturnStatus.Rejected
                                group item.ReturnedBaseQuantity by r.OrderId into g
                                select new { OrderId = g.Key, Quantity = g.Sum() }).ToDictionaryAsync(g => g.OrderId, g => g.Quantity, token);

        // The SALE movement is posted when the driver leaves; what is still undelivered is on the truck, not with the customer.
        var inDelivery = await (from allocation in context.DeliveryItemLotAllocations.AsNoTracking()
                                join item in context.DeliveryItems.AsNoTracking() on allocation.DeliveryItemId equals item.Id
                                join delivery in context.Deliveries.AsNoTracking() on item.DeliveryId equals delivery.Id
                                where allocation.InventoryLotId == lotId && delivery.IssueStockMovementId != null
                                    && delivery.StockReturnedAt == null
                                group allocation.AllocatedBaseQuantity - allocation.DeliveredBaseQuantity - allocation.ReleasedBaseQuantity
                                    by delivery.OrderId into g
                                select new { OrderId = g.Key, Quantity = g.Sum() }).ToDictionaryAsync(g => g.OrderId, g => g.Quantity, token);

        return moved.GroupBy(l => l.OrderId).Select(g => new OrderQuantities(g.Key,
            g.Where(l => l.Quantity < 0).Select(l => l.At).DefaultIfEmpty(g.Max(l => l.At)).Max(),
            -g.Where(l => l.Quantity < 0).Sum(l => l.Quantity), g.Where(l => l.Quantity > 0).Sum(l => l.Quantity),
            writtenOff.GetValueOrDefault(g.Key), inDelivery.GetValueOrDefault(g.Key))).ToList();
    }
}
