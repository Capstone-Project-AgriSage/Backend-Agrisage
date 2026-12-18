using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Inventory;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Orders;

// Read only. Public quantities and the purchase guards use the exact allocator used at confirmation.
public static class PurchasableStock
{
    internal static Task<List<InventoryLot>> LoadLotsAsync(IAgriSageDbContext db, IReadOnlyCollection<Guid> productIds,
        DateOnly today, CancellationToken token) =>
        db.InventoryLots.AsNoTracking().Include(l => l.Balance)
            .Where(l => productIds.Contains(l.StoreProductId) && l.Status == InventoryLotStatus.Active
                && (l.ExpiryDate == null || l.ExpiryDate >= today)
                && l.Balance.QuantityOnHand - l.Balance.QuantityReserved > 0).ToListAsync(token);

    public static async Task<Snapshot> LoadAsync(IAgriSageDbContext db, IReadOnlyCollection<Guid> productIds,
        DateOnly today, CancellationToken token)
    {
        if (productIds.Count == 0) return new Snapshot([], today);
        var lots = await LoadLotsAsync(db, productIds, today, token);
        var modes = await LotPackagingPolicy.LoadAsync(db, productIds, token);
        return new Snapshot(lots.Select(l => FefoProposals.PackagingLot(l, modes)).ToList(), today);
    }

    public sealed class Snapshot(IReadOnlyList<FefoLot> lots, DateOnly today)
    {
        public long Quantity(Guid productId, Guid? packagingId, long conversion)
        {
            if (conversion <= 0) return 0;
            var total = lots.Where(l => l.StoreProductId == productId).Sum(l => l.AvailableBaseQuantity);
            if (total <= 0) return 0;
            var allocation = FefoAllocator.Allocate([new(Guid.Empty, productId, total, packagingId, conversion)], lots, today)[0];
            return allocation.Picks.Sum(p => p.BaseQuantity) / conversion;
        }

        public IReadOnlyList<OrderStockCheck.LineStock> Check(IReadOnlyList<OrderStockCheck.Demand> demands)
        {
            var requests = demands.Select(d => new FefoDemand(Guid.NewGuid(), d.StoreProductId, d.BaseQuantity,
                d.ProductPackagingId, d.ConversionToBase)).ToList();
            var allocations = FefoAllocator.Allocate(requests, lots, today);
            var shortProducts = allocations.Select((a, i) => (a, demands[i].StoreProductId))
                .Where(x => x.a.ShortageBaseQuantity > 0).Select(x => x.StoreProductId).ToHashSet();
            return demands.Select(d =>
            {
                var quantity = Quantity(d.StoreProductId, d.ProductPackagingId, d.ConversionToBase);
                if (quantity == 0)
                    return new OrderStockCheck.LineStock(OrderStockCheck.OutOfStock, "Quy cách này hiện đã hết hàng sẵn bán.", 0);
                if (!shortProducts.Contains(d.StoreProductId))
                    return new OrderStockCheck.LineStock(OrderStockCheck.Enough, null, quantity);
                var note = demands.Count(x => x.StoreProductId == d.StoreProductId) > 1
                    ? "Các quy cách của sản phẩm này cộng lại nhiều hơn số cửa hàng còn; hãy giảm bớt."
                    : $"Cửa hàng chỉ còn đủ {quantity} {d.PackagingName}.";
                return new OrderStockCheck.LineStock(OrderStockCheck.NotEnough, note, quantity);
            }).ToList();
        }
    }
}
