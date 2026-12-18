namespace AgriSage.Application.Features.Inventory;

public sealed record StockAdjustmentRequest(string ReasonCode, string Note, IReadOnlyList<StockAdjustmentLine> Lines,
    Guid? OperationKey = null, string? EvidenceImageUrl = null);
public sealed record StockAdjustmentLine(Guid InventoryLotId, long QuantityDeltaBase, decimal? UnitCost = null,
    long? WholePackageCount = null, long? LooseBaseQuantity = null, long? ExpectedQuantity = null, long? ExpectedVersion = null);

public sealed record StockAdjustmentDecision(string? Note = null);
public sealed record StockAdjustmentListRequest : AgriSage.Application.Common.Models.PaginationRequest
{
    public Guid? InventoryLotId { get; init; }
    public string? Search { get; init; }
    public string? Status { get; init; }
}
public sealed record AdjustmentSnapshot(long Quantity, long Version, long? Whole, long? Loose,
    long? CountedWhole, long? CountedLoose, Guid? Reviewer = null, DateTimeOffset? ReviewedAt = null,
    string? ReviewNote = null);
public sealed record StockAdjustmentLineView(Guid InventoryLotId, string ProductName, string? LotNumber,
    string BaseUnit, long? Conversion, string? PackageUnit, long Delta, decimal EstimatedValue, AdjustmentSnapshot Snapshot);
public sealed record StockAdjustmentView(Guid Id, string Number, string Status, string ReasonCode, string? Note,
    Guid CreatedBy, string CreatedByName, DateTimeOffset CreatedAt, IReadOnlyList<StockAdjustmentLineView> Lines, string? EvidenceImageUrl = null);
public sealed record StockAdjustmentSummary(long PendingApproval, long Approved, long Rejected);
public sealed record StockAdjustmentPage(IReadOnlyList<StockAdjustmentView> Items, int Page, int PageSize,
    long TotalCount, StockAdjustmentSummary Summary)
{
    public int TotalPages => PageSize <= 0 ? 0 : (int)((TotalCount + PageSize - 1) / PageSize);
}

public interface IStockAdjustmentReviewService
{
    Task<StockAdjustmentPage> ListAsync(StockAdjustmentListRequest request, CancellationToken token);
    Task<StockAdjustmentView> GetAsync(Guid id, CancellationToken token);
    Task<StockAdjustmentView> ApproveAsync(Guid id, StockAdjustmentDecision request, CancellationToken token);
    Task<StockAdjustmentView> RejectAsync(Guid id, StockAdjustmentDecision request, CancellationToken token);
}

public interface IStockAdjustmentService
{
    Task<StockMovementResponse> CreateAsync(StockAdjustmentRequest request, CancellationToken token);
}
