namespace AgriSage.Application.Features.Debt;

// A Farmer asks the store to extend a debt entry. Only the ask is recorded here; the store answers by extending the entry
// (rollover or a new due date, which approves the request) or by rejecting it with a note.
public sealed record DebtExtensionRequestInput(string ReasonCode, string Note);

public sealed record DebtExtensionRejectRequest(string Note);

public sealed record DebtExtensionListRequest(string? Status = null, Guid? DebtEntryId = null);

public sealed record DebtExtensionRequestResponse(
    Guid Id, Guid DebtEntryId, string EntryNumber, Guid FarmerProfileId, string FarmerName,
    decimal OutstandingAmount, DateOnly DueDate, string ReasonCode, string Note, string Status,
    DateTimeOffset RequestedAt, DateTimeOffset? DecidedAt, string? DecisionNote);

public interface IDebtExtensionService
{
    // The signed-in Farmer asks to extend one of their own open debts.
    Task<DebtExtensionRequestResponse> RequestOwnAsync(Guid debtEntryId, DebtExtensionRequestInput input, CancellationToken token);
    Task<IReadOnlyList<DebtExtensionRequestResponse>> ListOwnAsync(DebtExtensionListRequest request, CancellationToken token);
    // Store staff: every request of the store, newest first (at most 200).
    Task<IReadOnlyList<DebtExtensionRequestResponse>> ListAsync(DebtExtensionListRequest request, CancellationToken token);
    Task<DebtExtensionRequestResponse> RejectAsync(Guid requestId, DebtExtensionRejectRequest request, CancellationToken token);
}
