using AgriSage.Api.Extensions;
using AgriSage.Application.Features.Inventory;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Inventory;

[ApiController, Route("api/inventory/purchase-plans"), Authorize(Roles = ApiRoles.Operate)]
public sealed class PurchasePlansController(PurchasePlanService service) : ControllerBase
{
    [HttpGet]
    public Task<PurchasePlanPage> List([FromQuery] PurchasePlanListRequest request, CancellationToken token) =>
        service.ListAsync(request, token);

    [HttpGet("{id:guid}")]
    public Task<PurchasePlanView> Get(Guid id, CancellationToken token) => service.GetAsync(id, token);

    [HttpPost]
    public async Task<ActionResult<PurchasePlanView>> Create(PurchasePlanInput request, CancellationToken token)
    {
        var result = await service.CreateAsync(request, token);
        return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
    }

    [HttpPut("{id:guid}")]
    public Task<PurchasePlanView> Update(Guid id, PurchasePlanInput request, CancellationToken token) => service.UpdateAsync(id, request, token);

    [HttpPost("{id:guid}/commit"), Authorize(Roles = ApiRoles.StoreOwner)]
    public Task<PurchasePlanView> Commit(Guid id, CancellationToken token) => service.CommitAsync(id, token);

    [HttpPost("{id:guid}/order"), Authorize(Roles = ApiRoles.StoreOwner)]
    public Task<PurchasePlanView> Order(Guid id, PurchasePlanSchedule request, CancellationToken token) =>
        service.OrderAsync(id, request.ExpectedOn, token);

    [HttpPost("{id:guid}/cancel"), Authorize(Roles = ApiRoles.StoreOwner)]
    public Task<PurchasePlanView> Cancel(Guid id, CancellationToken token) => service.CancelAsync(id, token);
}
