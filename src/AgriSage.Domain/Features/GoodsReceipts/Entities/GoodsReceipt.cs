using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.GoodsReceipts.Enums;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Domain.Features.Suppliers.Entities;

namespace AgriSage.Domain.Features.GoodsReceipts.Entities;

// Aggregate root for Goods Receipt Items. Draft and rejected receipts may be edited; confirmed receipts are
// immutable and corrected through reversal/adjustment. Inventory posting is not part of this entity.
public sealed class GoodsReceipt : SoftDeletableEntity
{
    private readonly List<GoodsReceiptItem> _items = [];

    private GoodsReceipt()
    {
    }

    public GoodsReceipt(
        Guid storeId,
        Guid supplierId,
        string receiptNumber,
        DateTimeOffset receivedAt,
        Guid receivedBy,
        GoodsReceiptSourceType sourceType,
        string? sourceFileName = null,
        string? sourceFileUrl = null,
        string? supplierInvoiceNumber = null,
        DateOnly? supplierInvoiceDate = null,
        string? note = null,
        Guid? receiptId = null,
        string? supplierDeliveryReference = null,
        Guid? purchasePlanId = null) : base(receiptId ?? TimeOrderedId.New())
    {
        StoreId = storeId;
        ReceiptNumber = Guard.NotNullOrWhiteSpace(receiptNumber);
        SourceType = sourceType;
        CreatedBy = receivedBy;
        SourceFileName = sourceFileName;
        SourceFileUrl = sourceFileUrl;
        Status = GoodsReceiptStatus.Draft;
        PurchasePlanId = purchasePlanId;
        UpdateHeader(supplierId, supplierInvoiceNumber, supplierInvoiceDate, receivedAt, receivedBy, note, supplierDeliveryReference);
    }

    public Guid StoreId { get; private set; }

    public Guid SupplierId { get; private set; }

    public Supplier Supplier { get; private set; } = null!;

    public string ReceiptNumber { get; private set; } = null!;

    public string? SupplierInvoiceNumber { get; private set; }
    public string? SupplierDeliveryReference { get; private set; }
    public Guid? PurchasePlanId { get; private set; }

    public DateOnly? SupplierInvoiceDate { get; private set; }

    public DateTimeOffset ReceivedAt { get; private set; }

    public Guid ReceivedBy { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public GoodsReceiptSourceType SourceType { get; private set; }

    public string? SourceFileName { get; private set; }

    public string? SourceFileUrl { get; private set; }

    public GoodsReceiptStatus Status { get; private set; }

    public decimal SubtotalAmount { get; private set; }

    public decimal TotalAmount { get; private set; }

    public string? Note { get; private set; }

    public DateTimeOffset? ConfirmedAt { get; private set; }

    public Guid? ConfirmedBy { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public Guid? CancelledBy { get; private set; }

    public string? CancelReason { get; private set; }

    public string? RejectionReason { get; private set; }

    public IReadOnlyCollection<GoodsReceiptItem> Items => _items.AsReadOnly();

    public void MarkReversed()
    {
        if (Status != GoodsReceiptStatus.Confirmed)
            throw new DomainException("Only a confirmed receipt can be reversed.");
        Status = GoodsReceiptStatus.Reversed;
    }

    public void UpdateHeader(
        Guid supplierId,
        string? supplierInvoiceNumber,
        DateOnly? supplierInvoiceDate,
        DateTimeOffset receivedAt,
        Guid receivedBy,
        string? note,
        string? supplierDeliveryReference = null)
    {
        EnsureEditable();

        SupplierId = supplierId;
        SupplierInvoiceNumber = supplierInvoiceNumber;
        SupplierDeliveryReference = supplierDeliveryReference;
        SupplierInvoiceDate = supplierInvoiceDate;
        ReceivedAt = receivedAt.ToUniversalTime();
        ReceivedBy = receivedBy;
        Note = note;
    }

    // Conversion is snapshotted from the packaging itself, never taken from client input.
    // Lot/expiry requirements (Product flags) are validated by the receiving workflow.
    public GoodsReceiptItem AddItem(
        StoreProduct storeProduct,
        ProductPackaging productPackaging,
        long receivedQuantity,
        decimal purchaseUnitCost,
        string? supplierLotNumber = null,
        DateOnly? manufacturingDate = null,
        DateOnly? expiryDate = null,
        string? note = null, long rejectedQuantity = 0, string? qualityNote = null)
    {
        EnsureEditable();

        if (storeProduct.IsDeleted || productPackaging.IsDeleted)
        {
            throw new DomainException("Cannot receive a deleted store product or packaging.");
        }

        productPackaging.EnsureBelongsTo(storeProduct);

        var item = new GoodsReceiptItem(
            Id,
            storeProduct.Id,
            productPackaging.Id,
            productPackaging.ConversionToBase,
            receivedQuantity,
            purchaseUnitCost,
            supplierLotNumber,
            manufacturingDate,
            expiryDate,
            note, rejectedQuantity, qualityNote);

        _items.Add(item);
        RecalculateTotals();

        return item;
    }

    public void UpdateItem(
        Guid itemId,
        long receivedQuantity,
        decimal purchaseUnitCost,
        string? supplierLotNumber,
        DateOnly? manufacturingDate,
        DateOnly? expiryDate,
        string? note, long rejectedQuantity = 0, string? qualityNote = null)
    {
        EnsureEditable();

        GetActiveItem(itemId)
            .Update(receivedQuantity, purchaseUnitCost, supplierLotNumber, manufacturingDate, expiryDate, note, rejectedQuantity, qualityNote);

        RecalculateTotals();
    }

    public void RemoveItem(Guid itemId, Guid? deletedBy, DateTimeOffset deletedAt)
    {
        EnsureEditable();

        GetActiveItem(itemId).RemoveFromAggregate(deletedBy, deletedAt);

        RecalculateTotals();
    }

    public void SubmitForApproval()
    {
        EnsureEditable();

        if (_items.All(item => item.IsDeleted))
            throw new DomainException($"Goods receipt '{ReceiptNumber}' needs at least one item before submission.");

        Status = GoodsReceiptStatus.PendingApproval;
        RejectionReason = null;
    }

    public void Reject(string reason)
    {
        EnsurePendingApproval();

        RejectionReason = Guard.NotNullOrWhiteSpace(reason);
        Status = GoodsReceiptStatus.Rejected;
    }

    public void ReturnRejected(Guid itemId, long quantity, bool requestReplacement)
    {
        if (Status != GoodsReceiptStatus.Confirmed)
            throw new DomainException("Chỉ xử lý hàng lỗi trên phiếu đã xác nhận.");
        GetActiveItem(itemId).ReturnRejected(quantity, requestReplacement);
    }

    // The Inventory Lot of every active item is resolved by the confirmation workflow and passed in (item id → lot id);
    // an item without a lot, or an unknown item id, is rejected before anything changes.
    public void Confirm(Guid confirmedBy, DateTimeOffset confirmedAt, IReadOnlyDictionary<Guid, Guid> inventoryLotIdsByItemId)
    {
        EnsurePendingApproval();

        var activeItems = _items.Where(i => !i.IsDeleted).ToList();
        if (activeItems.Count == 0)
        {
            throw new DomainException($"Goods receipt '{ReceiptNumber}' has no items to confirm.");
        }

        if (inventoryLotIdsByItemId.Keys.Any(id => activeItems.All(i => i.Id != id)))
        {
            throw new DomainException($"Goods receipt '{ReceiptNumber}': a lot was supplied for an unknown item.");
        }

        if (activeItems.Any(i => i.AcceptedQuantity > 0 && !inventoryLotIdsByItemId.ContainsKey(i.Id)))
        {
            throw new DomainException($"Goods receipt '{ReceiptNumber}': every item needs an inventory lot to be confirmed.");
        }

        foreach (var item in activeItems.Where(i => i.AcceptedQuantity > 0))
        {
            item.AssignLot(inventoryLotIdsByItemId[item.Id]);
        }

        Status = GoodsReceiptStatus.Confirmed;
        ConfirmedBy = confirmedBy;
        ConfirmedAt = confirmedAt;
    }

    // Editable receipts can be cancelled; confirmed receipts are corrected via reversal/adjustment.
    public void Cancel(Guid cancelledBy, DateTimeOffset cancelledAt, string? reason = null)
    {
        EnsureEditable();

        Status = GoodsReceiptStatus.Cancelled;
        CancelledBy = cancelledBy;
        CancelledAt = cancelledAt;
        CancelReason = reason;
    }

    protected override void EnsureCanBeDeleted() => EnsureEditable();

    private void EnsureEditable()
    {
        if (Status is not (GoodsReceiptStatus.Draft or GoodsReceiptStatus.Rejected))
        {
            throw new DomainException($"Goods receipt '{ReceiptNumber}' is {Status}; only draft or rejected receipts can be changed.");
        }
    }

    private void EnsurePendingApproval()
    {
        if (Status != GoodsReceiptStatus.PendingApproval)
            throw new DomainException($"Goods receipt '{ReceiptNumber}' must be submitted for approval first.");
    }

    private GoodsReceiptItem GetActiveItem(Guid itemId) =>
        _items.SingleOrDefault(i => i.Id == itemId && !i.IsDeleted)
        ?? throw new DomainException($"Item '{itemId}' was not found on goods receipt '{ReceiptNumber}'.");

    // No tax/discount/fee columns exist, so total equals subtotal.
    private void RecalculateTotals()
    {
        SubtotalAmount = _items.Where(i => !i.IsDeleted).Sum(i => i.LineTotalAmount);
        TotalAmount = SubtotalAmount;
    }
}
