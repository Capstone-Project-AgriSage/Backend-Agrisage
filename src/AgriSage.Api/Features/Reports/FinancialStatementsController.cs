using AgriSage.Api.Extensions;
using AgriSage.Application.Features.Reports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Reports;

[ApiController, Authorize(Roles = ApiRoles.Manage), Route("api/reports/financial-statement")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class FinancialStatementsController(FinancialStatementService service, IFinancialWorkbook workbook) : ControllerBase
{
    [HttpGet]
    public Task<FinancialStatement> Read([FromQuery] StatementPeriod period, CancellationToken token) =>
        service.ReadAsync(period, token);

    [HttpGet("{kind}/export")]
    public async Task<IActionResult> Export(string kind, [FromQuery] StatementPeriod period, CancellationToken token)
    {
        if (kind is not ("debt" or "revenue")) return NotFound();
        var report = await service.ReadAsync(period, token, includeDebtSheets: kind == "debt");
        return File(workbook.Export(report, kind == "revenue"),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"{kind}-{report.FromDate:yyyyMMdd}-{report.ToDate:yyyyMMdd}.xlsx");
    }
}
