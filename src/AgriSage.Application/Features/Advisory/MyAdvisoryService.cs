using AgriSage.Application.Common;
using AgriSage.Domain.Features.Diagnosis;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Customers;
using AgriSage.Application.Features.Diagnosis;
using AgriSage.Domain.Features.Diagnosis.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Advisory;

// The Farmer's side of the advisory flow (api-flows/ADVISORY.md section 5). Identity comes from the JWT; the answer is
// computed by AdvisoryEngine and logged as an advisory session. Nothing here reserves stock or touches the cart.
public sealed class MyAdvisoryService(
    IAgriSageDbContext context,
    CurrentFarmer currentFarmer,
    AdvisoryEngine engine,
    IDateTimeProvider clock,
    AuditTrail audit,
    ICatalogReadCache? cache = null) : IMyAdvisoryService
{
    private readonly AdvisoryDesk _desk = new(context, engine, clock, audit, cache);

    public async Task<PagedResult<AdvisoryProblem>> ProblemsAsync(
        AdvisoryProblemListRequest request, CancellationToken cancellationToken)
    {
        await currentFarmer.GetAsync(cancellationToken);

        return await _desk.ProblemsAsync(request, cancellationToken);
    }

    public async Task<AdvisoryRecommendationResponse> RecommendAsync(AdvisoryRecommendationRequest request, CancellationToken cancellationToken)
    {
        var farmer = await currentFarmer.GetAsync(cancellationToken);

        var disease = await context.Diseases.AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == request.DiseaseId, cancellationToken)
            ?? throw new NotFoundException("Problem", request.DiseaseId);

        // The case counts as the source only when its result is CONFIDENT for this very problem (2026-12-06); any other
        // case of the Farmer's is logged as a plain search. Such a case also opens advice for a problem deactivated since
        // the diagnosis, so its "detailed advice" button keeps working; a deactivated problem is otherwise "not found".
        Guid? fromCase = null;
        if (request.DiagnosisCaseId is { } caseId)
        {
            var status = await context.DiagnosisCases.AsNoTracking()
                    .Where(c => c.Id == caseId && c.FarmerProfileId == farmer.FarmerProfileId)
                    .Select(c => (DiagnosisCaseStatus?)c.Status)
                    .FirstOrDefaultAsync(cancellationToken)
                ?? throw new NotFoundException("Diagnosis case", caseId);
            if (await ConcludesAsync(caseId, status, disease.Id, cancellationToken))
            {
                fromCase = caseId;
            }
        }

        if (!disease.IsActive && fromCase is null)
        {
            throw new NotFoundException("Problem", request.DiseaseId);
        }

        return await _desk.AdviseAsync(disease, farmer.FarmerProfileId, request, fromCase, cancellationToken);
    }

    // True when the latest successful analysis of the case is a CONFIDENT result naming this problem (the result the Farmer
    // was shown, DiagnosisResultPolicy); an UNCERTAIN, failed or other-problem case is not.
    private async Task<bool> ConcludesAsync(Guid caseId, DiagnosisCaseStatus status, Guid diseaseId, CancellationToken cancellationToken)
    {
        var latest = await context.AiInferences.AsNoTracking()
            .Where(i => i.DiagnosisCaseId == caseId && i.Status == AiInferenceStatus.Success)
            .OrderByDescending(i => i.InferredAt).ThenByDescending(i => i.Id)
            .Select(i => new { i.PredictedDiseaseId, i.PassedPolicy })
            .FirstOrDefaultAsync(cancellationToken);

        return latest is not null
            && latest.PredictedDiseaseId == diseaseId
            && DiagnosisResultPolicy.CertaintyOf(status, latest.PassedPolicy) == DiagnosisCertainty.Confident;
    }
}
