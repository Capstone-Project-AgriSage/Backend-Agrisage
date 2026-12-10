using AgriSage.Api.Extensions;
using AgriSage.Application.Features.Inventory;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Inventory;

[ApiController]
[Route("api/inventory/adjustments")]
[Authorize(Roles = ApiRoles.Operate)]
public sealed class StockAdjustmentsController(IStockAdjustmentService service) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<AgriSage.Application.Common.Models.PagedResult<StockAdjustmentView>>> List(
        [FromQuery] StockAdjustmentListRequest request, [FromServices] IStockAdjustmentReviewService review, CancellationToken token) => await review.ListAsync(request, token);

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<StockAdjustmentView>> Get(Guid id, [FromServices] IStockAdjustmentReviewService review, CancellationToken token) => await review.GetAsync(id, token);

    [HttpPost("{id:guid}/approve")]
    [Authorize(Roles = ApiRoles.Manage)]
    public async Task<ActionResult<StockAdjustmentView>> Approve(Guid id, StockAdjustmentDecision request,
        [FromServices] IStockAdjustmentReviewService review, CancellationToken token) => await review.ApproveAsync(id, request, token);

    [HttpPost("{id:guid}/reject")]
    [Authorize(Roles = ApiRoles.Manage)]
    public async Task<ActionResult<StockAdjustmentView>> Reject(Guid id, StockAdjustmentDecision request,
        [FromServices] IStockAdjustmentReviewService review, CancellationToken token) => await review.RejectAsync(id, request, token);
    [HttpPost]
    [ProducesResponseType<StockMovementResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(StockAdjustmentRequest request, CancellationToken token)
    {
        var response = await service.CreateAsync(request, token);
        return CreatedAtAction(nameof(InventoryController.GetMovement), "Inventory", new { id = response.Id }, response);
    }
}
