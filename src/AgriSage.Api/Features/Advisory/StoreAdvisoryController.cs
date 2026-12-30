using AgriSage.Api.Extensions;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Advisory;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Advisory;

// Advice at the counter for a registered or walk-in customer (api-flows/ADVISORY.md section 7b); whoever may price a counter
// sale may use it (COUNTER_SALES.PREVIEW). HTTP boundary only.
[ApiController]
[Route("api/advisory")]
[Authorize(Roles = ApiRoles.Operate)]
public sealed class StoreAdvisoryController(IStoreAdvisoryService service) : ControllerBase
{
    [HttpGet("problems")]
    public async Task<ActionResult<PagedResult<AdvisoryProblem>>> Problems(
        [FromQuery] AdvisoryProblemListRequest request, CancellationToken cancellationToken) =>
        await service.ProblemsAsync(request, cancellationToken);

    [HttpPost("recommendations")]
    public async Task<ActionResult<AdvisoryRecommendationResponse>> Recommend(
        StoreAdvisoryRequest request, CancellationToken cancellationToken) =>
        await service.RecommendAsync(request, cancellationToken);
}
