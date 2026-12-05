using AgriSage.Application.Common.Models;

namespace AgriSage.Application.Features.Inventory;

public sealed record StockSummaryRequest : PaginationRequest
{
    public string? Search { get; init; }
    public Guid? CategoryId { get; init; }
    public bool LowStockOnly { get; init; }
    public bool? HasStock { get; init; }
    public bool? HasSellableStock { get; init; }
}

public sealed record InventoryAlertsRequest : PaginationRequest
{
    public string? Search { get; init; }
    public Guid? CategoryId { get; init; }
    public string? Type { get; init; }
    public int WithinDays { get; init; } = 30;
}

public sealed record StockPackagingLevel(string UnitCode, long ConversionToBase, string? PackagingName);
public sealed record StockDisplayPackaging(string UnitCode, long ConversionToBase,
    IReadOnlyList<StockPackagingLevel>? Levels = null, string? BasePackagingName = null, bool IsHistoricalSnapshot = false);
public sealed record StockPackagingSummary(bool Confirmed, long? WholePackageCount, long? AvailableWholePackageCount,
    long? LooseBaseQuantity, long? AvailableLooseBaseQuantity, long UnverifiedBaseQuantity,
    long? ReservedWholePackageCount = null, long? ReservedLooseBaseQuantity = null,
    long? UnreservedWholePackageCount = null, long? UnreservedLooseBaseQuantity = null);

public sealed record StockSummaryItem(
    Guid StoreProductId, string Sku, string ProductName, string BaseUnit,
    long OnHandBaseQuantity, long ReservedBaseQuantity, long AvailableBaseQuantity,
    long SellableAvailableBaseQuantity, decimal StockValue, long? MinStockLevelBase,
    bool IsLowStock, DateOnly? NearestExpiryDate, int LotCount, long? MaxStockLevelBase = null,
    StockDisplayPackaging? DisplayPackaging = null, string? ImageUrl = null, string? Description = null,
    string? ReplenishmentMethod = null, StockPackagingSummary? Packaging = null);

public sealed record InventoryAlertItem(
    string Type, Guid StoreProductId, string Sku, string ProductName,
    Guid? InventoryLotId, string? LotNumber, DateOnly? ExpiryDate, int? DaysToExpiry,
    string? LotStatus, long OnHandBaseQuantity, long ReservedBaseQuantity, long? MinStockLevelBase,
    long? MaxStockLevelBase = null, string BaseUnit = "", StockDisplayPackaging? DisplayPackaging = null,
    StockPackagingSummary? Packaging = null);

public sealed record ExpiredLotItem(Guid Id, string? LotNumber, DateOnly? ExpiryDate);

public sealed record ExpireDueLotsResponse(int ExpiredLotCount, IReadOnlyList<ExpiredLotItem> Lots);
