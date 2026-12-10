using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Inventory.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Inventory;

public sealed record InventoryQuantityMetadata(string BaseUnit, StockDisplayPackaging? DisplayPackaging,
    StockPackagingSummary? Packaging);

// Display-only projections; all quantities remain in the original base units.
public static class InventoryQuantityReadModel
{
    // Catalog/configuration screens need packaging metadata without reading physical stock or a business date.
    public static async Task<IReadOnlyDictionary<Guid, StockDisplayPackaging?>> LoadDisplayAsync(
        IAgriSageDbContext context, IReadOnlyCollection<Guid> ids, CancellationToken token)
    {
        var products = await context.StoreProducts.AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new {
                p.Id,
                Unit = p.Product.Packagings.Where(u => u.IsBaseUnit).Select(u => u.Unit.Code).FirstOrDefault() ?? "",
                BaseName = p.Product.Packagings.Where(u => u.IsBaseUnit).Select(u => u.PackagingName).FirstOrDefault(),
                Levels = p.Product.Packagings.Where(u => u.Status == "ACTIVE" && (u.IsBaseUnit || u.IsSaleUnit || u.IsPurchaseUnit))
                    .Select(u => new { u.Unit.Code, u.ConversionToBase, u.PackagingName, u.IsBaseUnit, u.IsSaleUnit }).ToList()
            }).ToListAsync(token);
        return products.ToDictionary(p => p.Id, p => {
            var measured = InventoryDisplayUnits.MeasuredUnits.Contains(p.Unit);
            var chosen = measured
                ? p.Levels.Where(l => !l.IsBaseUnit && !InventoryDisplayUnits.MeasuredUnits.Contains(l.Code))
                    .OrderByDescending(l => l.IsSaleUnit).ThenBy(l => l.ConversionToBase).FirstOrDefault()
                : p.Levels.OrderByDescending(l => l.ConversionToBase).FirstOrDefault();
            return chosen is null ? null : new StockDisplayPackaging(chosen.Code, chosen.ConversionToBase,
                p.Levels.OrderBy(l => l.ConversionToBase).Select(l => new StockPackagingLevel(l.Code, l.ConversionToBase, l.PackagingName)).ToArray(), p.BaseName);
        });
    }

    public static async Task<IReadOnlyDictionary<Guid, InventoryQuantityMetadata>> LoadAsync(
        IAgriSageDbContext context, IReadOnlyCollection<Guid> ids, DateOnly today, CancellationToken token)
    {
        var products = await context.StoreProducts.AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new {
                p.Id,
                Unit = p.Product.Packagings.Where(u => u.IsBaseUnit).Select(u => u.Unit.Code).FirstOrDefault() ?? "",
                BaseName = p.Product.Packagings.Where(u => u.IsBaseUnit).Select(u => u.PackagingName).FirstOrDefault(),
                Levels = p.Product.Packagings.Where(u => u.Status == "ACTIVE" && (u.IsBaseUnit || u.IsSaleUnit || u.IsPurchaseUnit))
                    .OrderBy(u => u.ConversionToBase).ThenBy(u => u.Id)
                    .Select(u => new StockPackagingLevel(u.Unit.Code, u.ConversionToBase, u.PackagingName)).ToList(),
                Pack = p.Product.Packagings.Where(u => !u.IsBaseUnit && u.Status == "ACTIVE"
                        && (u.IsSaleUnit || u.IsPurchaseUnit) && !InventoryDisplayUnits.MeasuredUnits.Contains(u.Unit.Code))
                    .OrderByDescending(u => u.IsSaleUnit).ThenBy(u => u.ConversionToBase).ThenBy(u => u.Id)
                    .Select(u => new { u.Id, u.ConversionToBase, Unit = u.Unit.Code }).FirstOrDefault()
            }).ToListAsync(token);
        var confirmedProducts = await context.InventoryLots.AsNoTracking()
            .Where(l => ids.Contains(l.StoreProductId) && l.Balance.WholePackageCount != null)
            .Select(l => l.StoreProductId).Distinct().ToListAsync(token);
        var tracked = products.Where(p => (InventoryDisplayUnits.MeasuredUnits.Contains(p.Unit) || confirmedProducts.Contains(p.Id))
                && p.Pack?.ConversionToBase > 1)
            .Select(p => p.Id).ToArray();
        var lots = await context.InventoryLots.AsNoTracking().Where(l => tracked.Contains(l.StoreProductId))
            .Select(l => new { l.StoreProductId, l.Status, l.ExpiryDate, l.Balance.QuantityOnHand, l.Balance.QuantityReserved,
                l.Balance.StockPackagingId, l.Balance.StockPackagingConversion, l.Balance.WholePackageCount,
                l.Balance.LooseBaseQuantity, l.Balance.WholeReservedBaseQuantity }).ToListAsync(token);
        var groups = lots.ToLookup(l => l.StoreProductId);
        return products.ToDictionary(p => p.Id, p => {
            var measured = InventoryDisplayUnits.MeasuredUnits.Contains(p.Unit);
            var largest = p.Levels.OrderByDescending(level => level.ConversionToBase).FirstOrDefault();
            var display = measured
                ? p.Pack is null ? null : new StockDisplayPackaging(p.Pack.Unit, p.Pack.ConversionToBase, p.Levels, p.BaseName)
                : largest is null ? null : new StockDisplayPackaging(largest.UnitCode, largest.ConversionToBase, p.Levels, p.BaseName);
            if (!tracked.Contains(p.Id)) return new InventoryQuantityMetadata(p.Unit, display, null);
            var ours = groups[p.Id].ToArray();
            var known = ours.Where(l => l.StockPackagingId == p.Pack!.Id && l.StockPackagingConversion == p.Pack.ConversionToBase
                && l.WholePackageCount.HasValue && l.LooseBaseQuantity.HasValue).ToArray();
            var unknown = ours.Sum(l => l.QuantityOnHand) - known.Sum(l => l.QuantityOnHand);
            var confirmed = unknown == 0 && ours.All(l => l.QuantityOnHand == 0 || known.Contains(l));
            var eligible = known.Where(l => l.Status == InventoryLotStatus.Active && (l.ExpiryDate == null || l.ExpiryDate >= today)).ToArray();
            var conversion = p.Pack!.ConversionToBase;
            return new InventoryQuantityMetadata(p.Unit, display, new(confirmed,
                confirmed ? known.Sum(l => l.WholePackageCount!.Value) : null,
                confirmed ? eligible.Sum(l => (l.WholePackageCount!.Value * conversion - l.WholeReservedBaseQuantity) / conversion) : null,
                confirmed ? known.Sum(l => l.LooseBaseQuantity!.Value) : null,
                confirmed ? eligible.Sum(l => l.LooseBaseQuantity!.Value - (l.QuantityReserved - l.WholeReservedBaseQuantity)) : null,
                unknown,
                confirmed ? known.Sum(l => l.WholeReservedBaseQuantity / conversion) : null,
                confirmed ? known.Sum(l => l.QuantityReserved - l.WholeReservedBaseQuantity) : null,
                confirmed ? known.Sum(l => l.WholePackageCount!.Value - l.WholeReservedBaseQuantity / conversion) : null,
                confirmed ? known.Sum(l => l.LooseBaseQuantity!.Value - (l.QuantityReserved - l.WholeReservedBaseQuantity)) : null));
        });
    }

    public static async Task<IReadOnlyDictionary<Guid, InventoryQuantityMetadata>> LoadForLotsAsync(
        IAgriSageDbContext context, IReadOnlyCollection<Guid> lotIds, DateOnly today, CancellationToken token)
    {
        var lots = await context.InventoryLots.AsNoTracking().Where(l => lotIds.Contains(l.Id))
            .Select(l => new { l.Id, l.StoreProductId }).ToListAsync(token);
        var metadata = await LoadAsync(context, lots.Select(l => l.StoreProductId).Distinct().ToArray(), today, token);
        return lots.Where(l => metadata.ContainsKey(l.StoreProductId)).ToDictionary(l => l.Id, l => metadata[l.StoreProductId]);
    }
}
