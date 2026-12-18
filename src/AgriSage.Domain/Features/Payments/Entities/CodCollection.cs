using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;

namespace AgriSage.Domain.Features.Payments.Entities;

// Customer cash payment and driver custody are separate ledgers. Remittance never creates a second payment.
public sealed class CodCollection : SoftDeletableEntity
{
    private CodCollection() { }
    public CodCollection(Guid storeId, Guid deliveryId, Guid attemptId, Guid driverMemberId, Guid paymentId,
        decimal amount, Guid collectedBy, DateTimeOffset collectedAt)
    {
        StoreId = storeId; DeliveryId = deliveryId; DeliveryAttemptId = attemptId;
        DriverMemberId = driverMemberId; PaymentId = paymentId; Amount = Guard.PositiveMoney(amount);
        CollectedBy = collectedBy; CollectedAt = collectedAt;
    }
    public Guid StoreId { get; private set; }
    public Guid DeliveryId { get; private set; }
    public Guid DeliveryAttemptId { get; private set; }
    public Guid DriverMemberId { get; private set; }
    public Guid PaymentId { get; private set; }
    public decimal Amount { get; private set; }
    public decimal RemittedAmount { get; private set; }
    public Guid CollectedBy { get; private set; }
    public DateTimeOffset CollectedAt { get; private set; }
    protected override void EnsureCanBeDeleted() => throw new DomainException("COD custody history cannot be deleted.");
    public void Remit(decimal amount)
    {
        if (amount <= 0 || RemittedAmount + amount > Amount)
            throw new DomainException("The remittance must be positive and cannot exceed cash held.");
        RemittedAmount += amount;
    }
}

public sealed class CodRemittance : SoftDeletableEntity
{
    private CodRemittance() { }
    public CodRemittance(Guid collectionId, Guid receivedBy, DateTimeOffset receivedAt, decimal amount, string? note)
    {
        CollectionId = collectionId; ReceivedBy = receivedBy; ReceivedAt = receivedAt;
        Amount = Guard.PositiveMoney(amount); Note = note;
    }
    public Guid CollectionId { get; private set; }
    public Guid ReceivedBy { get; private set; }
    public DateTimeOffset ReceivedAt { get; private set; }
    public decimal Amount { get; private set; }
    public string? Note { get; private set; }
    protected override void EnsureCanBeDeleted() => throw new DomainException("COD remittances are immutable history.");
}
