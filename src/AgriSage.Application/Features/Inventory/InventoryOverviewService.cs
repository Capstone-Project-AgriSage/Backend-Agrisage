using AgriSage.Application.Common;
using AgriSage.Application.Common.Models;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Products.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Inventory;

public sealed partial class InventoryService
{

    public async Task<PagedResult<StockSummaryItem>> GetStockSummaryAsync(
        StockSummaryRequest request, CancellationToken cancellationToken)
    {
        await using var read = await context.BeginSnapshotReadAsync(cancellationToken);
        var query = await FilterStockSummaryAsync(request, cancellationToken);
        var total = await query.LongCountAsync(cancellationToken);
        var rows = await query.Skip(request.Skip).Take(request.PageSize).ToListAsync(cancellationToken);
        var summaries = await WithPackagingAsync(rows, cancellationToken);
        await read.CommitAsync(cancellationToken);
        return new(summaries, request.Page, request.PageSize, total);
    }

    public async Task<IReadOnlyList<StockSummaryItem>> GetStockSummaryExportAsync(StockSummaryRequest request, CancellationToken cancellationToken)
    {
        await using var read = await context.BeginSnapshotReadAsync(cancellationToken);
        var query = await FilterStockSummaryAsync(request, cancellationToken);
        var result = await WithPackagingAsync(await query.ToListAsync(cancellationToken), cancellationToken);
        await read.CommitAsync(cancellationToken);
        return result;
    }

    private async Task<IOrderedQueryable<SummaryRow>> FilterStockSummaryAsync(
        StockSummaryRequest request, CancellationToken cancellationToken)
    {
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        var today = BusinessCalendar.Today(clock.UtcNow);
        var query = SummaryQuery(storeId, today);

        if (request.CategoryId is { } categoryId)
        {
            query = query.Where(r => r.CategoryId == categoryId);
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim().ToLowerInvariant();
            query = query.Where(r => r.Sku.ToLower().Contains(term)
                || r.ProductSku.ToLower().Contains(term) || r.ProductName.ToLower().Contains(term));
        }

        if (request.LowStockOnly)
        {
            query = query.Where(r => r.MinStockLevelBase != null && r.Sellable < r.MinStockLevelBase);
        }

        if (request.HasStock is { } hasStock)
        {
            query = hasStock ? query.Where(r => r.OnHand > 0) : query.Where(r => r.OnHand == 0);
        }
        if (request.HasSellableStock is { } sellable)
            query = sellable ? query.Where(r => r.Sellable > 0) : query.Where(r => r.Sellable <= 0);

        return query.OrderBy(r => r.Sku).ThenBy(r => r.StoreProductId);
    }

    private static StockSummaryItem ToSummaryItem(SummaryRow r) => new(
            r.StoreProductId, r.Sku, r.ProductName, r.BaseUnit, r.OnHand, r.Reserved, r.OnHand - r.Reserved,
            r.Sellable, r.StockValue, r.MinStockLevelBase,
            r.MinStockLevelBase is not null && r.Sellable < r.MinStockLevelBase,
            r.NearestExpiryDate, r.LotCount, r.MaxStockLevelBase,
            InventoryDisplayUnits.Packaging(r.BaseUnit, r.DisplayPackaging), r.ImageUrl, r.Description, r.ReplenishmentMethod);

    private async Task<IReadOnlyList<StockSummaryItem>> WithPackagingAsync(IReadOnlyList<SummaryRow> rows, CancellationToken token)
    {
        var ids = rows.Select(r => r.StoreProductId).ToArray();
        var today = BusinessCalendar.Today(clock.UtcNow);
        var metadata = await InventoryQuantityReadModel.LoadAsync(context, ids, today, token);
        return rows.Select(r => ToSummaryItem(r) with {
            Packaging = metadata.GetValueOrDefault(r.StoreProductId)?.Packaging,
            DisplayPackaging = metadata.GetValueOrDefault(r.StoreProductId)?.DisplayPackaging
        }).ToArray();
    }

    public async Task<PagedResult<InventoryAlertItem>> GetAlertsAsync(
        InventoryAlertsRequest request, CancellationToken cancellationToken)
    {
        await using var read = await context.BeginSnapshotReadAsync(cancellationToken);
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        var today = BusinessCalendar.Today(clock.UtcNow);
        var lastDay = today.AddDays(request.WithinDays);
        var type = string.IsNullOrWhiteSpace(request.Type) ? null : request.Type.Trim().ToUpperInvariant();

        // The expiry alerts include held lots: staff still need to know what physically remains in stock.
        var lots = context.InventoryLots.AsNoTracking()
            .Where(l => l.StoreProduct.StoreId == storeId && l.Balance.QuantityOnHand > 0
                && l.ExpiryDate != null && l.ExpiryDate <= lastDay);
        if (request.CategoryId is { } categoryId)
            lots = lots.Where(l => l.StoreProduct.Product.CategoryId == categoryId);
        if (!string.IsNullOrWhiteSpace(request.Search)) {
            var term = request.Search.Trim().ToLowerInvariant();
            lots = lots.Where(l => l.StoreProduct.Product.Name.ToLower().Contains(term)
                || l.StoreProduct.Product.Sku.ToLower().Contains(term)
                || (l.StoreProduct.StoreSku != null && l.StoreProduct.StoreSku.ToLower().Contains(term)));
        }
        var lotAlerts = lots.Select(l => new AlertRow
        {
            Type = l.ExpiryDate < today ? "EXPIRED" : "EXPIRING",
            StoreProductId = l.StoreProductId,
            Sku = l.StoreProduct.StoreSku ?? l.StoreProduct.Product.Sku,
            ProductName = l.StoreProduct.Product.Name,
            InventoryLotId = l.Id,
            LotNumber = l.LotNumber,
            ExpiryDate = l.ExpiryDate,
            LotStatus = l.Status,
            OnHand = l.Balance.QuantityOnHand,
            Reserved = l.Balance.QuantityReserved,
            MinStockLevelBase = l.StoreProduct.MinStockLevelBase,
            MaxStockLevelBase = l.StoreProduct.MaxStockLevelBase
        });
        var summaries = SummaryQuery(storeId, today);
        if (request.CategoryId is { } category) summaries = summaries.Where(r => r.CategoryId == category);
        if (!string.IsNullOrWhiteSpace(request.Search)) {
            var term = request.Search.Trim().ToLowerInvariant();
            summaries = summaries.Where(r => r.Sku.ToLower().Contains(term) || r.ProductName.ToLower().Contains(term));
        }
        var lowStockAlerts = summaries
            .Where(r => r.MinStockLevelBase != null && r.Sellable < r.MinStockLevelBase)
            .Select(r => new AlertRow
            {
                Type = "LOW_STOCK",
                StoreProductId = r.StoreProductId,
                Sku = r.Sku,
                ProductName = r.ProductName,
                InventoryLotId = null,
                LotNumber = null,
                ExpiryDate = null,
                LotStatus = null,
                OnHand = r.OnHand,
                Reserved = r.Reserved,
                MinStockLevelBase = r.MinStockLevelBase,
                MaxStockLevelBase = r.MaxStockLevelBase
            });

        var outOfStockAlerts = summaries.Where(r => r.EligibleProduct && r.Sellable <= 0).Select(r => new AlertRow {
            Type = "OUT_OF_STOCK", StoreProductId = r.StoreProductId, Sku = r.Sku, ProductName = r.ProductName,
            InventoryLotId = null, LotNumber = null, ExpiryDate = null, LotStatus = null,
            OnHand = r.OnHand, Reserved = r.Reserved, MinStockLevelBase = r.MinStockLevelBase, MaxStockLevelBase = r.MaxStockLevelBase
        });
        var overstock = summaries.Where(r => r.MaxStockLevelBase != null && r.OnHand > r.MaxStockLevelBase).Select(r => new AlertRow
        {
            Type = "OVERSTOCK", StoreProductId = r.StoreProductId, Sku = r.Sku, ProductName = r.ProductName,
            InventoryLotId = null, LotNumber = null, ExpiryDate = null, LotStatus = null,
            OnHand = r.OnHand, Reserved = r.Reserved, MinStockLevelBase = r.MinStockLevelBase, MaxStockLevelBase = r.MaxStockLevelBase
        });
        var query = type switch
        {
            "LOW_STOCK" => lowStockAlerts,
            "OUT_OF_STOCK" => outOfStockAlerts,
            "OVERSTOCK" => overstock,
            "EXPIRING" or "EXPIRED" => lotAlerts.Where(r => r.Type == type),
            _ => lotAlerts.Concat(lowStockAlerts).Concat(outOfStockAlerts).Concat(overstock)
        };
        var total = await query.LongCountAsync(cancellationToken);
        // All alert types share one count and one stable, SQL-side page.
        var rows = await query.OrderBy(r => r.Type).ThenBy(r => r.Sku).ThenBy(r => r.StoreProductId)
            .ThenBy(r => r.ExpiryDate).ThenBy(r => r.InventoryLotId)
            .Skip(request.Skip).Take(request.PageSize).ToListAsync(cancellationToken);
        var metadata = await InventoryQuantityReadModel.LoadAsync(context, rows.Select(r => r.StoreProductId).Distinct().ToArray(), today, cancellationToken);
        var items = rows.Select(r => new InventoryAlertItem(
            r.Type, r.StoreProductId, r.Sku, r.ProductName, r.InventoryLotId, r.LotNumber, r.ExpiryDate,
            r.ExpiryDate is { } expiry ? expiry.DayNumber - today.DayNumber : null,
            r.LotStatus is { } status ? EnumText.Format(status) : null,
            r.OnHand, r.Reserved, r.MinStockLevelBase, r.MaxStockLevelBase,
            metadata.GetValueOrDefault(r.StoreProductId)?.BaseUnit ?? "",
            metadata.GetValueOrDefault(r.StoreProductId)?.DisplayPackaging,
            r.InventoryLotId is null ? metadata.GetValueOrDefault(r.StoreProductId)?.Packaging : null)).ToList();

        await read.CommitAsync(cancellationToken);
        return new PagedResult<InventoryAlertItem>(items, request.Page, request.PageSize, total);
    }

    public async Task<ExpireDueLotsResponse> ExpireDueLotsAsync(CancellationToken cancellationToken)
    {
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        var today = BusinessCalendar.Today(clock.UtcNow);
        await using var transaction = await context.BeginTransactionAsync(cancellationToken);

        var due = context.InventoryLots.Where(l => l.StoreProduct.StoreId == storeId
            && l.Status == InventoryLotStatus.Active && l.ExpiryDate < today);
        var ids = await due.AsNoTracking().Select(l => l.Id).ToListAsync(cancellationToken);
        await locks.LockLotBalancesAsync(ids, cancellationToken);
        // Re-evaluate after waiting: another call may have expired a lot or an operator may have blocked it.
        var lots = await due.Where(l => ids.Contains(l.Id)).OrderBy(l => l.Id).ToListAsync(cancellationToken);
        var expired = lots.Where(l => l.ExpireIfDue(today))
            .Select(l => new ExpiredLotItem(l.Id, l.LotNumber, l.ExpiryDate)).ToList();
        if (expired.Count > 0)
            audit?.Record("INVENTORY_LOTS_EXPIRED", "STORE", storeId, storeId,
                newValues: new { count = expired.Count, lotIds = expired.Select(l => l.Id).ToArray() });
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new ExpireDueLotsResponse(expired.Count, expired);
    }

    private IQueryable<SummaryRow> SummaryQuery(Guid storeId, DateOnly today)
    {
        var sellable = context.InventoryLots.AsNoTracking().Where(LotPackagingPolicy.SaleEligibility)
            .Where(l => l.StoreProduct.StoreId == storeId && l.Status == InventoryLotStatus.Active
                && (l.ExpiryDate == null || l.ExpiryDate >= today))
            .GroupBy(l => l.StoreProductId)
            .Select(g => new { StoreProductId = g.Key, Quantity = g.Sum(l => l.Balance.QuantityOnHand - l.Balance.QuantityReserved) });
        var totals = context.InventoryLots.AsNoTracking()
            .Where(l => l.StoreProduct.StoreId == storeId)
            .GroupBy(l => l.StoreProductId)
            .Select(g => new
            {
                StoreProductId = g.Key,
                OnHand = g.Sum(l => l.Balance.QuantityOnHand),
                Reserved = g.Sum(l => l.Balance.QuantityReserved),
                Sellable = g.Sum(l => l.Status == InventoryLotStatus.Active
                    && (l.ExpiryDate == null || l.ExpiryDate >= today)
                    ? l.Balance.QuantityOnHand - l.Balance.QuantityReserved : 0),
                StockValue = g.Sum(l => l.Balance.TotalCostValue),
                NearestExpiryDate = g.Min(l => l.Status == InventoryLotStatus.Active
                    && (l.ExpiryDate == null || l.ExpiryDate >= today) && l.Balance.QuantityOnHand > 0
                    ? l.ExpiryDate : null),
                LotCount = g.Count()
            });

        // Start from store products so a product without any lot still has a zero-stock row and can alert.
        return from sp in context.StoreProducts.AsNoTracking()
               where sp.StoreId == storeId
               join total in totals on sp.Id equals total.StoreProductId into joined
               from total in joined.DefaultIfEmpty()
               join availability in sellable on sp.Id equals availability.StoreProductId into sellableJoined
               from available in sellableJoined.DefaultIfEmpty()
               select new SummaryRow
               {
                   StoreProductId = sp.Id,
                   EligibleProduct = sp.IsActive && sp.IsSellable && sp.Product.Status == ProductStatus.Active,
                   CategoryId = sp.Product.CategoryId,
                   Sku = sp.StoreSku ?? sp.Product.Sku,
                   ProductSku = sp.Product.Sku,
                   ProductName = sp.Product.Name,
                   BaseUnit = sp.Product.Packagings.Where(p => p.IsBaseUnit).Select(p => p.Unit.Code).FirstOrDefault() ?? "",
                   DisplayPackaging = sp.Product.Packagings
                       .Where(p => !p.IsBaseUnit && p.Status == PackagingStatus.Active && (p.IsSaleUnit || p.IsPurchaseUnit)
                           && !InventoryDisplayUnits.MeasuredUnits.Contains(p.Unit.Code))
                       .OrderByDescending(p => p.IsSaleUnit).ThenBy(p => p.ConversionToBase).ThenBy(p => p.Id)
                       .Select(p => new StockDisplayPackaging(p.Unit.Code, p.ConversionToBase)).FirstOrDefault(),
                   ImageUrl = sp.Product.ImageUrl,
                   Description = sp.Product.Description,
                   ReplenishmentMethod = sp.ReplenishmentMethod,
                   MinStockLevelBase = sp.MinStockLevelBase,
                   MaxStockLevelBase = sp.MaxStockLevelBase,
                   OnHand = (long?)total.OnHand ?? 0,
                   Reserved = (long?)total.Reserved ?? 0,
                   Sellable = (long?)available.Quantity ?? 0,
                   StockValue = (decimal?)total.StockValue ?? 0,
                   NearestExpiryDate = total.NearestExpiryDate,
                   LotCount = (int?)total.LotCount ?? 0
               };
    }

    private sealed class SummaryRow
    {
        public bool EligibleProduct { get; init; }
        public Guid StoreProductId { get; init; }
        public Guid CategoryId { get; init; }
        public string Sku { get; init; } = null!;
        public string ProductSku { get; init; } = null!;
        public string ProductName { get; init; } = null!;
        public string BaseUnit { get; init; } = null!;
        public StockDisplayPackaging? DisplayPackaging { get; init; }
        public string? ImageUrl { get; init; }
        public string? Description { get; init; }
        public string? ReplenishmentMethod { get; init; }
        public long OnHand { get; init; }
        public long Reserved { get; init; }
        public long Sellable { get; init; }
        public decimal StockValue { get; init; }
        public long? MinStockLevelBase { get; init; }
        public long? MaxStockLevelBase { get; init; }
        public DateOnly? NearestExpiryDate { get; init; }
        public int LotCount { get; init; }
    }

    private sealed class AlertRow
    {
        public string Type { get; init; } = null!;
        public Guid StoreProductId { get; init; }
        public string Sku { get; init; } = null!;
        public string ProductName { get; init; } = null!;
        public Guid? InventoryLotId { get; init; }
        public string? LotNumber { get; init; }
        public DateOnly? ExpiryDate { get; init; }
        public InventoryLotStatus? LotStatus { get; init; }
        public long OnHand { get; init; }
        public long Reserved { get; init; }
        public long? MinStockLevelBase { get; init; }
        public long? MaxStockLevelBase { get; init; }
    }
}
