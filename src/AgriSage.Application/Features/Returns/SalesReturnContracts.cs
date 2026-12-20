using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Orders;

namespace AgriSage.Application.Features.Returns;

public sealed record ReturnItemRequest(Guid OrderItemId, long ReturnedBaseQuantity, string ReasonCode,
    Guid? DeliveryItemLotAllocationId = null, Guid? OriginalStockMovementItemId = null);
public sealed record CreateReturnRequest(Guid OrderId, IReadOnlyList<ReturnItemRequest> Items,
    string? ReasonSummary = null, string? Note = null, string CollectionMethod = "STORE_DROP_OFF",
    Guid? PickupAddressId = null, DeliveryAddressRequest? PickupAddress = null,
    string? EvidenceImageUrl = null, Guid? OperationKey = null);
// scheduledAt / note (FLOW_4 §6 pickup attempts): the appointment the Farmer and the staff member see.
public sealed record AssignReturnPickupRequest(Guid StoreMemberId, DateTimeOffset? ScheduledAt = null, string? Note = null);
// Staff change how the goods reach the store; STAFF_PICKUP needs exactly one of pickupAddressId (the Farmer's own) or
// pickupAddress.
public sealed record CollectionMethodRequest(string CollectionMethod, Guid? PickupAddressId = null,
    DeliveryAddressRequest? PickupAddress = null);
// One attempt to collect the goods, newest first in ReturnCollectionResponse.Pickups.
public sealed record ReturnPickupAttemptResponse(Guid Id, string Status, ReturnPickupStaff AssignedTo,
    DateTimeOffset? ScheduledAt, string? Note, DateTimeOffset? PickedUpAt, string? ProofImageUrl, DateTimeOffset? FailedAt,
    string? FailureReason, DateTimeOffset? CancelledAt, string? CancelReason, DateTimeOffset CreatedAt);
public sealed record ReturnPickupStaff(Guid StoreMemberId, string FullName, string? PhoneNumber);
public sealed record ReturnCollectionResponse(string Method, DeliveryAddressRequest? Address,
    ReturnPickupStaff? AssignedTo, DateTimeOffset? AssignedAt, IReadOnlyList<ReturnPickupAttemptResponse>? Pickups = null);
public sealed record ReturnReasonRequest(string Reason);
public sealed record ReturnInspectionRequest(string ConditionStatus, string? InspectionNote = null, bool StoreResponsible = false);
public sealed record SalesReturnListRequest : PaginationRequest
{
    public bool IncludeExchangeRefunds { get; init; }
    public string? Status { get; init; }
    public Guid? OrderId { get; init; }
    public Guid? FarmerProfileId { get; init; }
    public DateOnly? FromDate { get; init; }
    public DateOnly? ToDate { get; init; }
    public string? Search { get; init; }
    // ASSIGNED, PICKED_UP, FAILED or CANCELLED: the latest pickup attempt's status.
    public string? PickupStatus { get; init; }
}

// Store return policy (FLOW_4 §6, 2026-12-03): ReturnDeadline is the last Vietnam day a source can be requested back
// (7 days after receipt); past it the source's ReturnableBaseQuantity is 0. On the item, the latest deadline among its
// sources with something left. ReturnBlockedReason (Vietnamese, shown as is) when the window has closed on everything left.
public sealed record ReturnableSource(Guid? DeliveryItemId, Guid? DeliveryItemLotAllocationId,
    Guid? OriginalStockMovementItemId, Guid InventoryLotId, string? LotNumber, DateOnly? ExpiryDate,
    long FulfilledBaseQuantity, long AlreadyReturnedBaseQuantity, long ReturnableBaseQuantity,
    decimal UnitPrice, long ConversionToBase, decimal? OriginalCogsUnitCost, DateOnly? ReturnDeadline = null);
public sealed record ReturnableOrderItem(Guid OrderItemId, string Sku, string ProductName,
    long FulfilledBaseQuantity, long AlreadyReturnedBaseQuantity, long ReturnableBaseQuantity,
    decimal UnitPrice, long ConversionToBase, IReadOnlyList<ReturnableSource> Sources, DateOnly? ReturnDeadline = null, Guid? StoreProductId = null);
public sealed record ReturnableResponse(Guid OrderId, string OrderNumber, string FulfillmentType, IReadOnlyList<ReturnableOrderItem> Items,
    string? ExchangeBlockedReason = null, int ReturnWindowDays = ReturnPolicy.WindowDays, string? ReturnBlockedReason = null,
    Guid? ReplacementOrderId = null, string? ReplacementOrderNumber = null);
// Locks from earlier returns and exchanges (AfterSalesLock): when the reason for this request kind is set, every
// returnableBaseQuantity is 0; ReplacementOrder* identify the related order for reference, not renewed eligibility.
public sealed record SalesReturnListItem(Guid Id, string ReturnNumber, Guid OrderId, string OrderNumber,
    Guid? FarmerProfileId, string CustomerName, string Status, decimal TotalReturnAmount, decimal TotalRefundAmount, DateTimeOffset RequestedAt,
    string CollectionMethod = "STORE_DROP_OFF", string? PickupStatus = null);
public sealed record SalesReturnItemResponse(Guid Id, Guid OrderItemId, Guid? DeliveryItemId,
    Guid? DeliveryItemLotAllocationId, Guid? OriginalStockMovementItemId, Guid InventoryLotId,
    long ReturnedBaseQuantity, decimal SellingUnitPriceSnapshot, long ConversionToBaseSnapshot,
    decimal ReturnValue, decimal? OriginalCogsUnitCost, decimal? ReturnInventoryCostValue, string ReasonCode,
    string ConditionStatus, string InventoryDisposition, string? InspectionNote,
    Guid? ReturnStockMovementId, Guid? DebtAdjustmentTransactionId);
public sealed record SalesReturnResponse(Guid Id, Guid StoreId, string ReturnNumber, Guid OrderId, string OrderNumber,
    Guid? FarmerProfileId, string CustomerName, string Status, Guid RequestedBy, DateTimeOffset RequestedAt,
    Guid? ApprovedBy, DateTimeOffset? ApprovedAt, Guid? ReceivedBy, DateTimeOffset? ReceivedAt,
    Guid? InspectedBy, DateTimeOffset? InspectedAt, DateTimeOffset? CompletedAt,
    Guid? CancelledBy, DateTimeOffset? CancelledAt, string? CancelReason, string? ReasonSummary, string? Note,
    decimal TotalReturnAmount, decimal TotalDebtAdjustment, decimal TotalRefundAmount,
    IReadOnlyList<SalesReturnItemResponse> Items, IReadOnlyList<RefundResponse> Refunds,
    ReturnCollectionResponse? Collection = null, string? EvidenceImageUrl = null, bool RequiresStaffPickup = false);

public interface ISalesReturnService
{
    Task<IReadOnlyList<ReturnPickupStaff>> PickupStaffAsync(CancellationToken token);
    Task<SalesReturnResponse> AssignPickupAsync(Guid id, AssignReturnPickupRequest request, CancellationToken token);
    Task<SalesReturnResponse> CancelPickupAsync(Guid id, ReturnReasonRequest request, CancellationToken token);
    Task<SalesReturnResponse> ChangeCollectionMethodAsync(Guid id, CollectionMethodRequest request, CancellationToken token);
    Task<ReturnableResponse> ReturnableAsync(Guid orderId, CancellationToken token);
    Task<SalesReturnResponse> CreateAsync(CreateReturnRequest request, CancellationToken token);
    Task<PagedResult<SalesReturnListItem>> ListAsync(SalesReturnListRequest request, CancellationToken token);
    Task<SalesReturnResponse> GetAsync(Guid id, CancellationToken token);
    Task<SalesReturnResponse> AddItemAsync(Guid id, ReturnItemRequest request, CancellationToken token);
    Task<SalesReturnResponse> RemoveItemAsync(Guid id, Guid itemId, CancellationToken token);
    Task<SalesReturnResponse> ApproveAsync(Guid id, CancellationToken token);
    Task<SalesReturnResponse> RejectAsync(Guid id, ReturnReasonRequest request, CancellationToken token);
    Task<SalesReturnResponse> CancelAsync(Guid id, ReturnReasonRequest request, CancellationToken token);
    Task<SalesReturnResponse> ReceiveAsync(Guid id, CancellationToken token);
    Task<SalesReturnResponse> InspectAsync(Guid id, Guid itemId, ReturnInspectionRequest request, CancellationToken token);
    Task<SalesReturnResponse> CompleteInspectionAsync(Guid id, CancellationToken token);
}

public interface IMySalesReturnService
{
    Task<ReturnableResponse> ReturnableAsync(Guid orderId, CancellationToken token);
    Task<SalesReturnResponse> CreateAsync(CreateReturnRequest request, CancellationToken token);
    Task<PagedResult<SalesReturnListItem>> ListAsync(PaginationRequest request, CancellationToken token, Guid? orderId = null);
    Task<SalesReturnResponse> GetAsync(Guid id, CancellationToken token);
    Task<SalesReturnResponse> CancelAsync(Guid id, ReturnReasonRequest request, CancellationToken token);
}
