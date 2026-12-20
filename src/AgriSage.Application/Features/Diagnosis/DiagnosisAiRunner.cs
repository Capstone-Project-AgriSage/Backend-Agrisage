using System.Text.Json;
using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Common;
using AgriSage.Domain.Features.Diagnosis;
using AgriSage.Domain.Features.Diagnosis.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgriSage.Application.Features.Diagnosis;

// Runs the AI on the primary photo of a case and stores the outcome (AI_DIAGNOSIS.md D1-D6, D10).
//
// The caller has already committed the case (SUBMITTED or FAILED) with its photo. This step reads, calls the AI service
// with NO transaction and no tracked entity open, then re-reads the case and records the result in one save:
// StartProcessing -> RecordInference -> CompleteAi / FailAi. A crash in between leaves the case SUBMITTED, which its
// Farmer can retry. When the case is first created an AI failure never throws: it is stored as a FAILED inference (or
// none, without a model). The Farmer's retry passes failWhenUnavailable: an unreachable service is then reported (503) and
// nothing is recorded, so retrying while the service is down does not pile up FAILED rows. A successful answer is the
// result the Farmer reads (2.0): its certainty and the products suggested for it go to the audit in the same save (D13).
public sealed class DiagnosisAiRunner(
    IAgriSageDbContext context,
    IAiDiagnosisClient client,
    IDateTimeProvider clock,
    IRowLockService rowLocks,
    DiagnosisResultBuilder results,
    AuditTrail audit,
    IOptions<AiDiagnosisOptions> options,
    ILogger<DiagnosisAiRunner> logger,
    IAiPhotoCheck? photoCheck = null)
{
    // The service is always asked for the whole distribution; screens cut it to the policy's top_k (D6).
    public const int RequestedTopK = 5;

    private const string FailedLabel = "ERROR";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task RunAsync(
        Guid caseId, byte[] photo, string contentType, string fileName, CancellationToken cancellationToken,
        bool failWhenUnavailable = false)
    {
        var caseInfo = await context.DiagnosisCases.AsNoTracking()
            .Where(c => c.Id == caseId).Select(c => new { c.CaseNumber, c.CropType, c.FarmerNote }).FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("Diagnosis case", caseId);
        var caseNumber = caseInfo.CaseNumber;

        var now = clock.UtcNow;
        // The crop's own model when it has one (e.g. dragon fruit), otherwise the general model (D19).
        var model = CropModels.ForCrop(await CropModels.ActiveAsync(context, cancellationToken), caseInfo.CropType)?.Model;
        var policy = model is null ? null : await ActivePolicyAsync(context, model, now, cancellationToken);

        if (model is null || policy is null)
        {
            // Nothing to call and nothing to record against: the case fails until a model is configured and it is retried.
            logger.LogWarning("Diagnosis case {CaseNumber}: no ACTIVE AI model with an effective ACTIVE policy.", caseNumber);
            if (failWhenUnavailable)
                throw new AiServiceUnavailableException();

            var failed = await LoadCaseAsync(caseId, cancellationToken);
            failed.StartProcessing();
            failed.FailAi();
            await context.SaveChangesAsync(cancellationToken);

            return;
        }

        AiPredictionResult? result = null;
        string? error = null;
        // The model may only answer a disease of the crop the Farmer chose, or healthy (AI_DIAGNOSIS.md 2.2).
        var candidates = await CandidatesAsync(context, model, caseInfo.CropType, cancellationToken);
        if (!candidates.Any(c => !c.IsHealthy))
        {
            // The active model cannot name any disease of this crop: asking it would only return a wrong crop's disease.
            error = "CROP_NOT_SUPPORTED_BY_MODEL";
        }
        else
        {
            var cropName = CropCatalog.Find(caseInfo.CropType)?.Name ?? caseInfo.CropType;
            // A photo of no plant or of another plant never reaches a crop model (D22).
            result = await CropModelPhotoGate.KeepOutAsync(
                photoCheck, model, candidates, photo, contentType, caseInfo.CropType, cropName, caseNumber, cancellationToken);
            try
            {
                if (result is null)
                {
                    using var stream = new MemoryStream(photo, writable: false);
                    result = await client.PredictAsync(
                        new AiPredictionRequest(
                            stream, fileName, contentType, RequestedTopK, caseNumber, model.Framework, caseInfo.CropType,
                            cropName, candidates, caseInfo.FarmerNote),
                        cancellationToken);
                }
            }
            catch (AiServiceUnavailableException) when (!failWhenUnavailable)
            {
                error = "AI_SERVICE_UNAVAILABLE";
            }
        }

        Guid? predictedDiseaseId = null;
        if (result is not null)
        {
            (error, predictedDiseaseId) = await CheckAsync(result, model, candidates, cancellationToken);
        }

        // Read the case again under its row lock: it may have been cancelled, or completed by a second retry, while the AI
        // was working; StartProcessing then refuses it.
        await using var transaction = await context.BeginTransactionAsync(cancellationToken);
        await rowLocks.LockDiagnosisCaseAsync(caseId, cancellationToken);
        var diagnosisCase = await LoadCaseAsync(caseId, cancellationToken);
        diagnosisCase.StartProcessing();
        var image = diagnosisCase.Images.Where(i => !i.IsDeleted).OrderByDescending(i => i.IsPrimary).First();
        var inferredAt = clock.UtcNow;

        if (error is not null || result is null)
        {
            var failureOutput = JsonSerializer.Serialize(new { error }, Json);
            diagnosisCase.RecordInference(
                image.Id, model, policy, FailedLabel, 0m, false, AiInferenceStatus.Failed, inferredAt,
                rawOutput: failureOutput);
            diagnosisCase.FailAi();
            logger.LogWarning("Diagnosis case {CaseNumber}: AI result refused ({Error}).", caseNumber, error);
        }
        else
        {
            var (scores, confidence, margin, passed) = Score(policy, result);

            diagnosisCase.RecordInference(
                image.Id, model, policy, result.PredictedClassLabel, confidence, passed, AiInferenceStatus.Success, inferredAt,
                predictedDiseaseId,
                JsonSerializer.Serialize(scores.Select(s => new { classLabel = s.ClassLabel, confidence = s.Confidence }), Json),
                JsonSerializer.Serialize(new
                {
                    rawConfidence = result.RawConfidence,
                    modelName = result.ModelName,
                    modelVersion = result.ModelVersion,
                    stub = result.IsStub,
                    photoCheck = result.PhotoCheck,
                    reason = result.Reason,
                    margin,
                    error = (string?)null
                }, Json),
                result.InferenceDurationMs);
            diagnosisCase.CompleteAi();
            await RecordResultAsync(caseId, result.PredictedClassLabel, predictedDiseaseId, passed, cancellationToken);
        }

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // The answer is evidence only if it comes from the model chosen for the case's crop (its version), is not a simulation
    // outside Development and names one of the model's classes that is a known disease.
    private async Task<(string? Error, Guid? DiseaseId)> CheckAsync(
        AiPredictionResult result, Domain.Features.Diagnosis.Entities.AiModel model, IReadOnlyList<AiCandidate> candidates,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(result.ModelVersion, model.Version, StringComparison.Ordinal))
        {
            return ("MODEL_VERSION_MISMATCH", null);
        }

        if (result.IsStub && !options.Value.AllowStubResults)
        {
            return ("STUB_REFUSED", null);
        }

        List<string>? modelLabels;
        try
        {
            modelLabels = JsonSerializer.Deserialize<List<string>>(model.ClassLabels);
        }
        catch (JsonException)
        {
            modelLabels = null;
        }

        var labels = result.TopPredictions.Select(t => t.ClassLabel).Append(result.PredictedClassLabel).Distinct().ToList();
        if (modelLabels is null || labels.Any(l => !modelLabels.Contains(l)))
        {
            return ("UNKNOWN_CLASS_LABEL", null);
        }

        // A disease of another crop is never a result for this photo.
        if (!candidates.Any(c => c.Code == result.PredictedClassLabel))
        {
            return ("CLASS_NOT_FOR_CROP", null);
        }

        var disease = await context.Diseases.AsNoTracking()
            .Where(d => d.Code == result.PredictedClassLabel)
            .Select(d => (Guid?)d.Id)
            .FirstOrDefaultAsync(cancellationToken);

        return disease is null ? ("UNKNOWN_CLASS_LABEL", null) : (null, disease);
    }

    // What the Farmer is shown, kept for the record: the suggestions are computed at read time and follow the catalog.
    private async Task RecordResultAsync(
        Guid caseId, string classLabel, Guid? diseaseId, bool passed, CancellationToken cancellationToken)
    {
        var certainty = passed ? DiagnosisCertainty.Confident : DiagnosisCertainty.Uncertain;
        var disease = diseaseId is { } id
            ? await context.Diseases.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, cancellationToken)
            : null;
        var farmerProfileId = await context.DiagnosisCases.AsNoTracking()
            .Where(c => c.Id == caseId).Select(c => (Guid?)c.FarmerProfileId).FirstOrDefaultAsync(cancellationToken);
        var suggested = disease is not null && DiagnosisResultPolicy.OffersProducts(certainty, disease.IsHealthyClass)
            ? (await results.SuggestAsync(disease, farmerProfileId, cancellationToken)).Select(p => p.StoreProductId).ToList()
            : [];
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);

        audit.Record(
            "DIAGNOSIS_AI_RESULT", "DIAGNOSIS_CASE", caseId, storeId,
            newValues: new { Certainty = EnumText.Format(certainty), DiseaseCode = classLabel, SuggestedStoreProductIds = suggested });
    }

    // The model's effective ACTIVE policy at this instant, or null.
    internal static Task<Domain.Features.Diagnosis.Entities.AiPolicyConfig?> ActivePolicyAsync(
        IAgriSageDbContext context, Domain.Features.Diagnosis.Entities.AiModel model, DateTimeOffset now,
        CancellationToken cancellationToken) =>
        context.AiPolicyConfigs.AsNoTracking()
            .Where(p => p.AiModelId == model.Id && p.Status == AiPolicyConfigStatus.Active
                && p.EffectiveFrom <= now && (p.EffectiveTo == null || p.EffectiveTo > now))
            .OrderByDescending(p => p.EffectiveFrom)
            .FirstOrDefaultAsync(cancellationToken);

    // D1: the stored scores (highest first, rounded), the confidence, the margin p1 - p2 and whether the policy is passed.
    internal static (List<AiClassScore> Scores, decimal Confidence, decimal Margin, bool Passed) Score(
        Domain.Features.Diagnosis.Entities.AiPolicyConfig policy, AiPredictionResult result)
    {
        var scores = result.TopPredictions
            .Select(t => new AiClassScore(t.ClassLabel, CostRounding.RoundUnitCost(t.Confidence)))
            .OrderByDescending(t => t.Confidence)
            .ToList();
        var confidence = CostRounding.RoundUnitCost(result.Confidence);
        var margin = CostRounding.RoundUnitCost(confidence - (scores.Count > 1 ? scores[1].Confidence : 0m));
        var passed = confidence >= policy.MinimumConfidence
            && (policy.MinimumMargin is null || margin >= policy.MinimumMargin);

        return (scores, confidence, margin, passed);
    }

    // The classes this case may be answered with: the active diseases of its crop that the model knows, plus the healthy
    // class. A crop model (fixed classes, FastAPI) only knows its own crop's diseases (D19).
    internal static async Task<IReadOnlyList<AiCandidate>> CandidatesAsync(
        IAgriSageDbContext context, Domain.Features.Diagnosis.Entities.AiModel model, string cropType,
        CancellationToken cancellationToken)
    {
        HashSet<string> modelLabels;
        try
        {
            modelLabels = (JsonSerializer.Deserialize<List<string>>(model.ClassLabels) ?? []).ToHashSet(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return [];
        }

        var diseases = await context.Diseases.AsNoTracking()
            .Where(d => d.IsActive && modelLabels.Contains(d.Code)
                && (d.IsHealthyClass || (d.CropType == cropType && d.ProblemType == ProblemType.Disease)))
            .OrderBy(d => d.IsHealthyClass).ThenBy(d => d.Code)
            .Select(d => new AiCandidate(d.Code, d.Name, d.Symptoms, d.IsHealthyClass))
            .ToListAsync(cancellationToken);

        return diseases;
    }

    private async Task<Domain.Features.Diagnosis.Entities.DiagnosisCase> LoadCaseAsync(Guid caseId, CancellationToken cancellationToken) =>
        await context.DiagnosisCases
            .Include(c => c.Images)
            .Include(c => c.Inferences)
            .FirstOrDefaultAsync(c => c.Id == caseId, cancellationToken)
        ?? throw new NotFoundException("Diagnosis case", caseId);
}
