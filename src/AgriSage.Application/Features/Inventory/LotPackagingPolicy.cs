using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;

namespace AgriSage.Application.Features.Inventory;

public sealed record LotPackagingMode(Guid StoreProductId, Guid PackagingId, long Conversion, string UnitCode, string BaseUnit);

public static class LotPackagingPolicy
{
    public static readonly Expression<Func<InventoryLot, bool>> SaleEligibility = l =>
        (!l.StoreProduct.Product.Packagings.Any(p => p.IsBaseUnit && InventoryDisplayUnits.MeasuredUnits.Contains(p.Unit.Code))
         || !l.StoreProduct.Product.Packagings.Any(p => !p.IsBaseUnit && p.Status == "ACTIVE" && (p.IsSaleUnit || p.IsPurchaseUnit)
             && !InventoryDisplayUnits.MeasuredUnits.Contains(p.Unit.Code)))
        ? l.Balance.WholePackageCount == null || l.Balance.StockPackagingId != null
        : l.Balance.WholePackageCount != null && l.Balance.LooseBaseQuantity != null
          && l.Balance.StockPackagingId == l.StoreProduct.Product.Packagings
              .Where(p => !p.IsBaseUnit && p.Status == "ACTIVE" && (p.IsSaleUnit || p.IsPurchaseUnit)
                  && !InventoryDisplayUnits.MeasuredUnits.Contains(p.Unit.Code))
              .OrderByDescending(p => p.IsSaleUnit).ThenBy(p => p.ConversionToBase).ThenBy(p => p.Id)
              .Select(p => (Guid?)p.Id).FirstOrDefault();

    public static async Task<IReadOnlyDictionary<Guid, LotPackagingMode>> LoadAsync(
        IAgriSageDbContext context, IReadOnlyCollection<Guid> productIds, CancellationToken token)
    {
        var rows = await context.StoreProducts.AsNoTracking().Where(p => productIds.Contains(p.Id))
            .Select(p => new {
                p.Id,
                BaseUnit = p.Product.Packagings.Where(u => u.IsBaseUnit).Select(u => u.Unit.Code).FirstOrDefault() ?? "",
                Packaging = p.Product.Packagings.Where(u => !u.IsBaseUnit && u.Status == "ACTIVE"
                        && (u.IsSaleUnit || u.IsPurchaseUnit) && !InventoryDisplayUnits.MeasuredUnits.Contains(u.Unit.Code))
                    .OrderByDescending(u => u.IsSaleUnit).ThenBy(u => u.ConversionToBase).ThenBy(u => u.Id)
                    .Select(u => new { u.Id, u.ConversionToBase, Unit = u.Unit.Code }).FirstOrDefault()
            }).ToListAsync(token);
        // Counted goods opt into physical carton tracking once their packaging has been confirmed.
        var confirmedProducts = await context.InventoryLots.AsNoTracking()
            .Where(l => productIds.Contains(l.StoreProductId) && l.Balance.WholePackageCount != null)
            .Select(l => l.StoreProductId).Distinct().ToListAsync(token);
        return rows.Where(p => (InventoryDisplayUnits.MeasuredUnits.Contains(p.BaseUnit) || confirmedProducts.Contains(p.Id))
                && p.Packaging?.ConversionToBase > 1)
            .ToDictionary(p => p.Id, p => new LotPackagingMode(p.Id, p.Packaging!.Id, p.Packaging.ConversionToBase, p.Packaging.Unit, p.BaseUnit));
    }

    public static bool Confirmed(InventoryLot lot, LotPackagingMode mode) =>
        lot.Balance.PackagingConfirmed && lot.Balance.StockPackagingId == mode.PackagingId
        && lot.Balance.StockPackagingConversion == mode.Conversion;

    public static InventoryPackagingKind Kind(InventoryLot lot, Guid packagingId, long conversion,
        IReadOnlyDictionary<Guid, LotPackagingMode> modes)
    {
        if (!modes.TryGetValue(lot.StoreProductId, out var mode))
        {
            if (lot.Balance.PackagingConfirmed)
                throw new BusinessRuleException("Quy cách quản lý lô đã thay đổi; cần đối chiếu đóng gói trước khi bán.");
            return InventoryPackagingKind.Base;
        }
        if (!Confirmed(lot, mode)) throw new BusinessRuleException($"Lô {lot.LotNumber} chưa xác nhận đóng gói. Hãy đối chiếu bao nguyên và hàng lẻ trước khi bán.");
        if (packagingId == mode.PackagingId && conversion == mode.Conversion) return InventoryPackagingKind.Whole;
        if (conversion == 1) return InventoryPackagingKind.Loose;
        throw new BusinessRuleException("Quy cách bán không khớp quy cách bao đã xác nhận hoặc đơn vị hàng lẻ của lô.");
    }

    public static long Available(InventoryLot lot, InventoryPackagingKind kind) => kind switch
    {
        InventoryPackagingKind.Whole => lot.Balance.AvailableWholeBaseQuantity,
        // Loose sales open whole packages automatically, so all unreserved whole stock can also be sold loose.
        InventoryPackagingKind.Loose => lot.Balance.AvailableLooseBaseQuantity + lot.Balance.AvailableWholeBaseQuantity,
        _ => lot.Balance.AvailableQuantity
    };
}
