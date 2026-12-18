using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;

namespace AgriSage.Domain.Features.Debt.Entities;

// A Farmer asks the store to extend one debt entry. It only records the ask: the store answers by rolling the entry over
// (which approves the request) or by rejecting it with a note. Nothing about the debt changes until the store acts.
public sealed class DebtExtensionRequest : BaseEntity
{
    public const string Pending = "PENDING";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    // Nothing is owed on the entry any more (paid, returned, reduced or written off): the request no longer needs an answer.
    public const string Closed = "CLOSED";

    private DebtExtensionRequest() { }

    public DebtExtensionRequest(Guid storeId, Guid debtEntryId, Guid farmerProfileId, string reasonCode, string note,
        Guid requestedBy, DateTimeOffset requestedAt)
    {
        StoreId = storeId;
        DebtEntryId = debtEntryId;
        FarmerProfileId = farmerProfileId;
        ReasonCode = reasonCode;
        Note = Guard.NotNullOrWhiteSpace(note).Trim();
        RequestedBy = requestedBy;
        RequestedAt = requestedAt;
        Status = Pending;
    }

    public Guid StoreId { get; private set; }
    public Guid DebtEntryId { get; private set; }
    public Guid FarmerProfileId { get; private set; }
    public string ReasonCode { get; private set; } = null!;
    public string Note { get; private set; } = null!;
    public string Status { get; private set; } = Pending;
    public Guid RequestedBy { get; private set; }
    public DateTimeOffset RequestedAt { get; private set; }
    public Guid? DecidedBy { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }
    public string? DecisionNote { get; private set; }

    public bool IsPending => Status == Pending;

    public void Approve(Guid actor, DateTimeOffset at, string? note = null)
    {
        if (!IsPending) throw new DomainException("The extension request was already answered.");
        Status = Approved;
        DecidedBy = actor;
        DecidedAt = at;
        DecisionNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
    }

    // Closed by the system, not by a person: DecidedBy stays empty.
    public void Close(DateTimeOffset at, string note)
    {
        if (!IsPending) throw new DomainException("The extension request was already answered.");
        Status = Closed;
        DecidedAt = at;
        DecisionNote = Guard.NotNullOrWhiteSpace(note).Trim();
    }

    public void Reject(Guid actor, DateTimeOffset at, string note)
    {
        if (!IsPending) throw new DomainException("The extension request was already answered.");
        Status = Rejected;
        DecidedBy = actor;
        DecidedAt = at;
        DecisionNote = Guard.NotNullOrWhiteSpace(note).Trim();
    }
}
