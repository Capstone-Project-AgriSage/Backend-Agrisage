using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;

namespace AgriSage.Domain.Features.Inventory.Entities;

public sealed class PurchasePlan : AuditableEntity
{
    private readonly List<PurchasePlanLine> _lines = [];
    private PurchasePlan() { }

    public PurchasePlan(Guid storeId, Guid supplierId, Guid createdBy, DateOnly expectedOn, string planNumber, string? note)
    {
        StoreId = storeId;
        SupplierId = supplierId;
        CreatedBy = createdBy;
        ExpectedOn = expectedOn;
        PlanNumber = Guard.NotNullOrWhiteSpace(planNumber);
        Note = note;
        Status = "DRAFT";
    }

    public Guid StoreId { get; private set; }
    public Guid SupplierId { get; private set; }
    public Guid CreatedBy { get; private set; }
    public string PlanNumber { get; private set; } = null!;
    public string? Note { get; private set; }
    public DateOnly ExpectedOn { get; private set; }
    public string Status { get; private set; } = null!;
    public DateTimeOffset? CommittedAt { get; private set; }
    public DateTimeOffset? OrderedAt { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }
    public IReadOnlyCollection<PurchasePlanLine> Lines => _lines.AsReadOnly();
    public bool IsReceiving => Status is "ORDERED" or "PARTIALLY_RECEIVED";

    public void SetDraft(Guid supplierId, DateOnly expectedOn, string? note)
    {
        EnsureDraft();
        SupplierId = supplierId;
        ExpectedOn = expectedOn;
        Note = note;
    }

    public void SetLine(Guid productId, Guid packagingId, long quantity, long conversion, decimal? estimatedUnitCost)
    {
        EnsureDraft();
        var line = _lines.SingleOrDefault(line => line.StoreProductId == productId);
        if (line is null)
            _lines.Add(new(Id, productId, packagingId, quantity, conversion, estimatedUnitCost));
        else
            line.SetOrder(packagingId, quantity, conversion, estimatedUnitCost);
    }

    public void RemoveLine(PurchasePlanLine line)
    {
        EnsureDraft();
        _lines.Remove(line);
    }

    public void Submit()
    {
        EnsureDraft();
        Status = "PENDING_APPROVAL";
    }

    public void Reject()
    {
        if (Status != "PENDING_APPROVAL")
            throw new DomainException("Only a submitted purchase plan can be rejected.");
        Status = "REJECTED";
    }

    public void CloseShort(DateTimeOffset now)
    {
        if (!IsReceiving)
            throw new DomainException("Only an open purchase plan can be closed short.");
        Status = "CLOSED_SHORT";
        ClosedAt = now;
    }

    public void Commit(DateTimeOffset now)
    {
        if (Status is not ("DRAFT" or "PENDING_APPROVAL" or "REJECTED"))
            throw new DomainException("Only an editable or submitted purchase plan can be approved.");
        if (_lines.Count == 0)
            throw new DomainException("The purchase plan needs at least one line.");
        Status = "COMMITTED";
        CommittedAt = now;
    }

    public void Order(DateOnly expectedOn, DateTimeOffset now)
    {
        if (Status == "COMMITTED")
        {
            Status = "ORDERED";
            OrderedAt = now;
        }
        else if (!IsReceiving)
            throw new DomainException("Only a committed or open purchase plan can be scheduled.");
        ExpectedOn = expectedOn;
    }

    public void Receive(IReadOnlyDictionary<Guid, long> byProduct, DateTimeOffset now)
    {
        if (!IsReceiving && Status != "COMPLETED")
            throw new DomainException("The purchase plan can no longer receive stock.");

        foreach (var line in _lines)
        {
            if (byProduct.TryGetValue(line.StoreProductId, out var quantity))
            {
                if (quantity <= 0 || quantity > long.MaxValue - line.ReceivedBaseQuantity)
                    throw new DomainException("The received quantity exceeds the supported limit.");
                line.Receive(quantity);
            }
        }
        UpdateReceivingStatus(now);
    }

    private void UpdateReceivingStatus(DateTimeOffset? now)
    {
        if (_lines.All(line => line.ReceivedBaseQuantity >= line.OrderedBaseQuantity))
        {
            Status = "COMPLETED";
            ClosedAt ??= now;
            return;
        }

        Status = _lines.Any(line => line.ReceivedBaseQuantity > 0) ? "PARTIALLY_RECEIVED" : "ORDERED";
        ClosedAt = null;
    }

    public void Cancel(DateTimeOffset now)
    {
        if (Status == "CANCELLED")
            return;
        if (Status is not ("DRAFT" or "REJECTED" or "PENDING_APPROVAL" or "COMMITTED") && !IsReceiving)
            throw new DomainException("Only a draft, committed or open purchase plan can be cancelled.");
        Status = "CANCELLED";
        ClosedAt = now;
    }

    public void UndoReceipt(IReadOnlyDictionary<Guid, long> byProduct)
    {
        var affected = _lines.Where(line => byProduct.ContainsKey(line.StoreProductId)).ToArray();
        if (affected.Any(line => byProduct[line.StoreProductId] <= 0 ||
            line.ReceivedBaseQuantity < byProduct[line.StoreProductId]))
            throw new DomainException("The correction exceeds the quantity received on the purchase plan.");

        foreach (var line in affected)
            line.Receive(-byProduct[line.StoreProductId]);

        if (Status is not ("CANCELLED" or "CLOSED_SHORT"))
            UpdateReceivingStatus(null);
    }

    private void EnsureDraft()
    {
        if (Status is not ("DRAFT" or "REJECTED"))
            throw new DomainException("Only a draft purchase plan can be edited or committed.");
    }
}

public sealed class PurchasePlanLine : BaseEntity
{
    private PurchasePlanLine() { }

    internal PurchasePlanLine(Guid purchasePlanId, Guid storeProductId, Guid packagingId, long quantity, long conversion, decimal? estimatedUnitCost)
    {
        PurchasePlanId = purchasePlanId;
        StoreProductId = storeProductId;
        SetOrder(packagingId, quantity, conversion, estimatedUnitCost);
    }

    internal void SetOrder(Guid packagingId, long quantity, long conversion, decimal? estimatedUnitCost)
    {
        if (quantity <= 0 || conversion <= 0 || quantity > long.MaxValue / conversion)
            throw new DomainException("The purchase plan quantity or conversion is invalid.");
        ProductPackagingId = packagingId;
        PurchaseQuantity = quantity;
        ConversionToBase = conversion;
        OrderedBaseQuantity = checked(quantity * conversion);
        EstimatedUnitCost = estimatedUnitCost is { } cost ? CostRounding.RoundPurchasePrice(cost) : null;
    }

    public Guid PurchasePlanId { get; private set; }
    public Guid StoreProductId { get; private set; }
    public Guid ProductPackagingId { get; private set; }
    public long PurchaseQuantity { get; private set; }
    public long ConversionToBase { get; private set; }
    public long OrderedBaseQuantity { get; private set; }
    public long ReceivedBaseQuantity { get; private set; }
    public decimal? EstimatedUnitCost { get; private set; }

    internal void Receive(long quantity) => ReceivedBaseQuantity += quantity;
}
