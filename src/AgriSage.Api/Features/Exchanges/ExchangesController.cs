using AgriSage.Api.Extensions;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Exchanges;
using AgriSage.Application.Features.Returns;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Exchanges;

[ApiController, Route("api/exchanges"), Authorize(Roles = ApiRoles.Operate)]
public sealed class ExchangesController(ExchangeService service) : ControllerBase
{
    [HttpGet("/api/orders/{id:guid}/exchangeable")]
    public async Task<ActionResult<ReturnableResponse>> Exchangeable(Guid id, CancellationToken token) => await service.ExchangeableAsync(id, false, token);
    [HttpPost("check-replacements")]
    public async Task<IActionResult> CheckReplacements(CheckExchangeReplacementsRequest request, CancellationToken token)
    {
        await service.CheckReplacementsAsync(request, false, token); return NoContent();
    }
    [HttpPost]
    public async Task<IActionResult> Create(CreateExchangeRequest request, CancellationToken token)
    {
        var result = await service.CreateAsync(request, false, token);
        return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
    }
    [HttpGet]
    public async Task<ActionResult<ExchangeListResponse>> List([FromQuery] ExchangeListRequest request, CancellationToken token) => await service.ListAsync(request, false, token);
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ExchangeResponse>> Get(Guid id, CancellationToken token) => await service.GetAsync(id, false, token);
    [HttpPost("{id:guid}/approve")]
    public async Task<ActionResult<ExchangeResponse>> Approve(Guid id, CancellationToken token) => await service.ApproveAsync(id, token);
    [HttpPost("{id:guid}/reject"), Authorize(Roles = ApiRoles.Manage)]
    public async Task<ActionResult<ExchangeResponse>> Reject(Guid id, ReturnReasonRequest request, CancellationToken token) => await service.RejectAsync(id, request, token);
    [HttpPost("{id:guid}/cancel")]
    public async Task<ActionResult<ExchangeResponse>> Cancel(Guid id, ReturnReasonRequest request, CancellationToken token) => await service.CancelAsync(id, request, false, token);
    [HttpPost("{id:guid}/receive")]
    public async Task<ActionResult<ExchangeResponse>> Receive(Guid id, CancellationToken token) => await service.ReceiveAsync(id, token);
    [HttpPut("{id:guid}/items/{itemId:guid}/inspection")]
    public async Task<ActionResult<ExchangeResponse>> Inspect(Guid id, Guid itemId, ReturnInspectionRequest request, CancellationToken token) => await service.InspectAsync(id, itemId, request, token);
    [HttpPost("{id:guid}/complete-inspection")]
    public async Task<ActionResult<ExchangeResponse>> FinishInspection(Guid id, CancellationToken token) => await service.FinishInspectionAsync(id, token);
    [HttpPost("{id:guid}/complete")]
    public async Task<ActionResult<ExchangeResponse>> Complete(Guid id, CompleteExchangeRequest request, CancellationToken token) => await service.CompleteAsync(id, request, token);
    [HttpPut("{id:guid}/replacements")]
    public async Task<ActionResult<ExchangeResponse>> SetCounterReplacements(Guid id, CounterExchangeReplacementsRequest request, CancellationToken token) => await service.SetCounterReplacementsAsync(id, request, token);
    [HttpPost("{id:guid}/complete-refund")]
    public async Task<ActionResult<ExchangeResponse>> CompleteRefund(Guid id, CompleteExchangeRefundRequest request, CancellationToken token) => await service.CompleteRefundAsync(id, request, token);
    // Exchange at home (EXCHANGES.md): the staff member who collects the old goods, and the method before collection.
    [HttpPost("{id:guid}/assign-pickup"), Authorize(Roles = ApiRoles.Manage)]
    public async Task<ActionResult<ExchangeResponse>> AssignPickup(Guid id, AssignReturnPickupRequest request, CancellationToken token) => await service.AssignPickupAsync(id, request, token);
    [HttpPost("{id:guid}/cancel-pickup"), Authorize(Roles = ApiRoles.Manage)]
    public async Task<ActionResult<ExchangeResponse>> CancelPickup(Guid id, ReturnReasonRequest request, CancellationToken token) => await service.CancelPickupAsync(id, request, token);
    [HttpPost("{id:guid}/method")]
    public async Task<ActionResult<ExchangeResponse>> ChangeMethod(Guid id, ExchangeMethodRequest request, CancellationToken token) => await service.ChangeMethodAsync(id, request, token);
}

[ApiController, Route("api/me/exchanges"), Authorize(Roles = "FARMER")]
public sealed class MeExchangesController(ExchangeService service) : ControllerBase
{
    [HttpGet("/api/me/orders/{id:guid}/exchangeable")]
    public async Task<ActionResult<ReturnableResponse>> Exchangeable(Guid id, CancellationToken token) => await service.ExchangeableAsync(id, true, token);
    [HttpPost("check-replacements")]
    public async Task<IActionResult> CheckReplacements(CheckExchangeReplacementsRequest request, CancellationToken token)
    {
        await service.CheckReplacementsAsync(request, true, token); return NoContent();
    }
    [HttpPost]
    public async Task<IActionResult> Create(CreateExchangeRequest request, CancellationToken token)
    {
        var result = await service.CreateAsync(request, true, token);
        return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
    }
    [HttpGet]
    public async Task<ActionResult<ExchangeListResponse>> List([FromQuery] ExchangeListRequest request, CancellationToken token) => await service.ListAsync(request, true, token);
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ExchangeResponse>> Get(Guid id, CancellationToken token) => await service.GetAsync(id, true, token);
    [HttpPost("{id:guid}/cancel")]
    public async Task<ActionResult<ExchangeResponse>> Cancel(Guid id, ReturnReasonRequest request, CancellationToken token) => await service.CancelAsync(id, request, true, token);
}
