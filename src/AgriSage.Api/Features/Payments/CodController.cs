using AgriSage.Api.Extensions;
using AgriSage.Application.Features.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Payments;

[ApiController]
[Authorize(Roles = ApiRoles.Operate)]
[Route("api/payments/cod")]
public sealed class CodController(CodService service) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<CodCollectionRow>> List([FromQuery] Guid? driverUserId, CancellationToken token) => service.ListAsync(driverUserId, token);
    [HttpGet("summary")]
    public Task<IReadOnlyList<CodDriverSummary>> Summary(CancellationToken token) => service.SummaryAsync(token);
    [HttpGet("history")]
    public Task<IReadOnlyList<CodRemittanceRow>> History(CancellationToken token) => service.HistoryAsync(token);
    [HttpPost("remit")]
    public async Task<IActionResult> Remit(CodRemitRequest request, CancellationToken token)
    {
        await service.RemitAsync(request, token);
        return NoContent();
    }
}
