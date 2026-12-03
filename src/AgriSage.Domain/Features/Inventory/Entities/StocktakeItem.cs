using AgriSage.Domain.Common;

namespace AgriSage.Domain.Features.Inventory.Entities;

// One counted Lot in a Stocktake. Created, counted and refreshed only through Stocktake.
// snapshot_at = when the system quantity was taken; snapshot_movement_count = the posted stock movement items of its Lot
// with posted_at <= snapshot_at seen at that moment (database design §35.24). The line is stale when more such items
// exist through counted_at, or a different Stocktake adjusted the Lot after the count.
public sealed class StocktakeItem : SoftDeletableChildEntity
{
    private StocktakeItem()
    {
    }

    internal StocktakeItem(
        Guid stocktakeId,
        Guid inventoryLotId,
        long systemQuantitySnapshot,
        DateTimeOffset snapshotAt,
        int snapshotMovementCount,
        decimal? unitCostSnapshot)
    {
        StocktakeId = stocktakeId;
        InventoryLotId = inventoryLotId;
        SystemQuantitySnapshot = Guard.NotNegative(systemQuantitySnapshot);
        SnapshotAt = snapshotAt;
        SnapshotMovementCount = (int)Guard.NotNegative(snapshotMovementCount);
        UnitCostSnapshot = unitCostSnapshot is null ? null : Guard.UnitCost(unitCostSnapshot.Value);
    }

    public Guid StocktakeId { get; private set; }

    public Guid InventoryLotId { get; private set; }

    public long SystemQuantitySnapshot { get; private set; }

    public DateTimeOffset SnapshotAt { get; private set; }

    public int SnapshotMovementCount { get; private set; }

    public long? CountedQuantity { get; private set; }

    public long? DifferenceQuantity { get; private set; }

    public decimal? UnitCostSnapshot { get; private set; }

    public decimal? DifferenceCostValue { get; private set; }

    public Guid? CountedBy { get; private set; }

    public DateTimeOffset? CountedAt { get; private set; }

    // Reason code values are examples only in the database design.
    public string? ReasonCode { get; private set; }

    public string? Note { get; private set; }

    public bool IsCounted => CountedQuantity is not null;

    internal void RestorePreview() => Restore();

    internal void RecordCount(
        long countedQuantity,
        Guid countedBy,
        DateTimeOffset countedAt,
        string? reasonCode,
        string? note,
        decimal? unitCost = null)
    {
        // A zero-stock snapshot has no average cost. Staff may supply its valuation while counting;
        // an existing stock snapshot's cost remains fixed. Omitted cost preserves a prior positive count's value.
        if (SystemQuantitySnapshot == 0)
        {
            if (countedQuantity == 0)
                UnitCostSnapshot = null;
            else if (unitCost is { } cost)
                UnitCostSnapshot = Guard.UnitCost(cost);
        }

        if (CountedQuantity != countedQuantity)
        {
            CountedBy = countedBy;
            CountedAt = countedAt;
        }
        CountedQuantity = Guard.NotNegative(countedQuantity);
        DifferenceQuantity = countedQuantity - SystemQuantitySnapshot;
        DifferenceCostValue = UnitCostSnapshot is null ? null : DifferenceQuantity * UnitCostSnapshot;
        ReasonCode = reasonCode;
        Note = note;
    }

    // Takes a new snapshot of a stale line and clears its count, so only this Lot is counted again.
    internal void Refresh(long systemQuantitySnapshot, decimal? unitCostSnapshot, DateTimeOffset snapshotAt, int snapshotMovementCount)
    {
        SystemQuantitySnapshot = Guard.NotNegative(systemQuantitySnapshot);
        UnitCostSnapshot = unitCostSnapshot is null ? null : Guard.UnitCost(unitCostSnapshot.Value);
        SnapshotAt = snapshotAt;
        SnapshotMovementCount = (int)Guard.NotNegative(snapshotMovementCount);
        CountedQuantity = null;
        DifferenceQuantity = null;
        DifferenceCostValue = null;
        CountedBy = null;
        CountedAt = null;
        ReasonCode = null;
        Note = null;
    }
}
