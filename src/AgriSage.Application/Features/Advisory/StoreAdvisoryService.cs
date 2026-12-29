using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Advisory;

// Advice given by the staff to the customer at the counter (api-flows/ADVISORY.md section 7b): the same problems, products,
// quantities and stock status as the Farmer app, priced for that customer. It only reads and logs; selling is the counter sale.
public sealed class StoreAdvisoryService(
    IAgriSageDbContext context,
    AdvisoryEngine engine,
    IDateTimeProvider clock,
    AuditTrail audit,
    ICatalogReadCache? cache = null) : IStoreAdvisoryService
{
    private readonly AdvisoryDesk _desk = new(context, engine, clock, audit, cache);

    public Task<PagedResult<AdvisoryProblem>> ProblemsAsync(
        AdvisoryProblemListRequest request, CancellationToken cancellationToken) =>
        _desk.ProblemsAsync(request, cancellationToken);

    public async Task<AdvisoryRecommendationResponse> RecommendAsync(StoreAdvisoryRequest request, CancellationToken cancellationToken)
    {
        var disease = await context.Diseases.AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == request.DiseaseId && d.IsActive, cancellationToken)
            ?? throw new NotFoundException("Problem", request.DiseaseId);
        if (request.FarmerProfileId is { } farmerId
            && !await context.FarmerProfiles.AsNoTracking().AnyAsync(f => f.Id == farmerId, cancellationToken))
        {
            throw new NotFoundException("Customer", farmerId);
        }

        return await _desk.AdviseAsync(
            disease,
            request.FarmerProfileId,
            new AdvisoryRecommendationRequest(request.DiseaseId, request.AreaSqm, request.GrowthStage, null, request.QueryText),
            fromCase: null,
            cancellationToken);
    }
}
