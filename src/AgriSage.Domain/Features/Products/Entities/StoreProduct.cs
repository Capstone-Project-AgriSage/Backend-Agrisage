using AgriSage.Domain.Common;

namespace AgriSage.Domain.Features.Products.Entities;

public sealed class StoreProduct : SoftDeletableEntity
{
    private StoreProduct()
    {
    }

    public StoreProduct(Guid storeId, Guid productId, string? storeSku = null, long? minStockLevelBase = null)
    {
        StoreId = storeId;
        ProductId = productId;
        UpdateSettings(storeSku, minStockLevelBase);
        IsSellable = true;
        IsActive = true;
    }

    public Guid StoreId { get; private set; }

    public Guid ProductId { get; private set; }

    public Product Product { get; private set; } = null!;

    public string? StoreSku { get; private set; }

    // Base-unit quantity.
    public long? MinStockLevelBase { get; private set; }

    public bool ReplenishmentEnabled { get; private set; } = true;
    public long? TargetStockLevelBase { get; private set; }
    public int LeadTimeDays { get; private set; } = 7;
    public long SafetyStockBase { get; private set; }
    public bool AutoSafetyStock { get; private set; }

    public void ConfigureAutoSafetyStock(bool enabled) => AutoSafetyStock = enabled;
    public int TargetCoverageDays { get; private set; } = 14;
    public string ReplenishmentMethod { get; private set; } = "MIN_MAX";
    // Legacy columns retained for existing data. Planning does not use these values.
    public long? MinimumOrderQuantityBase { get; private set; }
    public long? OrderMultipleBase { get; private set; }
    public Guid? PreferredSupplierId { get; private set; }
    public long? FallbackMinStockLevelBase { get; private set; }
    public long? MaxStockLevelBase { get; private set; }

    public void ConfigureMaximumStock(long? maximum)
    {
        if (maximum < 0 || maximum < MinStockLevelBase)
            throw new AgriSage.Domain.Common.Exceptions.DomainException("Maximum stock must be nonnegative and at least the minimum stock.");
        MaxStockLevelBase = maximum;
    }

    public void ConfigureReplenishment(bool enabled, long? target, int leadTimeDays, long safety, int coverageDays)
    {
        if (target < 0 || safety < 0 || leadTimeDays is < 0 or > 365 || coverageDays is < 1 or > 90
            || (target.HasValue && MinStockLevelBase.HasValue && target < MinStockLevelBase))
            throw new AgriSage.Domain.Common.Exceptions.DomainException("Invalid replenishment settings: target must cover minimum stock and quantities must be nonnegative.");
        ReplenishmentEnabled = enabled;
        TargetStockLevelBase = target;
        LeadTimeDays = leadTimeDays;
        SafetyStockBase = safety;
        TargetCoverageDays = coverageDays;
    }

    public bool IsSellable { get; private set; }

    public void ConfigurePlanningMethod(string method, Guid? supplierId, long? fallbackMinStockLevelBase)
    {
        if (method is not ("MIN_MAX" or "DEMAND_BASED") || fallbackMinStockLevelBase is < 0)
            throw new AgriSage.Domain.Common.Exceptions.DomainException("Invalid replenishment method or fallback minimum.");
        ReplenishmentMethod = method;
        PreferredSupplierId = supplierId;
        FallbackMinStockLevelBase = fallbackMinStockLevelBase;
    }

    public bool IsActive { get; private set; }

    public void UpdateSettings(string? storeSku, long? minStockLevelBase)
    {
        StoreSku = storeSku;
        MinStockLevelBase = minStockLevelBase;
    }

    public void MarkSellable() => IsSellable = true;

    public void MarkNotSellable() => IsSellable = false;

    public void Activate() => IsActive = true;

    public void Deactivate() => IsActive = false;
}
