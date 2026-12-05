using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Products.Dtos.Requests;
using AgriSage.Application.Features.Products.Dtos.Responses;
using AgriSage.Application.Features.Products.Interfaces;
using AgriSage.Application.Features.Inventory;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Domain.Features.Products.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Products.Services;

// Products offered by the single active store. A product can be added or marked sellable only when
// CatalogRules.SaleBlocker allows it (ACTIVE product with an ACTIVE base and an ACTIVE sale packaging).
public sealed class StoreProductService(IAgriSageDbContext context, IDatabaseErrorClassifier databaseErrors,
    AuditTrail? audit = null) : IStoreProductService
{
    private sealed record Row(
        Guid Id,
        Guid ProductId,
        string Sku,
        string Name,
        string? ImageUrl,
        ProductStatus ProductStatus,
        string? StoreSku,
        long? MinStockLevelBase,
        bool IsSellable,
        bool IsActive,
        ReplenishmentSettings Replenishment, string BaseUnit, StockDisplayPackaging? DisplayPackaging);

    public async Task<StoreProductResponse> CreateAsync(CreateStoreProductRequest request, CancellationToken cancellationToken)
    {
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        var product = await context.Products.AsNoTracking().Include(p => p.Packagings)
            .FirstOrDefaultAsync(p => p.Id == request.ProductId, cancellationToken)
            ?? throw new NotFoundException("Product", request.ProductId);

        EnsureCanBeSold(product);

        // UNIQUE(store_id, product_id) also counts deleted rows.
        if (await context.StoreProducts.IgnoreQueryFilters()
                .AnyAsync(sp => sp.StoreId == storeId && sp.ProductId == request.ProductId, cancellationToken))
        {
            throw new ConflictException("The product is already in the store's product list.");
        }

        var storeProduct = new StoreProduct(storeId, request.ProductId, Texts.Clean(request.StoreSku), request.MinStockLevelBase);
        context.StoreProducts.Add(storeProduct);
        audit?.Record("STORE_PRODUCT_CREATED", "STORE_PRODUCT", storeProduct.Id, storeId,
            newValues: new { product.Sku, product.Name, storeProduct.StoreSku, storeProduct.MinStockLevelBase,
                storeProduct.IsActive, storeProduct.IsSellable });

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (databaseErrors.IsUniqueViolation(exception))
        {
            throw new ConflictException("The product is already in the store's product list.");
        }

        return await GetAsync(storeProduct.Id, cancellationToken);
    }

    public async Task<StoreProductResponse> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        var row = await Project(context.StoreProducts.AsNoTracking().Where(sp => sp.StoreId == storeId && sp.Id == id))
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("Store product", id);

        var display = await InventoryQuantityReadModel.LoadDisplayAsync(context, [row.Id], cancellationToken);
        return ToResponse(row) with { DisplayPackaging = display.GetValueOrDefault(row.Id) };
    }

    public async Task<PagedResult<StoreProductResponse>> ListAsync(StoreProductListRequest request, CancellationToken cancellationToken)
    {
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        var query = context.StoreProducts.AsNoTracking().Where(sp => sp.StoreId == storeId);

        if (request.CategoryId is { } categoryId)
        {
            var categories = await context.Categories.AsNoTracking()
                .Select(c => new { c.Id, c.ParentId }).ToListAsync(cancellationToken);
            var categoryIds = CatalogRules.SubtreeIds(categoryId, categories.Select(c => (c.Id, c.ParentId))).ToArray();
            query = query.Where(sp => categoryIds.Contains(sp.Product.CategoryId));
        }

        if (request.IsActive is not null)
        {
            query = query.Where(sp => sp.IsActive == request.IsActive);
        }

        if (request.IsSellable is not null)
        {
            query = query.Where(sp => sp.IsSellable == request.IsSellable);
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim().ToLower();
            query = query.Where(sp => sp.Product.Name.ToLower().Contains(term)
                || sp.Product.Sku.ToLower().Contains(term)
                || (sp.StoreSku != null && sp.StoreSku.ToLower().Contains(term)));
        }

        var total = await query.LongCountAsync(cancellationToken);
        var rows = await Project(query.OrderBy(sp => sp.Product.Name).ThenBy(sp => sp.Id).Skip(request.Skip).Take(request.PageSize))
            .ToListAsync(cancellationToken);

        var display = await InventoryQuantityReadModel.LoadDisplayAsync(context, rows.Select(r => r.Id).ToArray(), cancellationToken);
        return new PagedResult<StoreProductResponse>(rows.Select(r => ToResponse(r) with { DisplayPackaging = display.GetValueOrDefault(r.Id) }).ToList(), request.Page, request.PageSize, total);
    }

    public async Task<StoreProductResponse> UpdateAsync(Guid id, UpdateStoreProductRequest request, CancellationToken cancellationToken)
    {
        var storeProduct = await FindAsync(id, cancellationToken);

        var before = Snapshot(storeProduct);
        storeProduct.UpdateSettings(Texts.Clean(request.StoreSku), request.MinStockLevelBase);
        var settings = request.Replenishment ?? new ReplenishmentSettings(storeProduct.ReplenishmentEnabled,
            storeProduct.TargetStockLevelBase, storeProduct.LeadTimeDays, storeProduct.SafetyStockBase, storeProduct.TargetCoverageDays);
        storeProduct.ConfigureReplenishment(settings.Enabled, settings.TargetStockLevelBase,
            settings.LeadTimeDays, settings.SafetyStockBase, settings.TargetCoverageDays);
        if (settings.AutoSafetyStock is { } autoSafety) storeProduct.ConfigureAutoSafetyStock(autoSafety);
        storeProduct.ConfigureMaximumStock(settings.UpdateMaxStockLevel || settings.MaxStockLevelBase.HasValue
            ? settings.MaxStockLevelBase : storeProduct.MaxStockLevelBase);
        if (settings.Method is { } method)
        {
            if (settings.PreferredSupplierId is { } supplierId && supplierId != storeProduct.PreferredSupplierId
                && !await context.Suppliers.AnyAsync(s => s.Id == supplierId && s.IsActive, cancellationToken))
                throw new BusinessRuleException("Preferred supplier must be active.");
            storeProduct.ConfigurePlanningMethod(method, settings.PreferredSupplierId, settings.FallbackMinStockLevelBase);
        }
        audit?.Record("STORE_PRODUCT_UPDATED", "STORE_PRODUCT", storeProduct.Id, storeProduct.StoreId, before, Snapshot(storeProduct));
        await context.SaveChangesAsync(cancellationToken);

        return await GetAsync(id, cancellationToken);
    }

    public async Task SetSellableAsync(Guid id, bool sellable, CancellationToken cancellationToken)
    {
        var storeProduct = await FindAsync(id, cancellationToken);
        var before = Snapshot(storeProduct);

        if (sellable)
        {
            EnsureCanBeSold(storeProduct.Product);
            storeProduct.MarkSellable();
        }
        else
        {
            storeProduct.MarkNotSellable();
        }

        audit?.Record("STORE_PRODUCT_UPDATED", "STORE_PRODUCT", storeProduct.Id, storeProduct.StoreId, before, Snapshot(storeProduct));
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task SetActiveAsync(Guid id, bool active, CancellationToken cancellationToken)
    {
        var storeProduct = await FindAsync(id, cancellationToken);
        var before = Snapshot(storeProduct);
        if (active)
        {
            storeProduct.Activate();
        }
        else
        {
            storeProduct.Deactivate();
        }

        audit?.Record(active ? "STORE_PRODUCT_ACTIVATED" : "STORE_PRODUCT_DEACTIVATED", "STORE_PRODUCT",
            storeProduct.Id, storeProduct.StoreId, before, Snapshot(storeProduct));
        await context.SaveChangesAsync(cancellationToken);
    }

    private static object Snapshot(StoreProduct sp) => new { sp.Product.Sku, sp.Product.Name,
        sp.StoreSku, sp.MinStockLevelBase, sp.IsActive, sp.IsSellable, sp.ReplenishmentEnabled,
        sp.TargetStockLevelBase, sp.LeadTimeDays, sp.SafetyStockBase, sp.AutoSafetyStock, sp.TargetCoverageDays,
        sp.ReplenishmentMethod, sp.PreferredSupplierId,
        sp.FallbackMinStockLevelBase };

    private async Task<StoreProduct> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);

        return await context.StoreProducts.Include(sp => sp.Product).ThenInclude(p => p.Packagings)
            .FirstOrDefaultAsync(sp => sp.StoreId == storeId && sp.Id == id, cancellationToken)
            ?? throw new NotFoundException("Store product", id);
    }

    private static void EnsureCanBeSold(Product product)
    {
        var blocker = CatalogRules.SaleBlocker(
            product.Status, product.Packagings.Select(p => (p.IsBaseUnit, p.IsSaleUnit, p.Status)));

        if (blocker is not null)
        {
            throw new BusinessRuleException(blocker);
        }
    }

    private static IQueryable<Row> Project(IQueryable<StoreProduct> query) => query.Select(sp => new Row(
        sp.Id, sp.ProductId, sp.Product.Sku, sp.Product.Name, sp.Product.ImageUrl, sp.Product.Status,
        sp.StoreSku, sp.MinStockLevelBase, sp.IsSellable, sp.IsActive,
        new ReplenishmentSettings(sp.ReplenishmentEnabled, sp.TargetStockLevelBase, sp.LeadTimeDays,
            sp.SafetyStockBase, sp.TargetCoverageDays, sp.ReplenishmentMethod,
            sp.PreferredSupplierId, sp.FallbackMinStockLevelBase, sp.MaxStockLevelBase, false, sp.AutoSafetyStock),
        sp.Product.Packagings.Where(p => p.IsBaseUnit).Select(p => p.Unit.Code).FirstOrDefault() ?? "",
        sp.Product.Packagings.Where(p => !p.IsBaseUnit && p.Status == PackagingStatus.Active
                && (p.IsSaleUnit || p.IsPurchaseUnit) && !InventoryDisplayUnits.MeasuredUnits.Contains(p.Unit.Code))
            .OrderByDescending(p => p.IsSaleUnit).ThenBy(p => p.ConversionToBase).ThenBy(p => p.Id)
            .Select(p => new StockDisplayPackaging(p.Unit.Code, p.ConversionToBase)).FirstOrDefault()));

    private static StoreProductResponse ToResponse(Row r) => new(
        r.Id, r.ProductId, r.Sku, r.Name, r.ImageUrl, ProductService.StatusText(r.ProductStatus),
        r.StoreSku, r.MinStockLevelBase, r.IsSellable, r.IsActive, r.Replenishment,
        r.BaseUnit, InventoryDisplayUnits.Packaging(r.BaseUnit, r.DisplayPackaging));
}
