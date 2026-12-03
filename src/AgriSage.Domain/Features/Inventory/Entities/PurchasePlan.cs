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

    public void Commit(DateTimeOffset now)
    {
        EnsureDraft();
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
        ValidateReceipt(byProduct);
        var lines = _lines.ToDictionary(line => line.StoreProductId);
        foreach (var (product, quantity) in byProduct)
            lines[product].Receive(quantity);
        var complete = _lines.All(line => line.OrderedBaseQuantity == line.ReceivedBaseQuantity);
        Status = complete ? "COMPLETED" : "PARTIALLY_RECEIVED";
        if (complete)
            ClosedAt = now;
    }

    public void ValidateReceipt(IReadOnlyDictionary<Guid, long> byProduct)
    {
        if (!IsReceiving || byProduct.Count == 0)
            throw new DomainException("Only an open purchase plan can receive stock.");
        var lines = _lines.ToDictionary(line => line.StoreProductId);
        foreach (var (product, quantity) in byProduct)
        {
            if (!lines.TryGetValue(product, out var line) || quantity <= 0 ||
                quantity > line.OrderedBaseQuantity - line.ReceivedBaseQuantity)
                throw new DomainException("A received item is outside the plan or exceeds its remaining quantity.");
        }
    }

    public void Cancel(DateTimeOffset now)
    {
        if (Status == "CANCELLED")
            return;
        if (Status is not ("DRAFT" or "COMMITTED") && !IsReceiving)
            throw new DomainException("Only a draft, committed or open purchase plan can be cancelled.");
        Status = "CANCELLED";
        ClosedAt = now;
    }

    public void UndoReceipt(IReadOnlyDictionary<Guid, long> byProduct)
    {
        var lines = _lines.ToDictionary(line => line.StoreProductId);
        foreach (var (id, quantity) in byProduct)
        {
            if (!lines.TryGetValue(id, out var line) || quantity <= 0 || line.ReceivedBaseQuantity < quantity)
                throw new DomainException("The correction exceeds the quantity received on the purchase plan.");
        }
        foreach (var (id, quantity) in byProduct)
            lines[id].Receive(-quantity);
        if (Status == "CANCELLED")
            return;
        Status = _lines.Any(line => line.ReceivedBaseQuantity > 0) ? "PARTIALLY_RECEIVED" : "ORDERED";
        ClosedAt = null;
    }

    private void EnsureDraft()
    {
        if (Status != "DRAFT")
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
        EstimatedUnitCost = estimatedUnitCost;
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
