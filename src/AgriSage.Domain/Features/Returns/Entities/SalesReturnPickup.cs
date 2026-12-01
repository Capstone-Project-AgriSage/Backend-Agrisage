using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Returns.Enums;

namespace AgriSage.Domain.Features.Returns.Entities;

// Who hands the returned goods over, and where (a snapshot taken when the driver is sent).
public sealed record ReturnPickupContact(string Name, string Phone, string AddressLine, string? Ward, string? District,
    string Province);

// One time a delivery staff member is sent to collect a sales return's goods (database design §35.28). Part of the
// SalesReturn aggregate: only the return changes it. A pickup moves no stock, debt or money.
public sealed class SalesReturnPickup : SoftDeletableChildEntity
{
    public const int MaxNameLength = 150;
    public const int MaxPhoneLength = 20;
    public const int MaxAddressLineLength = 500;
    public const int MaxAreaLength = 150;
    public const int MaxNoteLength = 1000;
    public const int MaxReasonLength = 1000;
    public const int MaxProofUrlLength = 1000;

    private SalesReturnPickup()
    {
    }

    internal SalesReturnPickup(Guid storeId, Guid salesReturnId, Guid assignedToMemberId, ReturnPickupContact contact,
        DateTimeOffset? scheduledAt, string? note, Guid createdBy)
    {
        StoreId = storeId;
        SalesReturnId = salesReturnId;
        CreatedBy = createdBy;
        Status = ReturnPickupStatus.Assigned;
        Set(assignedToMemberId, contact, scheduledAt, note);
    }

    public Guid StoreId { get; private set; }

    public Guid SalesReturnId { get; private set; }

    public Guid AssignedToMemberId { get; private set; }

    public ReturnPickupStatus Status { get; private set; }

    public string ContactName { get; private set; } = null!;

    public string ContactPhone { get; private set; } = null!;

    public string AddressLine { get; private set; } = null!;

    public string? Ward { get; private set; }

    public string? District { get; private set; }

    public string Province { get; private set; } = null!;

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

    // Same driver: the appointment, contact or address changed before the pickup.
    internal void Update(ReturnPickupContact contact, DateTimeOffset? scheduledAt, string? note)
    {
        EnsureAssigned();
        Set(AssignedToMemberId, contact, scheduledAt, note);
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

    private void Set(Guid assignedToMemberId, ReturnPickupContact contact, DateTimeOffset? scheduledAt, string? note)
    {
        if (assignedToMemberId == Guid.Empty)
        {
            throw new DomainException("A pickup needs a delivery staff member.");
        }

        AssignedToMemberId = assignedToMemberId;
        ContactName = Limit(Guard.NotNullOrWhiteSpace(contact.Name), MaxNameLength, "The contact name");
        ContactPhone = Limit(Guard.NotNullOrWhiteSpace(contact.Phone), MaxPhoneLength, "The contact phone");
        AddressLine = Limit(Guard.NotNullOrWhiteSpace(contact.AddressLine), MaxAddressLineLength, "The address");
        Ward = Optional(contact.Ward, MaxAreaLength, "The ward");
        District = Optional(contact.District, MaxAreaLength, "The district");
        Province = Limit(Guard.NotNullOrWhiteSpace(contact.Province), MaxAreaLength, "The province");
        ScheduledAt = scheduledAt;
        Note = Optional(note, MaxNoteLength, "The note");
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

    private static string? Optional(string? value, int max, string what) =>
        string.IsNullOrWhiteSpace(value) ? null : Limit(value.Trim(), max, what);
}
