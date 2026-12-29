using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Products.Dtos.Requests;
using AgriSage.Application.Features.Products.Dtos.Responses;
using AgriSage.Application.Features.Pricing;
using AgriSage.Application.Features.Products.Interfaces;
using AgriSage.Application.Features.Orders;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Domain.Features.Products.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Products.Services;

// Public catalog: only the store's ACTIVE and sellable products of ACTIVE products; nothing internal is exposed.
// Prices come from the ACTIVE walk-in default price list valid now; a signed-in Farmer gets the prices of their customer
// group, the ones the cart and the order use (FLOW_1 §3).
public sealed class CatalogService(
    IAgriSageDbContext context,
    IDateTimeProvider clock,
    IPriceResolver prices,
    ICurrentUserService currentUser,
    ICatalogReadCache? cache = null) : ICatalogService
{
    public Task<IReadOnlyList<CategoryTreeNode>> GetCategoriesAsync(CancellationToken cancellationToken) =>
        CatalogCache.ReadAsync(cache, "public-categories", new { activeOnly = true }, () => LoadCategoriesAsync(cancellationToken), cancellationToken);

    private async Task<IReadOnlyList<CategoryTreeNode>> LoadCategoriesAsync(CancellationToken cancellationToken)
    {
        var all = await context.Categories.AsNoTracking().ToListAsync(cancellationToken);

        return CatalogRules.BuildTree(all.Select(CategoryService.ToResponse).ToList(), activeOnly: true);
    }

    public Task<PagedResult<PublicBrand>> GetBrandsAsync(PaginationRequest request, CancellationToken cancellationToken) =>
        CatalogCache.ReadAsync(cache, "public-brands", request, () => LoadBrandsAsync(request, cancellationToken), cancellationToken);

    private async Task<PagedResult<PublicBrand>> LoadBrandsAsync(PaginationRequest request, CancellationToken cancellationToken)
    {
        var query = context.Brands.AsNoTracking().Where(b => b.IsActive);
        var total = await query.LongCountAsync(cancellationToken);
        var items = await query.OrderBy(b => b.Name).ThenBy(b => b.Id).Skip(request.Skip).Take(request.PageSize)
            .Select(b => new PublicBrand(b.Id, b.Name, b.LogoUrl))
            .ToListAsync(cancellationToken);

        return new PagedResult<PublicBrand>(items, request.Page, request.PageSize, total);
    }

    public async Task<PagedResult<PublicProductListItem>> GetProductsAsync(
        CatalogProductListRequest request,
        CancellationToken cancellationToken)
    {
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        var (priceListId, walkInListId) = await PriceListsAsync(storeId, cancellationToken);
        var query = Sellable(storeId);

        if (request.CategoryId is not null)
        {
            var categories = await context.Categories.AsNoTracking().Where(c => c.IsActive)
                .Select(c => new { c.Id, c.ParentId }).ToListAsync(cancellationToken);
            var ids = CatalogRules.SubtreeIds(request.CategoryId.Value, categories.Select(c => (c.Id, c.ParentId))).ToArray();
            query = query.Where(sp => ids.Contains(sp.Product.CategoryId));
        }

        if (request.BrandId is not null)
        {
            query = query.Where(sp => sp.Product.BrandId == request.BrandId);
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim().ToLower();
            query = query.Where(sp => sp.Product.Name.ToLower().Contains(term) || sp.Product.Sku.ToLower().Contains(term));
        }

        var total = await query.LongCountAsync(cancellationToken);
        var items = await query.OrderBy(sp => sp.Product.Name).ThenBy(sp => sp.Id)
            .Skip(request.Skip).Take(request.PageSize)
            .Select(sp => new PublicProductListItem(
                sp.Id, sp.Product.Sku, sp.Product.Name, sp.Product.ImageUrl, sp.Product.CategoryId, sp.Product.Category.Name,
                sp.Product.Brand != null ? sp.Product.Brand.Name : null,
                context.PriceListItems
                    .Where(i => i.PriceListId == priceListId && i.StoreProductId == sp.Id)
                    .Join(
                        context.ProductPackagings.Where(p => p.Status == PackagingStatus.Active && p.IsSaleUnit),
                        i => i.ProductPackagingId, p => p.Id, (i, p) => (decimal?)i.SellingPrice)
                    .Min(),
                priceListId == walkInListId ? null : context.PriceListItems
                    .Where(i => i.PriceListId == walkInListId && i.StoreProductId == sp.Id)
                    .Join(
                        context.ProductPackagings.Where(p => p.Status == PackagingStatus.Active && p.IsSaleUnit),
                        i => i.ProductPackagingId, p => p.Id, (i, p) => (decimal?)i.SellingPrice)
                    .Min()))
            .ToListAsync(cancellationToken);
        items = items.Select(i => i with { FromListPrice = i.FromListPrice > i.FromPrice ? i.FromListPrice : null }).ToList();

        return new PagedResult<PublicProductListItem>(items, request.Page, request.PageSize, total);
    }

    public async Task<PublicProductResponse> GetProductAsync(Guid storeProductId, CancellationToken cancellationToken)
    {
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        var (priceListId, walkInListId) = await PriceListsAsync(storeId, cancellationToken);
        var storeProduct = await Sellable(storeId)
            .Include(sp => sp.Product).ThenInclude(p => p.Category)
            .Include(sp => sp.Product).ThenInclude(p => p.Brand)
            .FirstOrDefaultAsync(sp => sp.Id == storeProductId, cancellationToken)
            ?? throw new NotFoundException("Product", storeProductId);

        var product = storeProduct.Product;

        // Sale packagings plus the base packaging (every conversion is expressed in the base unit).
        var packagings = await context.ProductPackagings.AsNoTracking()
            .Where(p => p.ProductId == product.Id && p.Status == PackagingStatus.Active && (p.IsSaleUnit || p.IsBaseUnit))
            .OrderByDescending(p => p.IsBaseUnit).ThenBy(p => p.ConversionToBase).ThenBy(p => p.Id)
            .Select(p => new PublicPackaging(
                p.Id, p.Unit.Name, p.Unit.Symbol, p.PackagingName, p.ConversionToBase, p.IsBaseUnit, p.Barcode,
                p.IsSaleUnit
                    ? context.PriceListItems
                        .Where(i => i.PriceListId == priceListId && i.StoreProductId == storeProduct.Id && i.ProductPackagingId == p.Id)
                        .Select(i => (decimal?)i.SellingPrice)
                        .FirstOrDefault()
                    : null,
                0,
                p.IsSaleUnit && priceListId != walkInListId
                    ? context.PriceListItems
                        .Where(i => i.PriceListId == walkInListId && i.StoreProductId == storeProduct.Id && i.ProductPackagingId == p.Id)
                        .Select(i => (decimal?)i.SellingPrice)
                        .FirstOrDefault()
                    : null))
            .ToListAsync(cancellationToken);

        var stock = await PurchasableStock.LoadAsync(context, [storeProduct.Id], BusinessCalendar.Today(clock.UtcNow), cancellationToken);
        packagings = packagings.Select(p => p with {
            AvailableQuantity = p.Price is null ? 0 : stock.Quantity(storeProduct.Id, p.Id, p.ConversionToBase),
            ListPrice = p.ListPrice > p.Price ? p.ListPrice : null
        }).ToList();

        var ingredients = await context.ProductActiveIngredients.AsNoTracking()
            .Where(l => l.ProductId == product.Id)
            .OrderBy(l => l.ActiveIngredient.Name)
            .Select(l => new PublicIngredient(l.ActiveIngredient.Name, l.Concentration))
            .ToListAsync(cancellationToken);

        return new PublicProductResponse(
            storeProduct.Id,
            product.Sku,
            product.Name,
            product.Description,
            product.UsageInstructions,
            product.ImageUrl,
            product.CategoryId,
            product.Category.Name,
            product.BrandId,
            product.Brand?.Name,
            packagings,
            ingredients);
    }

    // The list that prices the caller's catalog, and the walk-in default list to compare it with.
    private async Task<(Guid? PriceListId, Guid? WalkInListId)> PriceListsAsync(Guid storeId, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var walkIn = await PriceResolver.WalkInDefaultIdAsync(context, storeId, now, cancellationToken);
        if (currentUser.UserId is not { } userId)
        {
            return (walkIn, walkIn);
        }

        var farmerId = await context.FarmerProfiles.AsNoTracking()
            .Where(f => f.UserId == userId && f.User.Role.Code == RoleCode.Farmer)
            .Select(f => (Guid?)f.Id).FirstOrDefaultAsync(cancellationToken);
        if (farmerId is null)
        {
            return (walkIn, walkIn);
        }

        try
        {
            return ((await prices.GetContextAsync(farmerId, now, cancellationToken)).PriceListId, walkIn);
        }
        catch (BusinessRuleException)
        {
            // No list applies: the public catalog still shows the products, without prices.
            return (null, null);
        }
    }

    private IQueryable<StoreProduct> Sellable(Guid storeId) =>
        CatalogRules.Sellable(context.StoreProducts.AsNoTracking(), storeId);
}
