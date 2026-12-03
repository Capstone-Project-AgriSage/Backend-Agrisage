using AgriSage.Api.Extensions;
using AgriSage.Application.Features.Reports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Inventory;

[ApiController]
[Route("api/inventory/stock-card")]
[Authorize(Roles = ApiRoles.Operate)]
public sealed class StockCardController(IInventoryReportService reports, IInventoryReportSpreadsheet spreadsheet) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<StockCardResponse>> Get([FromQuery] StockCardRequest request, CancellationToken cancellationToken) =>
        await reports.GetStockCardAsync(request, cancellationToken);

    [HttpGet("export")]
    public async Task<IActionResult> Export([FromQuery] StockCardRequest request, CancellationToken cancellationToken)
    {
        var card = await reports.GetStockCardAsync(request with { Page = 1, PageSize = null }, cancellationToken);
        return File(spreadsheet.Export(card), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"the-kho-{card.FromDate:yyyyMMdd}-{card.ToDate:yyyyMMdd}.xlsx");
    }
}
