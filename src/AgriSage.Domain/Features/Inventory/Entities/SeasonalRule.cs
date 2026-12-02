using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Inventory.Enums;

namespace AgriSage.Domain.Features.Inventory.Entities;

public sealed class SeasonalRule : SoftDeletableEntity, IHasConcurrencyVersion
{
    private readonly List<SeasonalRuleItem> _items = [];
    private SeasonalRule() { }
    public SeasonalRule(Guid storeId, string name, string cropType, string? region, DateOnly startsOn,
        DateOnly endsOn, int prepareDays)
    {
        StoreId = storeId;
        Update(name, cropType, region, startsOn, endsOn, prepareDays, true);
    }
    public Guid StoreId { get; private set; }
    public string Name { get; private set; } = null!;
    public string CropType { get; private set; } = null!;
    public string? Region { get; private set; }
    public DateOnly StartsOn { get; private set; }
    public DateOnly EndsOn { get; private set; }
    public int PrepareDays { get; private set; }
    // Persisted for compatibility with databases created before the planning rules changed.
    private decimal DemandFactor { get; set; } = 1m;
    public bool IsActive { get; private set; }
    public long Version { get; private set; }
    public IReadOnlyCollection<SeasonalRuleItem> Items => _items.AsReadOnly();
    public void Update(string name, string cropType, string? region, DateOnly startsOn, DateOnly endsOn,
        int prepareDays, bool isActive)
    {
        if (endsOn < startsOn || prepareDays is < 0 or > 90)
            throw new DomainException("Invalid season dates or preparation days.");
        Name = Guard.NotNullOrWhiteSpace(name).Trim();
        CropType = Guard.NotNullOrWhiteSpace(cropType).Trim();
        Region = string.IsNullOrWhiteSpace(region) ? null : region.Trim();
        StartsOn = startsOn; EndsOn = endsOn; PrepareDays = prepareDays;
        IsActive = isActive;
    }
    public void SetItems(IReadOnlyList<(Guid ProductId, long? Target, SeasonalPriority? Priority)> lines, Guid actor, DateTimeOffset now)
    {
        if (lines.Count == 0 || lines.Select(l => l.ProductId).Distinct().Count() != lines.Count
            || lines.Any(l => l.ProductId == Guid.Empty || l.Target < 0))
            throw new DomainException("A seasonal rule requires distinct products and nonnegative targets.");
        if (lines.Any(l => l.Priority is { } priority && !Enum.IsDefined(priority)))
            throw new DomainException("Invalid seasonal replenishment priority.");
        foreach (var item in _items.Where(i => !i.IsDeleted && lines.All(l => l.ProductId != i.StoreProductId)))
            item.RemoveFromAggregate(actor, now);
        foreach (var line in lines)
        {
            var item = _items.SingleOrDefault(i => !i.IsDeleted && i.StoreProductId == line.ProductId);
            if (item is null) _items.Add(new SeasonalRuleItem(Id, line.ProductId, line.Target, line.Priority ?? SeasonalPriority.Medium));
            else item.Configure(line.Target, line.Priority ?? item.Priority);
        }
    }
    public void Deactivate() => IsActive = false;
}

public sealed class SeasonalRuleItem : SoftDeletableChildEntity
{
    private SeasonalRuleItem() { }
    internal SeasonalRuleItem(Guid ruleId, Guid productId, long? target, SeasonalPriority priority)
    { SeasonalRuleId = ruleId; StoreProductId = productId; Configure(target, priority); }
    public Guid SeasonalRuleId { get; private set; }
    public Guid StoreProductId { get; private set; }
    public long? TargetStockLevelBase { get; private set; }
    public SeasonalPriority Priority { get; private set; }
    internal void Configure(long? target, SeasonalPriority priority)
    {
        if (target < 0) throw new DomainException("Seasonal stock target must be nonnegative.");
        TargetStockLevelBase = target;
        Priority = priority;
    }
}
