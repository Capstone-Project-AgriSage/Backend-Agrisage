using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Diagnosis;
using AgriSage.Domain.Features.Diagnosis.Entities;

namespace AgriSage.Application.Features.Diagnosis;

// The photo check in front of a crop model with fixed classes (AI_DIAGNOSIS.md D22). A general model judges the photo
// first; when it shows no plant or another plant, the crop model is not asked and the result is built here the way a
// general model's NONE is (GeneralModelPrompt): the first disease of the crop with no confidence, so the policy shows
// UNCERTAIN and D20 names nothing ("AI chưa nhận ra ảnh này"), never with a treatment or a product.
internal static class CropModelPhotoGate
{
    // Null when the photo goes to the crop model: a general model (it checks the photo itself, D21), no check available, or
    // a photo judged OK or unclear.
    public static async Task<AiPredictionResult?> KeepOutAsync(
        IAiPhotoCheck? photoCheck, AiModel model, IReadOnlyList<AiCandidate> candidates, byte[] photo, string contentType,
        string cropType, string cropName, string? caseReference, CancellationToken cancellationToken)
    {
        if (photoCheck is null || AiFrameworks.IsGeneralModel(model.Framework))
        {
            return null;
        }

        var check = await photoCheck.CheckAsync(photo, contentType, cropType, cropName, caseReference, cancellationToken);
        if (check is null || !DiagnosisResultPolicy.KeepsFromCropModel(check.PhotoCheck))
        {
            return null;
        }

        var label = candidates.First(c => !c.IsHealthy).Code;
        return new AiPredictionResult(
            label, 0m, [new AiClassScore(label, 0m)], model.Version, check.DurationMs,
            RawConfidence: null, ModelName: check.ModelName, IsStub: false, PhotoCheck: check.PhotoCheck, Reason: check.Reason);
    }
}
