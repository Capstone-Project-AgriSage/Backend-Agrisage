using AgriSage.Api.Extensions;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Products.Dtos.Requests;
using AgriSage.Application.Features.Products.Dtos.Responses;
using AgriSage.Application.Features.Products.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Products;

// Units are reference data: nine are seeded and Admin / Store Owner add the others a product is sold in.
[ApiController]
[Route("api/units")]
[Authorize(Roles = ApiRoles.Read)]
public sealed class UnitsController(IUnitService service) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PagedResult<UnitResponse>>> List(
        [FromQuery] UnitListRequest request, CancellationToken cancellationToken) =>
        await service.ListAsync(request, cancellationToken);

    [HttpPost]
    [Authorize(Roles = ApiRoles.Manage)]
    [ProducesResponseType<UnitResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(CreateUnitRequest request, CancellationToken cancellationToken)
    {
        var response = await service.CreateAsync(request, cancellationToken);

        return StatusCode(StatusCodes.Status201Created, response);
    }
}
