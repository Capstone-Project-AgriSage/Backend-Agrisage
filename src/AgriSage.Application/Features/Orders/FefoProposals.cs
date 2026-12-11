using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Inventory;
using AgriSage.Domain.Features.Inventory.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Orders;

// What FEFO would take from the sellable stock for some demands, read only (nothing is reserved): used by the suggestions
// route of a pending order and by the preview of the quick counter sale (task F1.7). Lots are ACTIVE, not expired, with
// available stock; `AvailableBaseQuantity` is the lot's available stock before these demands, and only lots with a
// suggested quantity are listed. The result follows the order of `demands` (RemainingBaseQuantity = the demand).
public static class FefoProposals
{
    public static async Task<IReadOnlyList<FefoItemSuggestion>> ProposeAsync(
        IAgriSageDbContext context, DateOnly today, IReadOnlyList<FefoDemand> demands, CancellationToken cancellationToken)
    {
        var productIds = demands.Select(d => d.StoreProductId).Distinct().ToList();
        var lots = await context.InventoryLots.AsNoTracking().Include(l => l.Balance)
            .Where(l => productIds.Contains(l.StoreProductId)
                && l.Status == InventoryLotStatus.Active
                && (l.ExpiryDate == null || l.ExpiryDate >= today)
                && l.Balance.QuantityOnHand - l.Balance.QuantityReserved > 0)
            .ToListAsync(cancellationToken);
        var byId = lots.ToDictionary(l => l.Id);
        var modes = await LotPackagingPolicy.LoadAsync(context, productIds, cancellationToken);

        var allocations = FefoAllocator.Allocate(
            demands,
            lots.Select(l => PackagingLot(l, modes)).ToList(), today);

        return demands.Select(demand =>
        {
            var allocation = allocations.Single(a => a.OrderItemId == demand.OrderItemId);

            return new FefoItemSuggestion(
                demand.OrderItemId,
                demand.BaseQuantity,
                demand.BaseQuantity,
                allocation.Picks.Select(p => new FefoLotSuggestion(
                    p.LotId, byId[p.LotId].LotNumber, byId[p.LotId].ExpiryDate,
                    LotPackagingPolicy.Available(byId[p.LotId], LotPackagingPolicy.Kind(byId[p.LotId], demand.ProductPackagingId ?? Guid.Empty,
                        demand.ConversionToBase, modes)), p.BaseQuantity)).ToList(),
                allocation.ShortageBaseQuantity);
        }).ToList();
    }

    internal static FefoLot PackagingLot(AgriSage.Domain.Features.Inventory.Entities.InventoryLot lot,
        IReadOnlyDictionary<Guid, LotPackagingMode> modes)
    {
        var required = modes.TryGetValue(lot.StoreProductId, out var mode);
        var confirmed = required && LotPackagingPolicy.Confirmed(lot, mode!);
        return new(lot.Id, lot.StoreProductId, lot.ExpiryDate, lot.CreatedAt, lot.Balance.AvailableQuantity,
            mode?.PackagingId, mode?.Conversion ?? 1,
            confirmed ? lot.Balance.AvailableWholeBaseQuantity : null,
            confirmed ? lot.Balance.AvailableLooseBaseQuantity : null,
            required || lot.Balance.PackagingConfirmed);
    }
}
