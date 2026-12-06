using AgriSage.Application.Common;
using AgriSage.Domain.Features.Diagnosis;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Customers;
using AgriSage.Application.Features.Diagnosis;
using AgriSage.Domain.Features.Advisory;
using AgriSage.Domain.Features.Advisory.Entities;
using AgriSage.Domain.Features.Advisory.Enums;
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
    private sealed record ProblemRow(Guid Id, string Code, string Name, ProblemType ProblemType,
        string? SearchKeywords, string? Symptoms, string? Description, string CropType);

    // V11: a later call for the same Farmer and problem inside this window updates the latest session.
    private static readonly TimeSpan SessionReuseWindow = TimeSpan.FromMinutes(30);

    private const int SummaryLength = 140;

    public async Task<PagedResult<AdvisoryProblem>> ProblemsAsync(
        AdvisoryProblemListRequest request, CancellationToken cancellationToken)
    {
        await currentFarmer.GetAsync(cancellationToken);

        // Authenticate every caller; only the shared reference DTOs are cached, never the farmer or an advice session.
        var catalog = await CatalogCache.ReadAsync(cache, "advisory-problem-catalog-v2", new { },
            () => context.Diseases.AsNoTracking().Where(d => d.IsActive && !d.IsHealthyClass)
                .Select(d => new ProblemRow(d.Id, d.Code, d.Name, d.ProblemType, d.SearchKeywords, d.Symptoms, d.Description, d.CropType))
                .ToListAsync(cancellationToken), cancellationToken);
        IEnumerable<ProblemRow> rows = catalog;
        if (EnumText.TryParse<ProblemType>(request.Type, out var type))
        {
            rows = rows.Where(d => d.ProblemType == type);
        }

        if (CropCatalog.Normalize(request.CropType) is { } crop)
        {
            rows = rows.Where(d => d.CropType == crop);
        }

        var filtered = rows.ToList();
        var byId = filtered.ToDictionary(r => r.Id);

        var hits = ProblemSearch.Rank(filtered.Select(r => new ProblemSearch.Candidate(r.Id, r.Name, r.SearchKeywords, r.Symptoms)), request.Search);
        var items = hits
            .Skip(request.Skip)
            .Take(request.PageSize)
            .Select(hit =>
            {
                var row = byId[hit.Candidate.Id];

                return new AdvisoryProblem(
                    row.Id, row.Code, row.Name, EnumText.Format(row.ProblemType), Summarize(row.Symptoms ?? row.Description),
                    hit.MatchedBy == ProblemSearch.Match.None ? null : EnumText.Format(hit.MatchedBy), row.CropType);
            })
            .ToList();

        return new PagedResult<AdvisoryProblem>(items, request.Page, request.PageSize, hits.Count);
    }

    public async Task<AdvisoryRecommendationResponse> RecommendAsync(AdvisoryRecommendationRequest request, CancellationToken cancellationToken)
    {
        var farmer = await currentFarmer.GetAsync(cancellationToken);
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);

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

        if (disease.IsHealthyClass)
        {
            throw new BusinessRuleException("A healthy leaf needs no advice.");
        }

        // Growth stages are rice stages (ADVISORY.md, 2.2): another crop's problem ignores them.
        GrowthStage? stage = disease.CropType == CropCatalog.Rice && EnumText.TryParse<GrowthStage>(request.GrowthStage, out var parsed)
            ? parsed : null;
        var outcome = await engine.BuildAsync(disease, farmer.FarmerProfileId, request.AreaSqm, stage, cancellationToken);

        var session = await SaveSessionAsync(farmer.FarmerProfileId, storeId, disease, request, fromCase, stage, outcome, cancellationToken);
        var care = await CareGuidanceAsync(disease.Id, cancellationToken);

        return new AdvisoryRecommendationResponse(
            session.Id,
            new AdvisoryProblemDetail(
                disease.Id, disease.Code, disease.Name, EnumText.Format(disease.ProblemType),
                disease.Description, disease.Symptoms, disease.Causes, disease.Prevention, disease.CropType),
            care,
            request.AreaSqm,
            stage is null ? null : EnumText.Format(stage.Value),
            outcome.Protection.Select(e => e.Product).ToList(),
            outcome.Nutrition.Select(e => e.Product).ToList(),
            outcome.All.Any() ? null : outcome.EmptyReason ?? AdvisoryText.NothingInStore,
            AdvisoryText.SafetyNote);
    }

    private async Task<AdvisorySession> SaveSessionAsync(
        Guid farmerProfileId,
        Guid storeId,
        Domain.Features.Diagnosis.Entities.Disease disease,
        AdvisoryRecommendationRequest request,
        Guid? fromCase,
        GrowthStage? stage,
        AdvisoryEngine.Outcome outcome,
        CancellationToken cancellationToken)
    {
        var source = fromCase is null ? AdvisorySource.Text : AdvisorySource.DiagnosisCase;
        var window = clock.UtcNow - SessionReuseWindow;
        var session = await context.AdvisorySessions
            .Where(s => s.FarmerProfileId == farmerProfileId && s.DiseaseId == disease.Id && s.CreatedAt >= window)
            .OrderByDescending(s => s.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (session is null)
        {
            session = new AdvisorySession(
                storeId, farmerProfileId, disease.Id, source, fromCase, request.QueryText, request.AreaSqm, stage);
            context.AdvisorySessions.Add(session);
        }
        else
        {
            session.Refresh(source, fromCase, request.QueryText, request.AreaSqm, stage);
            context.AdvisorySessionItems.RemoveRange(
                await context.AdvisorySessionItems.Where(i => i.AdvisorySessionId == session.Id).ToListAsync(cancellationToken));
        }

        foreach (var entry in outcome.All)
        {
            context.AdvisorySessionItems.Add(new AdvisorySessionItem(
                session.Id,
                entry.Product.StoreProductId,
                entry.DiseaseProductId,
                entry.Product.RankOrder,
                entry.Product.Plan?.BaseQuantity,
                entry.Product.Plan?.TotalAmount));
        }

        audit.Record(
            "ADVISORY_RECOMMENDED", "ADVISORY_SESSION", session.Id, storeId,
            newValues: new
            {
                DiseaseCode = disease.Code,
                Source = EnumText.Format(source),
                request.AreaSqm,
                GrowthStage = stage is null ? null : EnumText.Format(stage.Value),
                StoreProductIds = outcome.All.Select(e => e.Product.StoreProductId).ToList()
            });
        await context.SaveChangesAsync(cancellationToken);

        return session;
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

    // Care and prevention guidance of the problem; its CHEMICAL treatments are replaced by the linked products.
    private Task<IReadOnlyList<TreatmentResponse>> CareGuidanceAsync(Guid diseaseId, CancellationToken cancellationToken) =>
        CatalogCache.ReadAsync(cache, "advisory-care", new { diseaseId },
            () => LoadCareGuidanceAsync(diseaseId, cancellationToken), cancellationToken);

    private async Task<IReadOnlyList<TreatmentResponse>> LoadCareGuidanceAsync(Guid diseaseId, CancellationToken cancellationToken) =>
        (await context.DiseaseTreatments.AsNoTracking()
                .Where(t => t.DiseaseId == diseaseId && t.IsActive && t.TreatmentType != TreatmentType.Chemical)
                .OrderByDescending(t => t.Priority).ThenBy(t => t.Title).ThenBy(t => t.Id)
                .Select(t => new { t.Id, t.TreatmentType, t.Title, t.Instructions, t.Precautions })
                .ToListAsync(cancellationToken))
            .Select((t, index) => new TreatmentResponse(
                t.Id, EnumText.Format(t.TreatmentType), t.Title, t.Instructions, t.Precautions, index + 1, null))
            .ToList();

    private static string? Summarize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var clean = text.Trim();

        return clean.Length <= SummaryLength ? clean : clean[..SummaryLength].TrimEnd() + "…";
    }
}
