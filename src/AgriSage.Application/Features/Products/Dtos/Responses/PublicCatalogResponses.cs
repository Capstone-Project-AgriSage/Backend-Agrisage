namespace AgriSage.Application.Features.Products.Dtos.Responses;

// Public catalog exposes purchasable quantities per packaging, but no lot/expiry, costs or reservation details.
// The id is the store-product id (what an order will reference). Prices come from the ACTIVE walk-in default price
// list, or from the customer-group list of a signed-in Farmer (FLOW_1 §3); null when there is none or the packaging is
// not priced.
public sealed record PublicBrand(Guid Id, string Name, string? LogoUrl);

// Price: selling price of a sale packaging (null for a base packaging that is not sold).
// ListPrice: the walk-in price, only when the signed-in Farmer pays less than it.
public sealed record PublicPackaging(
    Guid Id,
    string UnitName,
    string? Symbol,
    string? PackagingName,
    long ConversionToBase,
    bool IsBaseUnit,
    string? Barcode,
    decimal? Price,
    long AvailableQuantity = 0,
    decimal? ListPrice = null);

public sealed record PublicIngredient(string Name, string? Concentration);

// FromPrice: lowest price among the product's ACTIVE sale packagings.
// FromListPrice: the lowest walk-in price, only when the signed-in Farmer pays less than it.
public sealed record PublicProductListItem(
    Guid Id,
    string Sku,
    string Name,
    string? ImageUrl,
    Guid CategoryId,
    string CategoryName,
    string? BrandName,
    decimal? FromPrice,
    decimal? FromListPrice = null);

public sealed record PublicProductResponse(
    Guid Id,
    string Sku,
    string Name,
    string? Description,
    string? UsageInstructions,
    string? ImageUrl,
    Guid CategoryId,
    string CategoryName,
    Guid? BrandId,
    string? BrandName,
    IReadOnlyList<PublicPackaging> Packagings,
    IReadOnlyList<PublicIngredient> Ingredients);
