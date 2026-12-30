using AgriSage.Api.Extensions;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Inventory;
using AgriSage.Application.Features.Reports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Inventory;

// Stock by lot and the stock movement ledger. Read: Admin, Store Owner, Sales. Lot status: Admin and Store Owner.
// Physical stock itself only changes through posted movements (goods receipts here; sales and stocktakes later).
[ApiController]
[Route("api/inventory")]
[Authorize(Roles = ApiRoles.Operate)]
public sealed class InventoryController(IInventoryService service) : ControllerBase
{
    [HttpGet("packaging/open-plan")]
    public async Task<ActionResult<LotOpeningPlan>> PreviewOpening([FromQuery] Guid storeProductId, [FromQuery] long quantityBase,
        [FromQuery] long wholeQuantityBase, [FromServices] LotPackagingService packaging, CancellationToken token) =>
        await packaging.PreviewOpeningAsync(storeProductId, quantityBase, wholeQuantityBase, token);

    [HttpPost("packaging/open-plan")]
    public async Task<ActionResult<LotOpeningPlan>> ExecuteOpening(ExecuteLotOpeningPlan request,
        [FromServices] LotPackagingService packaging, CancellationToken token) => await packaging.ExecuteOpeningAsync(request, token);
    [HttpPost("lots/{id:guid}/packaging/confirm")]
    public async Task<ActionResult<InventoryLotResponse>> ConfirmPackaging(Guid id, ConfirmLotPackagingRequest request,
        [FromServices] LotPackagingService packaging, CancellationToken token) =>
        await packaging.ConfirmAsync(id, request, token);

    [HttpPost("lots/{id:guid}/packaging/open")]
    public async Task<ActionResult<InventoryLotResponse>> OpenPackages(Guid id, OpenLotPackagesRequest request,
        [FromServices] LotPackagingService packaging, CancellationToken token) =>
        await packaging.OpenAsync(id, request, token);

    [HttpGet("stock-summary")]
    public async Task<ActionResult<PagedResult<StockSummaryItem>>> GetStockSummary(
        [FromQuery] StockSummaryRequest request, CancellationToken cancellationToken) =>
        await service.GetStockSummaryAsync(request, cancellationToken);

    [HttpGet("stock-summary/export")]
    public async Task<IActionResult> ExportSummary([FromQuery] StockSummaryRequest request,
        [FromServices] IInventoryReportSpreadsheet spreadsheet, CancellationToken token) =>
        File(spreadsheet.Export(await service.GetStockSummaryExportAsync(request, token)),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "ton-kho.xlsx");

    [HttpGet("alerts")]
    public async Task<ActionResult<PagedResult<InventoryAlertItem>>> GetAlerts(
        [FromQuery] InventoryAlertsRequest request, CancellationToken cancellationToken) =>
        await service.GetAlertsAsync(request, cancellationToken);

    [HttpPost("lots/expire-due")]
    [Authorize(Roles = ApiRoles.Manage)]
    public async Task<ActionResult<ExpireDueLotsResponse>> ExpireDueLots(CancellationToken cancellationToken) =>
        await service.ExpireDueLotsAsync(cancellationToken);

    [HttpGet("lots")]
    public async Task<ActionResult<PagedResult<InventoryLotResponse>>> ListLots(
        [FromQuery] InventoryLotListRequest request, CancellationToken cancellationToken) =>
        await service.ListLotsAsync(request, cancellationToken);

    [HttpGet("lots/{id:guid}")]
    public async Task<ActionResult<InventoryLotResponse>> GetLot(Guid id, CancellationToken cancellationToken) =>
        await service.GetLotAsync(id, cancellationToken);

    // Supplier receipts the lot came from and the orders that took it; also needs ORDERS.READ (it names customers).
    [HttpGet("lots/{id:guid}/trace")]
    public async Task<ActionResult<LotTraceResponse>> TraceLot(Guid id, [FromQuery] LotTraceRequest request,
        [FromServices] LotTraceService trace, CancellationToken cancellationToken) =>
        await trace.GetAsync(id, request, cancellationToken);

    // ACTIVE / QUARANTINED / EXPIRED / BLOCKED; DEPLETED is derived, and an expired lot cannot be set ACTIVE.
    [HttpPost("lots/{id:guid}/status")]
    [Authorize(Roles = ApiRoles.Manage)]
    public async Task<ActionResult<InventoryLotResponse>> ChangeLotStatus(
        Guid id, ChangeLotStatusRequest request, CancellationToken cancellationToken) =>
        await service.ChangeLotStatusAsync(id, request, cancellationToken);

    [HttpGet("stock-movements")]
    public async Task<ActionResult<StockMovementPage>> ListMovements(
        [FromQuery] StockMovementListRequest request, CancellationToken cancellationToken) =>
        await service.ListMovementsAsync(request, cancellationToken);

    [HttpGet("stock-movements/{id:guid}")]
    public async Task<ActionResult<StockMovementResponse>> GetMovement(Guid id, CancellationToken cancellationToken) =>
        await service.GetMovementAsync(id, cancellationToken);
}
