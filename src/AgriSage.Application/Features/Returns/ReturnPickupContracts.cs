using AgriSage.Application.Common.Models;

namespace AgriSage.Application.Features.Returns;

// The staff member's side of a return pickup (FLOW_4 §6 pickup attempts). Contact and address are the return's pickup
// snapshot; the store assigns through /api/returns/{id}/assign-pickup.
public sealed record ReturnPickupListRequest : PaginationRequest
{
    // ASSIGNED, PICKED_UP, FAILED or CANCELLED; empty = all.
    public string? Status { get; init; }
}

public sealed record ReturnPickupListItem(Guid Id, Guid SalesReturnId, string ReturnNumber, string OrderNumber,
    string Status, string CustomerName, string ContactName, string ContactPhone, string AddressLine, string? Ward,
    string? District, string Province, DateTimeOffset? ScheduledAt, int ItemCount, string AssignedToName,
    DateTimeOffset CreatedAt, string Kind = "RETURN");

// What the staff member collects: no prices or costs.
public sealed record ReturnPickupItemResponse(string ProductName, string Sku, string PackagingName,
    long ReturnedBaseQuantity, long ConversionToBase);

public sealed record ReturnPickupDetailResponse(Guid Id, Guid SalesReturnId, string ReturnNumber, string OrderNumber,
    string Status, string CustomerName, string ContactName, string ContactPhone, string AddressLine, string? Ward,
    string? District, string Province, DateTimeOffset? ScheduledAt, int ItemCount, string AssignedToName,
    DateTimeOffset CreatedAt, string? Note, DateTimeOffset? PickedUpAt, string? ProofImageUrl, DateTimeOffset? FailedAt,
    string? FailureReason, string ReturnStatus, IReadOnlyList<ReturnPickupItemResponse> Items, decimal? Latitude = null,
    decimal? Longitude = null, string Kind = "RETURN");

public sealed record ReturnPickedUpRequest(string ProofImageUrl);

// DELIVERY_STAFF see and complete only their own pickups; Admin, Store Owner and Sales Staff all of the store's.
public interface IReturnPickupService
{
    Task<PagedResult<ReturnPickupListItem>> ListAsync(ReturnPickupListRequest request, CancellationToken token);
    Task<ReturnPickupDetailResponse> GetAsync(Guid id, CancellationToken token);
    Task<ReturnPickupDetailResponse> PickedUpAsync(Guid id, ReturnPickedUpRequest request, CancellationToken token);
    Task<ReturnPickupDetailResponse> FailAsync(Guid id, ReturnReasonRequest request, CancellationToken token);
}
