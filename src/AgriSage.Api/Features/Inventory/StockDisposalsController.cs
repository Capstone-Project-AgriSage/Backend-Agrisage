using AgriSage.Api.Extensions;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Inventory;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Inventory;

[ApiController, Route("api/inventory/disposals"), Authorize(Roles = ApiRoles.Operate)]
public sealed class StockDisposalsController(IStockDisposalService service) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Create(CreateStockDisposalRequest request, CancellationToken token)
    {
        var result = await service.CreateAsync(request, token);
        return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
    }
    [HttpGet]
    public Task<PagedResult<StockDisposalView>> List([FromQuery] StockDisposalListRequest request, CancellationToken token) => service.ListAsync(request, token);
    [HttpGet("{id:guid}")]
    public Task<StockDisposalView> Get(Guid id, CancellationToken token) => service.GetAsync(id, token);
    [HttpPost("{id:guid}/confirm"), Authorize(Roles = ApiRoles.Manage)]
    public Task<StockDisposalView> Confirm(Guid id, CancellationToken token) => service.ConfirmAsync(id, token);
    [HttpPost("{id:guid}/cancel")]
    public Task<StockDisposalView> Cancel(Guid id, CancellationToken token) => service.CancelAsync(id, token);
}
