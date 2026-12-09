using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Diagnosis;
using AgriSage.Domain.Features.Diagnosis.Enums;

namespace AgriSage.Application.Features.Diagnosis;

// One labelled photo through the same model, candidates and policy as a real case of that crop, without creating a case or
// writing anything (AI_DIAGNOSIS.md D1, D21). It is how the policy thresholds of a general model are chosen: run a folder of
// photos whose answer is known and compare what the Farmer would have been shown.
public sealed class DiagnosisEvaluator(
    IAgriSageDbContext context, IAiDiagnosisClient client, IDateTimeProvider clock, IAiPhotoCheck? photoCheck = null)
{
    // What the Farmer would read for this photo. Error is set (and the rest empty) when no result would be shown:
    // NO_ACTIVE_MODEL, CROP_NOT_SUPPORTED_BY_MODEL, AI_SERVICE_UNAVAILABLE, CLASS_NOT_FOR_CROP.
    // Shown = the disease code the Farmer would see, or null when the result is not recognised (D20).
    public sealed record Outcome(
        string? ModelVersion,
        string? PredictedClassLabel,
        decimal Confidence,
        decimal Margin,
        string? Certainty,
        string? Shown,
        string? Alternative,
        string? PhotoCheck,
        string? Reason,
        int? DurationMs,
        string? Error);

    public async Task<Outcome> EvaluateAsync(
        string cropType, byte[] photo, string contentType, string fileName, string? farmerNote,
        CancellationToken cancellationToken)
    {
        var model = CropModels.ForCrop(await CropModels.ActiveAsync(context, cancellationToken), cropType)?.Model;
        var policy = model is null ? null : await DiagnosisAiRunner.ActivePolicyAsync(context, model, clock.UtcNow, cancellationToken);
        if (model is null || policy is null)
        {
            return Failed(null, "NO_ACTIVE_MODEL");
        }

        var candidates = await DiagnosisAiRunner.CandidatesAsync(context, model, cropType, cancellationToken);
        if (!candidates.Any(c => !c.IsHealthy))
        {
            return Failed(model.Version, "CROP_NOT_SUPPORTED_BY_MODEL");
        }

        var cropName = CropCatalog.Find(cropType)?.Name ?? cropType;
        AiPredictionResult result;
        try
        {
            // The same photo check as a real case (D22).
            var keptOut = await CropModelPhotoGate.KeepOutAsync(
                photoCheck, model, candidates, photo, contentType, cropType, cropName, "EVAL " + fileName, cancellationToken);
            using var stream = new MemoryStream(photo, writable: false);
            result = keptOut ?? await client.PredictAsync(
                new AiPredictionRequest(
                    stream, fileName, contentType, DiagnosisAiRunner.RequestedTopK, "EVAL " + fileName, model.Framework, cropType,
                    cropName, candidates, farmerNote),
                cancellationToken);
        }
        catch (AiServiceUnavailableException)
        {
            return Failed(model.Version, "AI_SERVICE_UNAVAILABLE");
        }

        if (!candidates.Any(c => c.Code == result.PredictedClassLabel))
        {
            return Failed(model.Version, "CLASS_NOT_FOR_CROP");
        }

        var (scores, confidence, margin, passed) = DiagnosisAiRunner.Score(policy, result);
        var certainty = passed ? DiagnosisCertainty.Confident : DiagnosisCertainty.Uncertain;
        var recognized = DiagnosisResultPolicy.Recognizes(certainty, confidence);
        var alternative = DiagnosisResultPolicy.AlternativeOf(
            certainty, confidence, result.PredictedClassLabel, scores.Select(s => (s.ClassLabel, s.Confidence)));

        return new Outcome(
            result.ModelVersion, result.PredictedClassLabel, confidence, margin, EnumText.Format(certainty),
            recognized ? result.PredictedClassLabel : null, alternative, result.PhotoCheck, result.Reason,
            result.InferenceDurationMs, null);
    }

    private static Outcome Failed(string? modelVersion, string error) =>
        new(modelVersion, null, 0m, 0m, null, null, null, null, null, null, error);
}
