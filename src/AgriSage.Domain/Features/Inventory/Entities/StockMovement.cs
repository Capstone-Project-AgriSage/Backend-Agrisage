using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Inventory.Enums;

namespace AgriSage.Domain.Features.Inventory.Entities;

// Header of an auditable physical inventory movement. Only POSTED movements affect inventory;
// POSTED movements and their items are immutable and are corrected by REVERSAL movements.
public sealed class StockMovement : SoftDeletableEntity
{
    private readonly List<StockMovementItem> _items = [];

    private StockMovement()
    {
    }

    public StockMovement(
        Guid storeId,
        string movementNumber,
        StockMovementType movementType,
        DateTimeOffset occurredAt,
        Guid createdBy,
        Guid? goodsReceiptId = null,
        Guid? orderId = null,
        Guid? deliveryId = null,
        Guid? stocktakeId = null,
        Guid? salesReturnId = null,
        Guid? reversalOfMovementId = null,
        string? reasonCode = null,
        string? reason = null)
    {
        if ((movementType == StockMovementType.Reversal) != (reversalOfMovementId is not null))
        {
            throw new DomainException("A REVERSAL movement, and only a REVERSAL movement, references the reversed movement.");
        }

        StoreId = storeId;
        MovementNumber = Guard.NotNullOrWhiteSpace(movementNumber);
        MovementType = movementType;
        Status = StockMovementStatus.Draft;
        OccurredAt = occurredAt;
        CreatedBy = createdBy;
        GoodsReceiptId = goodsReceiptId;
        OrderId = orderId;
        DeliveryId = deliveryId;
        StocktakeId = stocktakeId;
        SalesReturnId = salesReturnId;
        ReversalOfMovementId = reversalOfMovementId;
        ReasonCode = reasonCode;
        Reason = reason;
    }

    public Guid StoreId { get; private set; }

    public string MovementNumber { get; private set; } = null!;

    public StockMovementType MovementType { get; private set; }

    public StockMovementStatus Status { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public Guid? GoodsReceiptId { get; private set; }

    public Guid? OrderId { get; private set; }

    public Guid? DeliveryId { get; private set; }

    public Guid? StocktakeId { get; private set; }

    // FK to sales_returns (entity introduced in a later task).
    public Guid? SalesReturnId { get; private set; }

    public Guid? ReversalOfMovementId { get; private set; }

    // Reason code values are examples only in the database design.
    public string? ReasonCode { get; private set; }

    public string? Reason { get; private set; }

    public Guid CreatedBy { get; private set; }

    public DateTimeOffset? PostedAt { get; private set; }

    public Guid? PostedBy { get; private set; }

    public IReadOnlyCollection<StockMovementItem> Items => _items.AsReadOnly();

    public StockMovementItem AddItem(Guid inventoryLotId, LotBalanceChange change, string? note = null,
        Guid? goodsReceiptItemId = null)
    {
        EnsureStatus(StockMovementStatus.Draft);
        EnsureDirectionMatchesType(change.QuantityDelta);

        var item = new StockMovementItem(Id, inventoryLotId, change, note, goodsReceiptItemId);
        _items.Add(item);

        return item;
    }

    public void Post(Guid postedBy, DateTimeOffset postedAt)
    {
        EnsureStatus(StockMovementStatus.Draft);

        if (!_items.Any(i => !i.IsDeleted))
        {
            throw new DomainException($"Stock movement '{MovementNumber}' has no items to post.");
        }
        if (_items.Any(i => !i.IsDeleted && i.QuantityOnHandAfter is null))
            throw new DomainException("Pending disposal snapshots must be finalized before posting.");

        Status = StockMovementStatus.Posted;
        PostedBy = postedBy;
        PostedAt = postedAt;
    }

    public void AddPendingDisposal(Guid lotId, long quantity, decimal unitCost, decimal estimatedValue, string? packages = null)
    {
        EnsureStatus(StockMovementStatus.Draft);
        EnsureDisposal();
        Guard.Positive(quantity);
        if (_items.Count != 0) throw new DomainException("A disposal request contains exactly one lot.");
        _items.Add(new StockMovementItem(Id, lotId,
            new(-quantity, unitCost, estimatedValue, 0, 0), packages, null, pending: true));
    }

    public void AddPendingAdjustment(Guid lotId, long delta, decimal cost, decimal value, string snapshot)
    {
        EnsureStatus(StockMovementStatus.Draft);
        EnsureAdjustmentRequest();
        EnsureDirectionMatchesType(delta);
        _items.Add(new StockMovementItem(Id, lotId, new(delta, cost, value, 0, 0), snapshot, null, pending: true));
    }

    public void FinalizeAdjustment(Guid lotId, LotBalanceChange change)
    {
        EnsureStatus(StockMovementStatus.Draft);
        EnsureAdjustmentRequest();
        _items.Single(i => i.InventoryLotId == lotId).FinalizeDisposal(change);
    }

    public void RecordAdjustmentDecision(Guid lotId, string metadata)
    {
        EnsureStatus(StockMovementStatus.Draft);
        EnsureAdjustmentRequest();
        _items.Single(i => i.InventoryLotId == lotId).SetDraftMetadata(metadata);
    }

    private void EnsureAdjustmentRequest()
    {
        if (MovementType is not (StockMovementType.AdjustmentIn or StockMovementType.AdjustmentOut)
            || ReasonCode?.StartsWith("REQUEST_") != true)
            throw new DomainException("This movement is not an adjustment request.");
    }

    public void ConfirmDisposal(Guid postedBy, DateTimeOffset postedAt, LotBalanceChange actualChange)
    {
        EnsureStatus(StockMovementStatus.Draft);
        EnsureDisposal();
        if (_items.Count != 1) throw new DomainException("A disposal request contains exactly one lot.");
        _items[0].FinalizeDisposal(actualChange);
        Post(postedBy, postedAt);
    }

    private void EnsureDisposal()
    {
        if (MovementType != StockMovementType.AdjustmentOut || ReasonCode is not
            ("DISPOSAL_EXPIRED" or "DISPOSAL_DAMAGED" or "DISPOSAL_LOST" or "DISPOSAL_OTHER"))
            throw new DomainException("This movement is not a disposal request.");
    }

    public void Cancel()
    {
        EnsureStatus(StockMovementStatus.Draft);
        Status = StockMovementStatus.Cancelled;
    }

    // Called when a REVERSAL movement for this movement is posted.
    public void MarkReversed()
    {
        EnsureStatus(StockMovementStatus.Posted);
        Status = StockMovementStatus.Reversed;
    }

    protected override void EnsureCanBeDeleted() => EnsureStatus(StockMovementStatus.Draft);

    private void EnsureDirectionMatchesType(long quantityDelta)
    {
        var valid = MovementType switch
        {
            StockMovementType.StockIn or StockMovementType.ReturnIn or StockMovementType.AdjustmentIn => quantityDelta > 0,
            StockMovementType.Sale or StockMovementType.AdjustmentOut => quantityDelta < 0,
            _ => quantityDelta != 0
        };

        if (!valid)
        {
            throw new DomainException($"Quantity delta {quantityDelta} does not match movement type {MovementType}.");
        }
    }

    private void EnsureStatus(StockMovementStatus expected)
    {
        if (Status != expected)
        {
            throw new DomainException($"Stock movement '{MovementNumber}' is {Status}; expected {expected}.");
        }
    }
}
