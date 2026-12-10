using AgriSage.Domain.Common;

namespace AgriSage.Domain.Features.Inventory.Entities;

// Lot-level quantity and cost of one Stock Movement. Created only through StockMovement.
public sealed class StockMovementItem : SoftDeletableChildEntity
{
    private StockMovementItem()
    {
    }

    internal StockMovementItem(Guid stockMovementId, Guid inventoryLotId, LotBalanceChange change, string? note,
        Guid? goodsReceiptItemId, bool pending = false)
    {
        StockMovementId = stockMovementId;
        InventoryLotId = inventoryLotId;
        QuantityDeltaBase = change.QuantityDelta;
        UnitCostSnapshot = Guard.UnitCost(change.UnitCost);
        TotalCostSnapshot = Guard.NotNegative(change.TotalCost);
        QuantityOnHandAfter = pending ? null : change.QuantityOnHandAfter;
        TotalCostValueAfter = pending ? null : change.TotalCostValueAfter;
        Note = note;
        GoodsReceiptItemId = goodsReceiptItemId;
    }

    public Guid StockMovementId { get; private set; }

    public Guid InventoryLotId { get; private set; }
    public Guid? GoodsReceiptItemId { get; private set; }

    // Positive = stock increase, negative = stock decrease.
    public long QuantityDeltaBase { get; private set; }

    public decimal UnitCostSnapshot { get; private set; }

    public decimal TotalCostSnapshot { get; private set; }

    public long? QuantityOnHandAfter { get; private set; }

    public decimal? TotalCostValueAfter { get; private set; }

    public string? Note { get; private set; }

    internal void SetDraftMetadata(string metadata) => Note = metadata;

    // Only the draft aggregate may replace a provisional snapshot when physical stock is issued.
    internal void FinalizeDisposal(LotBalanceChange change)
    {
        if (change.QuantityDelta != QuantityDeltaBase || QuantityOnHandAfter is not null)
            throw new AgriSage.Domain.Common.Exceptions.DomainException("The disposal quantity or posting state changed.");
        UnitCostSnapshot = Guard.UnitCost(change.UnitCost);
        TotalCostSnapshot = Guard.NotNegative(change.TotalCost);
        QuantityOnHandAfter = change.QuantityOnHandAfter;
        TotalCostValueAfter = change.TotalCostValueAfter;
    }
}
