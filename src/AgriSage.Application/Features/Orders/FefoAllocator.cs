using AgriSage.Application.Features.Inventory;

namespace AgriSage.Application.Features.Orders;

// A lot that can be sold: eligible (ACTIVE, not expired) with available base quantity.
public sealed record FefoLot(Guid LotId, Guid StoreProductId, DateOnly? ExpiryDate, DateTimeOffset CreatedAt, long AvailableBaseQuantity,
    Guid? TrackedPackagingId = null, long PackagingConversion = 1, long? WholeAvailableBaseQuantity = null,
    long? LooseAvailableBaseQuantity = null, bool RequiresPackaging = false);

public sealed record FefoDemand(Guid OrderItemId, Guid StoreProductId, long BaseQuantity,
    Guid? ProductPackagingId = null, long ConversionToBase = 1);

public readonly record struct FefoPick(Guid LotId, long BaseQuantity);

// Picks cover the demand fully when ShortageBaseQuantity is 0; otherwise they are what could be covered.
public sealed record FefoAllocation(Guid OrderItemId, IReadOnlyList<FefoPick> Picks, long ShortageBaseQuantity);

// Whole packages follow FEFO. Loose sales prioritize urgent eligible lots (within 30 days),
// then existing loose stock in FEFO order. An urgent unopened package reports a shortage
// so staff can confirm opening it before the sale. Callers supply only eligible lots.
public static class FefoAllocator
{
    public static IReadOnlyList<FefoAllocation> Allocate(IReadOnlyList<FefoDemand> demands, IReadOnlyList<FefoLot> lots, DateOnly today)
    {
        var ordered = lots
            .Where(l => l.AvailableBaseQuantity > 0 && (l.ExpiryDate == null || l.ExpiryDate >= today))
            .OrderBy(l => l.ExpiryDate is null ? 1 : 0)
            .ThenBy(l => l.ExpiryDate)
            .ThenBy(l => l.CreatedAt)
            .ThenBy(l => l.LotId)
            .ToList();
        var left = ordered.ToDictionary(l => l.LotId, l => l.AvailableBaseQuantity);
        var wholeLeft = ordered.ToDictionary(l => l.LotId, l => l.WholeAvailableBaseQuantity ?? 0);
        var looseLeft = ordered.ToDictionary(l => l.LotId, l => l.LooseAvailableBaseQuantity ?? 0);

        var result = new List<FefoAllocation>(demands.Count);
        // Protect cartons sold whole in this cart before planning loose sales.
        foreach (var demand in demands.OrderByDescending(d => ordered.Any(l => l.StoreProductId == d.StoreProductId
                     && l.RequiresPackaging && d.ProductPackagingId == l.TrackedPackagingId
                     && d.ConversionToBase == l.PackagingConversion)))
        {
            var need = demand.BaseQuantity;
            var picks = new List<FefoPick>();

            foreach (var lot in ordered.Where(l => l.StoreProductId == demand.StoreProductId))
            {
                if (need == 0)
                {
                    break;
                }

                var whole = lot.RequiresPackaging && demand.ProductPackagingId == lot.TrackedPackagingId
                    && demand.ConversionToBase == lot.PackagingConversion;
                if (lot.RequiresPackaging && !whole && demand.ConversionToBase != 1) continue;
                var capacity = lot.RequiresPackaging ? whole ? wholeLeft[lot.LotId] : looseLeft[lot.LotId] : left[lot.LotId];
                var take = Math.Min(need, Math.Min(left[lot.LotId], capacity));
                if (whole) take -= take % lot.PackagingConversion;
                if (take <= 0)
                {
                    if (lot.RequiresPackaging && !whole && wholeLeft[lot.LotId] > 0
                        && StockPickingPolicy.IsUrgent(lot.ExpiryDate, today)) break;
                    continue;
                }

                picks.Add(new FefoPick(lot.LotId, take));
                left[lot.LotId] -= take;
                if (lot.RequiresPackaging)
                {
                    if (whole) wholeLeft[lot.LotId] -= take; else looseLeft[lot.LotId] -= take;
                }
                need -= take;
                // Only near-expiry packages take priority over existing loose stock in later lots.
                if (need > 0 && lot.RequiresPackaging && !whole && wholeLeft[lot.LotId] > 0
                    && StockPickingPolicy.IsUrgent(lot.ExpiryDate, today)) break;
            }

            result.Add(new FefoAllocation(demand.OrderItemId, picks, need));
        }

        var byItem = result.ToDictionary(a => a.OrderItemId);
        return demands.Select(d => byItem[d.OrderItemId]).ToList();
    }
}
