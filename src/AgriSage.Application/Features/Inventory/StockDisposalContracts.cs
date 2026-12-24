using AgriSage.Application.Common.Models;
using FluentValidation;

namespace AgriSage.Application.Features.Inventory;

public sealed record CreateStockDisposalRequest(Guid InventoryLotId, long QuantityBase, string ReasonCode,
    Guid OperationKey, string? Note = null, long? WholePackageCount = null, long? LooseBaseQuantity = null);
public sealed record StockDisposalListRequest : PaginationRequest
{
    public string? Search { get; init; }
    public string? Status { get; init; }
}
public sealed record StockDisposalView(Guid Id, string Number, string Status, Guid InventoryLotId,
    Guid StoreProductId, string Sku, string ProductName, string? LotNumber, string BaseUnit,
    DateOnly? ExpiryDate, long QuantityBase, long OnHandBaseQuantity, long ReservedBaseQuantity,
    decimal Value, string ReasonCode, string? Note, Guid CreatedBy, string CreatedByName,
    DateTimeOffset CreatedAt, Guid? ConfirmedBy, string? ConfirmedByName, DateTimeOffset? ConfirmedAt,
    long? WholePackageCount = null, long? LooseBaseQuantity = null, string? PackageUnit = null);
// What a disposal of a counted lot takes: kept in the movement item's metadata, as adjustment requests do.
public sealed record DisposalPackages(long Whole, long Loose, long Conversion);

public interface IStockDisposalService
{
    Task<StockDisposalView> CreateAsync(CreateStockDisposalRequest request, CancellationToken token);
    Task<PagedResult<StockDisposalView>> ListAsync(StockDisposalListRequest request, CancellationToken token);
    Task<StockDisposalView> GetAsync(Guid id, CancellationToken token);
    Task<StockDisposalView> ConfirmAsync(Guid id, CancellationToken token);
    Task<StockDisposalView> CancelAsync(Guid id, CancellationToken token);
}

public static class StockDisposalReasons
{
    public static bool IsValid(string? reason) => reason?.Trim().ToUpperInvariant() is "EXPIRED" or "DAMAGED" or "LOST" or "OTHER";
}
public sealed class CreateStockDisposalRequestValidator : AbstractValidator<CreateStockDisposalRequest>
{
    public CreateStockDisposalRequestValidator()
    {
        RuleFor(r => r.InventoryLotId).NotEmpty();
        RuleFor(r => r.OperationKey).NotEmpty();
        RuleFor(r => r.QuantityBase).GreaterThan(0);
        RuleFor(r => r.WholePackageCount).GreaterThanOrEqualTo(0);
        RuleFor(r => r.LooseBaseQuantity).GreaterThanOrEqualTo(0);
        RuleFor(r => r).Must(r => r.WholePackageCount.HasValue == r.LooseBaseQuantity.HasValue)
            .WithMessage("Nhập đủ số bao nguyên và hàng lẻ.");
        RuleFor(r => r.ReasonCode).Must(StockDisposalReasons.IsValid);
        RuleFor(r => r.Note).MaximumLength(1000);
    }
}
public sealed class StockDisposalListRequestValidator : AbstractValidator<StockDisposalListRequest>
{
    public StockDisposalListRequestValidator()
    {
        Include(new AgriSage.Application.Common.Validators.PaginationRequestValidator());
        RuleFor(r => r.Search).MaximumLength(150);
        RuleFor(r => r.Status).Must(s => s is null or "" or "PENDING_CONFIRMATION" or "COMPLETED" or "CANCELLED");
    }
}
