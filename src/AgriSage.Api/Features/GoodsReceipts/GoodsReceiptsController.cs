using AgriSage.Api.Extensions;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.GoodsReceipts;
using AgriSage.Application.Features.GoodsReceipts.Import;
using AgriSage.Application.Features.Inventory;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace AgriSage.Api.Features.GoodsReceipts;

// Operators prepare receipts. The store owner approves exceptions.
[ApiController]
[Route("api/goods-receipts")]
[Authorize(Roles = ApiRoles.Operate)]
public sealed class GoodsReceiptsController(IGoodsReceiptService service, IGoodsReceiptImportService import) : ControllerBase
{
    private const long ImportRequestLimit = ReceiptImportRules.MaxFileBytes + 512 * 1024;

    // Excel import (FLOW_4 §5): template with the store's purchasable products, preview (nothing saved), import (DRAFT).
    [HttpGet("import-template")]
    [Produces(ReceiptImportRules.ContentType)]
    [ProducesResponseType<FileContentResult>(StatusCodes.Status200OK, ReceiptImportRules.ContentType)]
    public async Task<IActionResult> DownloadImportTemplate(CancellationToken cancellationToken, [FromQuery] Guid? purchasePlanId = null, [FromQuery] Guid? supplierId = null, [FromQuery] ReceiptTemplateFields? fields = null)
    {
        var template = await import.GetTemplateAsync(cancellationToken, purchasePlanId, supplierId, fields);

        return File(template.Content, template.ContentType, template.FileName);
    }

    // multipart/form-data: "file" (.xlsx ≤ 2 MB, ≤ 500 rows) + supplierId, receivedAt?, supplierInvoiceNumber?,
    // supplierInvoiceDate?, note?. Every row is checked like manual entry; per-row errors come back in the response.
    [HttpPost("import/preview")]
    [EnableRateLimiting(RateLimitingExtensions.UploadPolicy)]
    [RequestSizeLimit(ImportRequestLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = ImportRequestLimit)]
    [Consumes("multipart/form-data")]
    public async Task<ActionResult<ReceiptImportPreviewResponse>> PreviewImport(
        [FromForm] ReceiptImportRequest request, IFormFile? file, CancellationToken cancellationToken)
    {
        await using var content = file?.OpenReadStream();

        return await import.PreviewAsync(request, ImportFile(file, content), cancellationToken);
    }

    // Same form as the preview. Creates one DRAFT receipt (source EXCEL_TEMPLATE) when every row is valid; otherwise
    // 422 with `errors` per row and nothing is saved.
    [HttpPost("import")]
    [EnableRateLimiting(RateLimitingExtensions.UploadPolicy)]
    [RequestSizeLimit(ImportRequestLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = ImportRequestLimit)]
    [Consumes("multipart/form-data")]
    [ProducesResponseType<GoodsReceiptResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Import(
        [FromForm] ReceiptImportRequest request, IFormFile? file, CancellationToken cancellationToken)
    {
        await using var content = file?.OpenReadStream();
        var response = await import.ImportAsync(request, ImportFile(file, content), cancellationToken);

        return CreatedAtAction(nameof(Get), new { id = response.Id }, response);
    }

    private static ReceiptImportFile? ImportFile(IFormFile? file, Stream? content) =>
        file is null || content is null ? null : new ReceiptImportFile(content, file.FileName, file.Length);

    [HttpGet]
    public async Task<ActionResult<PagedResult<GoodsReceiptListItem>>> List(
        [FromQuery] GoodsReceiptListRequest request, CancellationToken cancellationToken) =>
        await service.ListAsync(request, cancellationToken);

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<GoodsReceiptResponse>> Get(Guid id, CancellationToken cancellationToken) =>
        await service.GetAsync(id, cancellationToken);

    [HttpGet("returns")]
    public Task<ReceiptReturnPage> Returns([FromQuery] ReceiptReturnListRequest request,
        [FromServices] GoodsReceiptReturns returns, CancellationToken token) => returns.ListAsync(request, token);

    [HttpPost("returns/{returnId:guid}/receipts")]
    public Task<GoodsReceiptResponse> CreateReplacement(Guid returnId, CreateReplacementReceiptRequest request, CancellationToken token) =>
        service.CreateReplacementAsync(returnId, request, token);

    [HttpGet("returns/{returnId:guid}/order-excel")]
    public async Task<IActionResult> ReplacementExcel(Guid returnId, CancellationToken token)
    {
        var file = await import.GetTemplateAsync(token, replacementReturnId: returnId);
        return File(file.Content, file.ContentType, file.FileName);
    }

    [Authorize(Roles = ApiRoles.Manage)]
    [HttpPost("returns/{returnId:guid}/link-receipt")]
    public Task<ReceiptReturnView> LinkReplacement(Guid returnId, ReceiptReplacementRequest request,
        [FromServices] GoodsReceiptReturns returns, CancellationToken token) => returns.LinkAsync(returnId, request, token);

    [HttpPost]
    [ProducesResponseType<GoodsReceiptResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(CreateGoodsReceiptRequest request, CancellationToken cancellationToken)
    {
        var response = await service.CreateAsync(request, cancellationToken);

        return CreatedAtAction(nameof(Get), new { id = response.Id }, response);
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<GoodsReceiptResponse>> UpdateHeader(
        Guid id, UpdateGoodsReceiptRequest request, CancellationToken cancellationToken) =>
        await service.UpdateHeaderAsync(id, request, cancellationToken);

    [HttpPost("{id:guid}/items")]
    public async Task<ActionResult<GoodsReceiptResponse>> AddItem(
        Guid id, GoodsReceiptItemRequest request, CancellationToken cancellationToken) =>
        await service.AddItemAsync(id, request, cancellationToken);

    [HttpPut("{id:guid}/items/{itemId:guid}")]
    public async Task<ActionResult<GoodsReceiptResponse>> UpdateItem(
        Guid id, Guid itemId, UpdateGoodsReceiptItemRequest request, CancellationToken cancellationToken) =>
        await service.UpdateItemAsync(id, itemId, request, cancellationToken);

    [HttpDelete("{id:guid}/items/{itemId:guid}")]
    public async Task<ActionResult<GoodsReceiptResponse>> RemoveItem(
        Guid id, Guid itemId, CancellationToken cancellationToken) =>
        await service.RemoveItemAsync(id, itemId, cancellationToken);

    [HttpPost("{id:guid}/cancel")]
    public async Task<ActionResult<GoodsReceiptResponse>> Cancel(
        Guid id, CancelGoodsReceiptRequest request, CancellationToken cancellationToken) =>
        await service.CancelAsync(id, request, cancellationToken);

    // Soft delete of an editable receipt.
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await service.DeleteAsync(id, cancellationToken);

        return NoContent();
    }

    [HttpPost("{id:guid}/submit")]
    public async Task<ActionResult<GoodsReceiptResponse>> Submit(Guid id, CancellationToken cancellationToken) =>
        await service.SubmitAsync(id, cancellationToken);

    [HttpPost("{id:guid}/reject")]
    [Authorize(Roles = ApiRoles.StoreOwner)]
    public async Task<ActionResult<GoodsReceiptResponse>> Reject(Guid id, RejectGoodsReceiptRequest request, CancellationToken cancellationToken) =>
        await service.RejectAsync(id, request, cancellationToken);

    // Creates/finds lots, adds stock at cost, posts STOCK_IN, marks the receipt CONFIRMED.
    [HttpPost("{id:guid}/confirm")]
    [Authorize(Roles = ApiRoles.StoreOwner)]
    public async Task<ActionResult<GoodsReceiptResponse>> Confirm(Guid id, CancellationToken cancellationToken) =>
        await service.ConfirmAsync(id, cancellationToken);

    [HttpPost("{id:guid}/supplier-returns"), Authorize(Roles = ApiRoles.Manage)]
    public Task<StockMovementResponse> ReturnToSupplier(Guid id, GoodsReceiptCorrectionRequest request,
        [FromServices] GoodsReceiptCorrections corrections, CancellationToken token) =>
        corrections.PostAsync(id, request, reverse: false, token);

    [HttpPost("{id:guid}/rejected-returns"), Authorize(Roles = ApiRoles.Operate)]
    public Task<GoodsReceiptResponse> ReturnRejected(Guid id, RejectedGoodsReturnRequest request,
        [FromServices] RejectedGoodsReturns returns, CancellationToken token) => returns.PostAsync(id, request, token);

    [HttpPost("{id:guid}/reverse"), Authorize(Roles = ApiRoles.Manage)]
    public Task<StockMovementResponse> Reverse(Guid id, GoodsReceiptCorrectionRequest request,
        [FromServices] GoodsReceiptCorrections corrections, CancellationToken token) =>
        corrections.PostAsync(id, request, reverse: true, token);
}
