using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Deliveries.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Reports;

// Physical issue and revenue recognition have different times for new deliveries. Historical postings stay unchanged.
internal static class RecognizedSales
{
    internal sealed class Line
    {
        public Guid PostingId { get; init; }
        public Guid OrderId { get; init; }
        public Guid InventoryLotId { get; init; }
        public DateTimeOffset At { get; init; }
        public long Quantity { get; init; }
        public decimal Cost { get; init; }
    }

    internal static IQueryable<Line> Query(IAgriSageDbContext db, Guid store)
    {
        var historical = from m in db.StockMovements.AsNoTracking()
            join i in db.StockMovementItems on m.Id equals i.StockMovementId
            where m.StoreId == store && m.MovementType == StockMovementType.Sale && m.Status == StockMovementStatus.Posted
                && m.OrderId != null && !db.Deliveries.Any(d => d.IssueStockMovementId == m.Id)
            select new Line { PostingId = m.Id, OrderId = m.OrderId!.Value, InventoryLotId = i.InventoryLotId,
                At = m.PostedAt!.Value, Quantity = -i.QuantityDeltaBase, Cost = i.TotalCostSnapshot };
        var delivered = from d in db.Deliveries.AsNoTracking()
            join a in db.DeliveryAttempts on d.Id equals a.DeliveryId
            join i in db.DeliveryAttemptItems on a.Id equals i.DeliveryAttemptId
            join lot in db.DeliveryItemLotAllocations on i.DeliveryItemLotAllocationId equals lot.Id
            where d.StoreId == store && d.IssueStockMovementId != null && a.CompletedAt != null
                && (a.Status == DeliveryAttemptStatus.Success || a.Status == DeliveryAttemptStatus.PartialSuccess)
                && i.DeliveredBaseQuantity > 0
            select new Line { PostingId = a.Id, OrderId = d.OrderId, InventoryLotId = lot.InventoryLotId,
                At = a.CompletedAt!.Value, Quantity = i.DeliveredBaseQuantity,
                Cost = i.DeliveredBaseQuantity * db.StockMovementItems.Where(s => s.StockMovementId == d.IssueStockMovementId
                        && s.InventoryLotId == lot.InventoryLotId).Sum(s => s.TotalCostSnapshot)
                    / db.StockMovementItems.Where(s => s.StockMovementId == d.IssueStockMovementId
                        && s.InventoryLotId == lot.InventoryLotId).Sum(s => -s.QuantityDeltaBase) };
        return historical.Concat(delivered);
    }
}
