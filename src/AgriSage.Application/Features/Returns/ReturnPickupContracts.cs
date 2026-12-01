using AgriSage.Application.Common.Models;

namespace AgriSage.Application.Features.Returns;

// Return pickup by delivery staff (FLOW_4 §6a, DATABASE_DESIGN §35.28).
public sealed record ReceiveMethodRequest(string ReceiveMethod);

public sealed record AssignReturnPickupRequest(Guid AssignedToUserId, string ContactName, string ContactPhone,
    string AddressLine, string Province, string? Ward = null, string? District = null, DateTimeOffset? ScheduledAt = null,
    string? Note = null);

public sealed record ReturnPickupContactResponse(string Name, string Phone, string AddressLine, string? Ward,
    string? District, string Province);

public sealed record ReturnPickupResponse(Guid Id, string Status, Guid AssignedToUserId, string AssignedToName,
    string? AssignedToPhone, string ContactName, string ContactPhone, string AddressLine, string? Ward, string? District,
    string Province, DateTimeOffset? ScheduledAt, string? Note, DateTimeOffset? PickedUpAt, string? ProofImageUrl,
    DateTimeOffset? FailedAt, string? FailureReason, DateTimeOffset? CancelledAt, string? CancelReason,
    DateTimeOffset CreatedAt);

public sealed record ReturnPickupListRequest : PaginationRequest
{
    // ASSIGNED, PICKED_UP, FAILED or CANCELLED; empty = all.
    public string? Status { get; init; }
}

public sealed record ReturnPickupListItem(Guid Id, Guid SalesReturnId, string ReturnNumber, string OrderNumber,
    string Status, string CustomerName, string ContactName, string ContactPhone, string AddressLine, string? Ward,
    string? District, string Province, DateTimeOffset? ScheduledAt, int ItemCount, string AssignedToName,
    DateTimeOffset CreatedAt);

// What the driver collects: no prices or costs.
public sealed record ReturnPickupItemResponse(string ProductName, string Sku, string PackagingName,
    long ReturnedBaseQuantity, long ConversionToBase);

public sealed record ReturnPickupDetailResponse(Guid Id, Guid SalesReturnId, string ReturnNumber, string OrderNumber,
    string Status, string CustomerName, string ContactName, string ContactPhone, string AddressLine, string? Ward,
    string? District, string Province, DateTimeOffset? ScheduledAt, int ItemCount, string AssignedToName,
    DateTimeOffset CreatedAt, string? Note, DateTimeOffset? PickedUpAt, string? ProofImageUrl, DateTimeOffset? FailedAt,
    string? FailureReason, string ReturnStatus, IReadOnlyList<ReturnPickupItemResponse> Items);

public sealed record ReturnPickedUpRequest(string ProofImageUrl);

// The driver's side: DELIVERY_STAFF see and complete only their own pickups; Operate staff all of the store's.
public interface IReturnPickupService
{
    Task<PagedResult<ReturnPickupListItem>> ListAsync(ReturnPickupListRequest request, CancellationToken token);
    Task<ReturnPickupDetailResponse> GetAsync(Guid id, CancellationToken token);
    Task<ReturnPickupDetailResponse> PickedUpAsync(Guid id, ReturnPickedUpRequest request, CancellationToken token);
    Task<ReturnPickupDetailResponse> FailAsync(Guid id, ReturnReasonRequest request, CancellationToken token);
}
