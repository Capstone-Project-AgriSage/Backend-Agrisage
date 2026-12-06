using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Inventory.Enums;

namespace AgriSage.Domain.Features.Inventory.Entities;

// Inventory count session: Draft → InProgress → PendingApproval → Approved.
// A pending sheet may be returned for a fresh count. Only approval posts adjustments.
public sealed class Stocktake : SoftDeletableEntity
{
    private readonly List<StocktakeItem> _items = [];

    private Stocktake()
    {
    }

    public Stocktake(Guid storeId, string stocktakeNumber, Guid createdBy, string? note = null)
    {
        StoreId = storeId;
        StocktakeNumber = Guard.NotNullOrWhiteSpace(stocktakeNumber);
        CreatedBy = createdBy;
        Note = note;
        Status = StocktakeStatus.Draft;
    }

    public Guid StoreId { get; private set; }

    public string StocktakeNumber { get; private set; } = null!;

    public StocktakeStatus Status { get; private set; }

    public DateTimeOffset? StartedAt { get; private set; }

    public Guid? StartedBy { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public Guid? CompletedBy { get; private set; }

    public string? Note { get; private set; }
    public string? RecountReason { get; private set; }

    public Guid CreatedBy { get; private set; }

    public Guid[]? ScopeProductIds { get; private set; }
    public Guid? CategoryId { get; private set; }
    public Guid? AssignedTo { get; private set; }
    public string? Reason { get; private set; }
    public bool IncludeEmptyLots { get; private set; }
    public bool BlindCounting { get; private set; }

    public void Configure(Guid[]? productIds, Guid? categoryId, Guid? assignedTo, string? reason,
        bool includeEmptyLots, bool blindCounting)
    {
        EnsureStatus(StocktakeStatus.Draft);
        ScopeProductIds = productIds;
        CategoryId = categoryId;
        AssignedTo = assignedTo;
        Reason = reason;
        IncludeEmptyLots = includeEmptyLots;
        BlindCounting = blindCounting;
    }

    public IReadOnlyCollection<StocktakeItem> Items => _items.AsReadOnly();

    // snapshotAt and snapshotMovementCount: taken with systemQuantitySnapshot after locking the Lot balance (database
    // design §35.24).
    public StocktakeItem AddItem(
        Guid inventoryLotId,
        long systemQuantitySnapshot,
        DateTimeOffset snapshotAt,
        int snapshotMovementCount,
        decimal? unitCostSnapshot = null)
    {
        EnsureStatus(StocktakeStatus.Draft);
        return AddLine(inventoryLotId, systemQuantitySnapshot, snapshotAt, snapshotMovementCount, unitCostSnapshot);
    }

    public StocktakeItem AddDiscoveredLot(Guid inventoryLotId, long systemQuantitySnapshot,
        DateTimeOffset snapshotAt, int snapshotMovementCount, decimal? unitCostSnapshot)
    {
        EnsureStatus(StocktakeStatus.InProgress);
        return AddLine(inventoryLotId, systemQuantitySnapshot, snapshotAt, snapshotMovementCount, unitCostSnapshot);
    }

    private StocktakeItem AddLine(Guid inventoryLotId, long systemQuantitySnapshot,
        DateTimeOffset snapshotAt, int snapshotMovementCount, decimal? unitCostSnapshot)
    {
        if (ActiveItems.Any(i => i.InventoryLotId == inventoryLotId))
        {
            throw new DomainException($"Stocktake '{StocktakeNumber}' already counts this inventory lot.");
        }

        var item = new StocktakeItem(Id, inventoryLotId, systemQuantitySnapshot, snapshotAt, snapshotMovementCount, unitCostSnapshot);
        _items.Add(item);

        return item;
    }

    public void RemovePreviewItem(Guid itemId, Guid? deletedBy, DateTimeOffset deletedAt)
    {
        EnsureStatus(StocktakeStatus.Draft);
        var item = ActiveItems.SingleOrDefault(i => i.Id == itemId)
            ?? throw new DomainException("Stocktake line not found.");
        item.RemoveFromAggregate(deletedBy, deletedAt);
    }

    public void EnsureCanStart()
    {
        if (Status is not (StocktakeStatus.Draft or StocktakeStatus.RecountRequired))
            throw new DomainException("Only a draft or recount-required stocktake can be started.");
    }

    public void Start(Guid startedBy, DateTimeOffset startedAt)
    {
        EnsureCanStart();
        if (!ActiveItems.Any())
        {
            throw new DomainException($"Stocktake '{StocktakeNumber}' has no lines to count.");
        }

        Status = StocktakeStatus.InProgress;
        StartedBy = startedBy;
        StartedAt = startedAt;
    }

    public void RecordCount(
        Guid itemId,
        long countedQuantity,
        Guid countedBy,
        DateTimeOffset countedAt,
        string? reasonCode = null,
        string? note = null,
        decimal? unitCost = null)
    {
        EnsureStatus(StocktakeStatus.InProgress);

        var item = ActiveItems.SingleOrDefault(i => i.Id == itemId)
            ?? throw new DomainException($"Line '{itemId}' was not found on stocktake '{StocktakeNumber}'.");

        item.RecordCount(countedQuantity, countedBy, countedAt, reasonCode, note, unitCost);
    }

    // A stale line (a movement for its Lot was posted between snapshot and count, decided by the use case) is
    // snapshotted again and its count cleared, so staff count only that Lot again (database design §35.24).
    public void RefreshItem(
        Guid itemId,
        long systemQuantitySnapshot,
        DateTimeOffset snapshotAt,
        int snapshotMovementCount,
        decimal? unitCostSnapshot = null)
    {
        EnsureStatus(StocktakeStatus.InProgress);

        var item = ActiveItems.SingleOrDefault(i => i.Id == itemId)
            ?? throw new DomainException($"Line '{itemId}' was not found on stocktake '{StocktakeNumber}'.");

        item.Refresh(systemQuantitySnapshot, unitCostSnapshot, snapshotAt, snapshotMovementCount);
    }

    public void Submit()
    {
        EnsureStatus(StocktakeStatus.InProgress);

        if (ActiveItems.Any(i => !i.IsCounted))
        {
            throw new DomainException($"Stocktake '{StocktakeNumber}' has uncounted lines.");
        }

        Status = StocktakeStatus.PendingApproval;
    }

    public void RequireRecount(string? reason = null)
    {
        EnsureStatus(StocktakeStatus.PendingApproval);
        Status = StocktakeStatus.RecountRequired;
        RecountReason = reason;
    }

    public void ResetForRecount(Guid itemId, long quantity, DateTimeOffset at, int movementCount, decimal? unitCost)
    {
        EnsureStatus(StocktakeStatus.RecountRequired);
        ResetSnapshotBeforeStart(itemId, quantity, at, movementCount, unitCost);
    }

    public void ResetSnapshotBeforeStart(Guid itemId, long quantity, DateTimeOffset at, int movementCount, decimal? unitCost)
    {
        if (Status is not (StocktakeStatus.Draft or StocktakeStatus.RecountRequired))
            throw new DomainException("Only draft or recount-required stocktakes can refresh their initial snapshot.");
        var item = ActiveItems.SingleOrDefault(i => i.Id == itemId)
            ?? throw new DomainException("Stocktake line not found.");
        item.Refresh(quantity, unitCost, at, movementCount);
    }

    public void RestorePreviewItem(StocktakeItem item, long quantity, DateTimeOffset at, int movementCount, decimal? unitCost)
    {
        EnsureStatus(StocktakeStatus.InProgress);
        if (item.StocktakeId != Id || ActiveItems.Any(i => i.InventoryLotId == item.InventoryLotId))
            throw new DomainException("This lot does not belong to the current stocktake.");
        item.RestorePreview();
        item.Refresh(quantity, unitCost, at, movementCount);
    }

    public void Complete(Guid completedBy, DateTimeOffset completedAt)
    {
        EnsureStatus(StocktakeStatus.PendingApproval);
        if (ActiveItems.Any(i => !i.IsCounted))
            throw new DomainException("Every lot must be counted before approval.");
        Status = StocktakeStatus.Approved;
        CompletedBy = completedBy;
        CompletedAt = completedAt;
    }

    public void Cancel()
    {
        if (Status is not (StocktakeStatus.Draft or StocktakeStatus.InProgress or StocktakeStatus.PendingApproval or StocktakeStatus.RecountRequired))
        {
            throw new DomainException($"Stocktake '{StocktakeNumber}' is {Status} and cannot be cancelled.");
        }

        Status = StocktakeStatus.Cancelled;
    }

    protected override void EnsureCanBeDeleted() => EnsureStatus(StocktakeStatus.Draft);

    private IEnumerable<StocktakeItem> ActiveItems => _items.Where(i => !i.IsDeleted);

    private void EnsureStatus(StocktakeStatus expected)
    {
        if (Status != expected)
        {
            throw new DomainException($"Stocktake '{StocktakeNumber}' is {Status}; expected {expected}.");
        }
    }
}
