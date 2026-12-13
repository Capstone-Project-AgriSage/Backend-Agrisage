using AgriSage.Application.Common;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Inventory;
using AgriSage.Application.Features.Products.Dtos.Responses;
using AgriSage.Application.Features.Products.Interfaces;
using AgriSage.Domain.Features.Inventory.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Orders;

public sealed record CounterSalePackagingStock(Guid ProductPackagingId, long AvailableQuantity, bool HasUnconfirmedLots);
public sealed record CounterSaleProductResponse(PublicProductResponse Product, IReadOnlyList<CounterSalePackagingStock> Stock);

public sealed class CounterSaleProductService(IAgriSageDbContext context, ICatalogService catalog, IDateTimeProvider clock)
{
    public async Task<CounterSaleProductResponse> GetAsync(Guid id, CancellationToken token)
    {
        await using var read = await context.BeginSnapshotReadAsync(token);
        // Catalog enforces active-store ownership, active product and sellable status before stock is queried.
        var product = await catalog.GetProductAsync(id, token);
        var today = BusinessCalendar.Today(clock.UtcNow);
        var lots = await context.InventoryLots.AsNoTracking().Include(l => l.Balance)
            .Where(l => l.StoreProductId == product.Id && l.Status == InventoryLotStatus.Active
                && (l.ExpiryDate == null || l.ExpiryDate >= today)
                && l.Balance.QuantityOnHand > l.Balance.QuantityReserved)
            .ToListAsync(token);
        var modes = await LotPackagingPolicy.LoadAsync(context, [product.Id], token);
        var candidates = lots.Select(l => FefoProposals.PackagingLot(l, modes)).ToList();
        var unconfirmed = candidates.Any(l => l.RequiresPackaging && l.WholeAvailableBaseQuantity is null);
        var stock = product.Packagings.Select(pack => {
            // Each packaging is an alternative: never consume one option's stock while calculating another.
            // Reuse FEFO, including urgent whole-package priority for loose sales, instead of a second stock policy.
            var demand = new FefoDemand(pack.Id, product.Id, long.MaxValue, pack.Id, pack.ConversionToBase);
            var allocation = FefoAllocator.Allocate([demand], candidates, today).Single();
            var available = allocation.Picks.Sum(p => p.BaseQuantity);
            return new CounterSalePackagingStock(pack.Id, available / pack.ConversionToBase, unconfirmed);
        }).ToList();
        await read.CommitAsync(token);
        return new(product, stock);
    }
}
