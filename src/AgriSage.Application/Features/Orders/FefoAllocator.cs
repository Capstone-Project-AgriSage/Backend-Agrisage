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

// First Expired, First Out (decision D6): earliest expiry first, lots without expiry last, then the oldest lot (creation
// time, then id). Demands of the same product share the available quantity in the order given. A pure function: the
// caller decides what a shortage means (confirmation reserves nothing when any line is short).
public static class FefoAllocator
{
    public static IReadOnlyList<FefoAllocation> Allocate(IReadOnlyList<FefoDemand> demands, IReadOnlyList<FefoLot> lots)
    {
        var ordered = lots
            .Where(l => l.AvailableBaseQuantity > 0)
            .OrderBy(l => l.ExpiryDate is null ? 1 : 0)
            .ThenBy(l => l.ExpiryDate)
            .ThenBy(l => l.CreatedAt)
            .ThenBy(l => l.LotId)
            .ToList();
        var left = ordered.ToDictionary(l => l.LotId, l => l.AvailableBaseQuantity);
        var wholeLeft = ordered.ToDictionary(l => l.LotId, l => l.WholeAvailableBaseQuantity ?? 0);
        var looseLeft = ordered.ToDictionary(l => l.LotId, l => l.LooseAvailableBaseQuantity ?? 0);

        var result = new List<FefoAllocation>(demands.Count);
        foreach (var demand in demands)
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
                    continue;
                }

                picks.Add(new FefoPick(lot.LotId, take));
                left[lot.LotId] -= take;
                if (lot.RequiresPackaging)
                {
                    if (whole) wholeLeft[lot.LotId] -= take; else looseLeft[lot.LotId] -= take;
                }
                need -= take;
            }

            result.Add(new FefoAllocation(demand.OrderItemId, picks, need));
        }

        return result;
    }
}
