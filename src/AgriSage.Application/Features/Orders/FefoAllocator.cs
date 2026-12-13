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

// Whole packages follow FEFO. Loose sales take urgent eligible lots (within 30 days) first, opening their packages
// when needed, then existing loose stock in FEFO order, and only then open packages in FEFO order. Opening is automatic
// (owner decision 2026-12-11): the reservation opens the packages it needs. Callers supply only eligible lots.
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

        // Loose quantity taken from a lot; beyond its loose stock, whole packages are opened (rounded up).
        long TakeLoose(FefoLot lot, long need, bool open)
        {
            var take = Math.Min(need, Math.Min(left[lot.LotId], looseLeft[lot.LotId] + (open ? wholeLeft[lot.LotId] : 0)));
            if (take <= 0) return 0;
            var opened = Math.Max(0, take - looseLeft[lot.LotId]);
            if (opened > 0)
            {
                opened = (opened + lot.PackagingConversion - 1) / lot.PackagingConversion * lot.PackagingConversion;
                wholeLeft[lot.LotId] -= opened;
                looseLeft[lot.LotId] += opened;
            }
            looseLeft[lot.LotId] -= take;
            return take;
        }

        var result = new List<FefoAllocation>(demands.Count);
        // Protect cartons sold whole in this cart before planning loose sales.
        foreach (var demand in demands.OrderByDescending(d => ordered.Any(l => l.StoreProductId == d.StoreProductId
                     && l.RequiresPackaging && d.ProductPackagingId == l.TrackedPackagingId
                     && d.ConversionToBase == l.PackagingConversion)))
        {
            var need = demand.BaseQuantity;
            var picks = new List<FefoPick>();
            var mine = ordered.Where(l => l.StoreProductId == demand.StoreProductId).ToList();
            bool IsWhole(FefoLot lot) => lot.RequiresPackaging && demand.ProductPackagingId == lot.TrackedPackagingId
                && demand.ConversionToBase == lot.PackagingConversion;
            bool IsLoose(FefoLot lot) => lot.RequiresPackaging && !IsWhole(lot) && demand.ConversionToBase == 1;
            void Add(FefoLot lot, long take)
            {
                var at = picks.FindIndex(p => p.LotId == lot.LotId);
                if (at < 0) picks.Add(new FefoPick(lot.LotId, take));
                else picks[at] = new FefoPick(lot.LotId, picks[at].BaseQuantity + take);
                left[lot.LotId] -= take;
                need -= take;
            }

            foreach (var lot in mine)
            {
                if (need == 0) break;
                if (lot.RequiresPackaging && !IsWhole(lot) && !IsLoose(lot)) continue;
                long take;
                if (IsLoose(lot)) take = TakeLoose(lot, need, StockPickingPolicy.IsUrgent(lot.ExpiryDate, today));
                else if (IsWhole(lot))
                {
                    take = Math.Min(need, Math.Min(left[lot.LotId], wholeLeft[lot.LotId]));
                    take -= take % lot.PackagingConversion;
                    if (take > 0) wholeLeft[lot.LotId] -= take;
                }
                else take = Math.Min(need, left[lot.LotId]);
                if (take > 0) Add(lot, take);
            }

            // Still short of loose stock: open packages in FEFO order.
            foreach (var lot in mine)
            {
                if (need == 0) break;
                if (!IsLoose(lot)) continue;
                var take = TakeLoose(lot, need, open: true);
                if (take > 0) Add(lot, take);
            }

            result.Add(new FefoAllocation(demand.OrderItemId, picks, need));
        }

        var byItem = result.ToDictionary(a => a.OrderItemId);
        return demands.Select(d => byItem[d.OrderItemId]).ToList();
    }
}
