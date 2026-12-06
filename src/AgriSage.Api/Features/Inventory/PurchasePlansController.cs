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

    [HttpGet("{id:guid}/order-excel")]
    public async Task<IActionResult> DownloadOrder(Guid id, [FromServices] IPurchaseOrderSpreadsheet spreadsheet, CancellationToken token)
    {
        var file = await service.DownloadOrderAsync(id, spreadsheet, token);
        return File(file.Content, file.ContentType, file.FileName);
    }

    [HttpPost]
    public async Task<ActionResult<PurchasePlanView>> Create(PurchasePlanInput request, CancellationToken token)
    {
        var result = await service.CreateAsync(request, token);
        return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
    }

    [HttpPut("{id:guid}")]
    public Task<PurchasePlanView> Update(Guid id, PurchasePlanInput request, CancellationToken token) => service.UpdateAsync(id, request, token);

    [HttpPost("{id:guid}/submit")]
    public Task<PurchasePlanView> Submit(Guid id, CancellationToken token) => service.SubmitAsync(id, token);

    [HttpPost("{id:guid}/reject"), Authorize(Roles = ApiRoles.StoreOwner)]
    public Task<PurchasePlanView> Reject(Guid id, PurchasePlanDecision request, CancellationToken token) =>
        service.RejectAsync(id, request.Reason, token);

    [HttpPost("{id:guid}/close-short"), Authorize(Roles = ApiRoles.StoreOwner)]
    public Task<PurchasePlanView> CloseShort(Guid id, PurchasePlanDecision request, CancellationToken token) =>
        service.CloseShortAsync(id, request.Reason, token);

    [HttpPost("{id:guid}/commit"), Authorize(Roles = ApiRoles.StoreOwner)]
    public Task<PurchasePlanView> Commit(Guid id, CancellationToken token) => service.CommitAsync(id, token);

    [HttpPost("{id:guid}/order"), Authorize(Roles = ApiRoles.StoreOwner)]
    public Task<PurchasePlanView> Order(Guid id, PurchasePlanSchedule request, CancellationToken token) =>
        service.OrderAsync(id, request.ExpectedOn, token);

    [HttpPost("{id:guid}/cancel"), Authorize(Roles = ApiRoles.StoreOwner)]
    public Task<PurchasePlanView> Cancel(Guid id, PurchasePlanDecision request, CancellationToken token) => service.CancelAsync(id, request.Reason, token);
}
