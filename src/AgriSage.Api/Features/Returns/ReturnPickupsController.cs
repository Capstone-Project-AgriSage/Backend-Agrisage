using AgriSage.Api.Extensions;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Returns;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Returns;

// The staff member's side of a return pickup (FLOW_4 §6 pickup attempts). Every staff role may call it; the service
// limits DELIVERY_STAFF to the attempts assigned to them.
[ApiController]
[Route("api/return-pickups")]
[Authorize(Roles = ApiRoles.Read)]
public sealed class ReturnPickupsController(IReturnPickupService service) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PagedResult<ReturnPickupListItem>>> List([FromQuery] ReturnPickupListRequest request,
        CancellationToken token) => await service.ListAsync(request, token);

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ReturnPickupDetailResponse>> Get(Guid id, CancellationToken token) =>
        await service.GetAsync(id, token);

    [HttpPost("{id:guid}/picked-up")]
    public async Task<ActionResult<ReturnPickupDetailResponse>> PickedUp(Guid id, ReturnPickedUpRequest request,
        CancellationToken token) => await service.PickedUpAsync(id, request, token);

    [HttpPost("{id:guid}/fail")]
    public async Task<ActionResult<ReturnPickupDetailResponse>> Fail(Guid id, ReturnReasonRequest request,
        CancellationToken token) => await service.FailAsync(id, request, token);
}
