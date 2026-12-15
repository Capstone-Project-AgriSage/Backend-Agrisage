using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Products.Entities;

namespace AgriSage.Domain.Features.GoodsReceipts.Entities;

// Created, changed and removed only through GoodsReceipt, which enforces DRAFT-only editing.
public sealed class GoodsReceiptItem : SoftDeletableChildEntity
{
    private GoodsReceiptItem()
    {
    }

    internal GoodsReceiptItem(
        Guid goodsReceiptId,
        Guid storeProductId,
        Guid productPackagingId,
        long conversionToBaseSnapshot,
        long receivedQuantity,
        decimal purchaseUnitCost,
        string? supplierLotNumber,
        DateOnly? manufacturingDate,
        DateOnly? expiryDate,
        string? note, long rejectedQuantity = 0, string? qualityNote = null)
    {
        GoodsReceiptId = goodsReceiptId;
        StoreProductId = storeProductId;
        ProductPackagingId = productPackagingId;
        ConversionToBaseSnapshot = Guard.Positive(conversionToBaseSnapshot);
        Update(receivedQuantity, purchaseUnitCost, supplierLotNumber, manufacturingDate, expiryDate, note, rejectedQuantity, qualityNote);
    }

    public Guid GoodsReceiptId { get; private set; }

    public Guid StoreProductId { get; private set; }

    public StoreProduct StoreProduct { get; private set; } = null!;

    public Guid ProductPackagingId { get; private set; }

    public ProductPackaging ProductPackaging { get; private set; } = null!;

    public long ReceivedQuantity { get; private set; }

    public long RejectedQuantity { get; private set; }
    public string? QualityNote { get; private set; }
    public long AcceptedQuantity => ReceivedQuantity - RejectedQuantity;
    public long ReturnedRejectedQuantity { get; private set; }
    public long ReplacementRequestedQuantity { get; private set; }
    public long PendingRejectedQuantity => RejectedQuantity - ReturnedRejectedQuantity;

    public long ConversionToBaseSnapshot { get; private set; }

    public long BaseQuantity { get; private set; }

    public decimal PurchaseUnitCost { get; private set; }

    public decimal BaseUnitCost { get; private set; }

    public decimal LineTotalAmount { get; private set; }

    public string? SupplierLotNumber { get; private set; }

    public DateOnly? ManufacturingDate { get; private set; }

    public DateOnly? ExpiryDate { get; private set; }

    // NULL while DRAFT; resolved by the confirmation workflow (later task).
    public Guid? InventoryLotId { get; private set; }

    public string? Note { get; private set; }

    internal void AssignLot(Guid inventoryLotId) => InventoryLotId = inventoryLotId;

    internal void ReturnRejected(long quantity, bool requestReplacement)
    {
        if (quantity <= 0 || quantity > PendingRejectedQuantity)
            throw new DomainException("Số lượng xử lý phải lớn hơn 0 và không vượt số hàng lỗi còn chờ xử lý.");
        ReturnedRejectedQuantity += quantity;
        if (requestReplacement) ReplacementRequestedQuantity += quantity;
    }

    internal void Update(
        long receivedQuantity,
        decimal purchaseUnitCost,
        string? supplierLotNumber,
        DateOnly? manufacturingDate,
        DateOnly? expiryDate,
        string? note, long rejectedQuantity = 0, string? qualityNote = null)
    {
        if (rejectedQuantity < 0 || rejectedQuantity > receivedQuantity)
            throw new DomainException("Số lượng lỗi phải từ 0 đến số lượng thực nhận.");
        ReceivedQuantity = Guard.Positive(receivedQuantity);
        RejectedQuantity = rejectedQuantity;
        QualityNote = qualityNote;
        PurchaseUnitCost = Guard.NonNegativeMoney(purchaseUnitCost);

        BaseQuantity = checked(AcceptedQuantity * ConversionToBaseSnapshot);
        BaseUnitCost = CostRounding.RoundUnitCost(PurchaseUnitCost / ConversionToBaseSnapshot);

        // Exact: quantity × a whole-dong cost needs no rounding.
        LineTotalAmount = AcceptedQuantity * PurchaseUnitCost;

        SupplierLotNumber = supplierLotNumber;
        ManufacturingDate = manufacturingDate;
        ExpiryDate = expiryDate;
        Note = note;
    }
}
