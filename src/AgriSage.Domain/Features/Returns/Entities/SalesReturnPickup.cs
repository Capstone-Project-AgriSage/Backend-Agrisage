using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Returns.Enums;

namespace AgriSage.Domain.Features.Returns.Entities;

// One time a delivery staff member is sent to collect a sales return's goods (DATABASE_DESIGN §35.28). Part of the
// SalesReturn aggregate: only the return changes it. Where to collect is the return's pickup address snapshot. A pickup
// moves no stock, debt or money.
public sealed class SalesReturnPickup : SoftDeletableChildEntity
{
    public const int MaxNoteLength = 1000;
    public const int MaxReasonLength = 1000;
    public const int MaxProofUrlLength = 1000;

    private SalesReturnPickup()
    {
    }

    internal SalesReturnPickup(Guid storeId, Guid salesReturnId, Guid assignedToMemberId, DateTimeOffset? scheduledAt,
        string? note, Guid createdBy)
    {
        if (assignedToMemberId == Guid.Empty)
        {
            throw new DomainException("A pickup needs a delivery staff member.");
        }

        StoreId = storeId;
        SalesReturnId = salesReturnId;
        AssignedToMemberId = assignedToMemberId;
        CreatedBy = createdBy;
        Status = ReturnPickupStatus.Assigned;
        Set(scheduledAt, note);
    }

    public Guid StoreId { get; private set; }

    public Guid SalesReturnId { get; private set; }

    public Guid AssignedToMemberId { get; private set; }

    public ReturnPickupStatus Status { get; private set; }

    public DateTimeOffset? ScheduledAt { get; private set; }

    public string? Note { get; private set; }

    public DateTimeOffset? PickedUpAt { get; private set; }

    public string? ProofImageUrl { get; private set; }

    public DateTimeOffset? FailedAt { get; private set; }

    public string? FailureReason { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public Guid? CancelledBy { get; private set; }

    public string? CancelReason { get; private set; }

    public Guid CreatedBy { get; private set; }

    public bool IsOpen => Status is ReturnPickupStatus.Assigned or ReturnPickupStatus.PickedUp;

    // Same staff member: the appointment or note changed before the pickup.
    internal void Update(DateTimeOffset? scheduledAt, string? note)
    {
        EnsureAssigned();
        Set(scheduledAt, note);
    }

    internal void MarkPickedUp(DateTimeOffset pickedUpAt, string proofImageUrl)
    {
        EnsureAssigned();
        ProofImageUrl = Limit(Guard.NotNullOrWhiteSpace(proofImageUrl), MaxProofUrlLength, "The proof photo url");
        PickedUpAt = pickedUpAt;
        Status = ReturnPickupStatus.PickedUp;
    }

    internal void Fail(DateTimeOffset failedAt, string reason)
    {
        EnsureAssigned();
        FailureReason = Limit(Guard.NotNullOrWhiteSpace(reason), MaxReasonLength, "The reason");
        FailedAt = failedAt;
        Status = ReturnPickupStatus.Failed;
    }

    internal void Cancel(Guid cancelledBy, DateTimeOffset cancelledAt, string reason)
    {
        EnsureAssigned();
        CancelReason = Limit(Guard.NotNullOrWhiteSpace(reason), MaxReasonLength, "The reason");
        CancelledBy = cancelledBy;
        CancelledAt = cancelledAt;
        Status = ReturnPickupStatus.Cancelled;
    }

    private void Set(DateTimeOffset? scheduledAt, string? note)
    {
        ScheduledAt = scheduledAt;
        Note = string.IsNullOrWhiteSpace(note) ? null : Limit(note, MaxNoteLength, "The note");
    }

    private void EnsureAssigned()
    {
        if (Status != ReturnPickupStatus.Assigned)
        {
            throw new DomainException($"The pickup is {Status}; only an ASSIGNED pickup can change.");
        }
    }

    private static string Limit(string value, int max, string what) =>
        value.Trim() is var trimmed && trimmed.Length <= max
            ? trimmed
            : throw new DomainException($"{what} is longer than {max} characters.");
}
