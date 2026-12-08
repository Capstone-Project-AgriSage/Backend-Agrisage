namespace AgriSage.Application.Features.GoodsReceipts.Import;

// Fallback header of an imported receipt; workbook values are merged before validation. Same rules as a manual
// draft: ReceivedAt defaults to now, the receipt number and the receiver are server-owned.
public sealed record ReceiptImportRequest(
    Guid SupplierId = default,
    DateTimeOffset? ReceivedAt = null,
    string? SupplierInvoiceNumber = null,
    DateOnly? SupplierInvoiceDate = null,
    string? Note = null,
    string? SupplierDeliveryReference = null,
    Guid? PurchasePlanId = null, Guid? ReplacementReturnId = null, Guid? IdempotencyKey = null,
    bool OverrideDeliveryReference = false, bool ConfirmNewDelivery = false, string? NewDeliveryReason = null);

// The uploaded workbook. Content is read once; the service never stores the file (only its name).
public sealed record ReceiptImportFile(Stream Content, string FileName, long Length);

public sealed record ReceiptImportError(string Column, string Message);

// A sheet row as understood by the server; ids, product name and line total are set when the row could be resolved.
public sealed record ReceiptImportRow(
    int RowNumber,
    string? Sku,
    string? Packaging,
    Guid? StoreProductId,
    Guid? ProductPackagingId,
    string? ProductName,
    long? Quantity,
    decimal? UnitCost,
    string? LotNumber,
    DateOnly? ExpiryDate,
    DateOnly? ManufactureDate,
    decimal? LineTotalAmount,
    IReadOnlyList<ReceiptImportError> Errors,
    IReadOnlyList<string>? ApprovalReasons = null, long? RejectedQuantity = null, long? AcceptedQuantity = null, string? QualityNote = null);

public sealed record ReceiptImportPreviousLine(string ProductName, long ReceivedQuantity, long AcceptedQuantity, string UnitName);
public sealed record ReceiptImportPreviousReceipt(Guid Id, string ReceiptNumber, string Status, DateTimeOffset ReceivedAt,
    IReadOnlyList<ReceiptImportPreviousLine> Lines);

public sealed record ReceiptImportPreviewResponse(
    string FileName,
    int RowCount,
    int ValidRowCount,
    decimal SubtotalAmount,
    IReadOnlyList<ReceiptImportRow> Rows,
    string? DuplicateInvoiceReceiptNumber = null, ReceiptImportRequest? Header = null,
    string? SupplierName = null, string? PlanNumber = null, string? ReplacementReturnNumber = null, string? OriginalReceiptNumber = null,
    ReceiptImportPreviousReceipt? DuplicateDeliveryReceipt = null, ReceiptImportPreviousReceipt? SimilarContentReceipt = null);

public sealed record DownloadFile(byte[] Content, string FileName, string ContentType);

public interface IGoodsReceiptImportService
{
    // The template with the store's purchasable products on a reference sheet.
    Task<DownloadFile> GetTemplateAsync(CancellationToken cancellationToken, Guid? purchasePlanId = null, Guid? supplierId = null, ReceiptTemplateFields? fields = null, Guid? replacementReturnId = null);

    // Validates every row exactly like manual entry and saves nothing.
    Task<ReceiptImportPreviewResponse> PreviewAsync(
        ReceiptImportRequest request, ReceiptImportFile? file, CancellationToken cancellationToken);

    // Creates one DRAFT receipt (source EXCEL_TEMPLATE) when every row is valid; otherwise 422 with the row errors and
    // nothing is saved. Staff can edit and submit the draft for the Store Owner's decision.
    Task<GoodsReceiptResponse> ImportAsync(
        ReceiptImportRequest request, ReceiptImportFile? file, CancellationToken cancellationToken);
}
