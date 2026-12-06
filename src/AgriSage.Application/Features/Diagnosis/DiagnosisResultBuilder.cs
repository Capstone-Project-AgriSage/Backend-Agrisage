using System.Text.Json;
using AgriSage.Application.Common;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Advisory;
using AgriSage.Application.Features.Products;
using AgriSage.Domain.Features.Diagnosis;
using AgriSage.Domain.Features.Diagnosis.Entities;
using AgriSage.Domain.Features.Diagnosis.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Diagnosis;

// The one place that decides what the Farmer reads for a case (AI_DIAGNOSIS.md 2.0, section 7): the latest successful
// inference as a CONFIDENT or UNCERTAIN result, or the review of a case decided before 2.0. Products come from the
// approved problem-to-product links at read time (D13, ADVISORY.md) and nothing is stored, so the answer follows the
// catalog, the prices and the stock as they are now.
public sealed class DiagnosisResultBuilder(IAgriSageDbContext context, AdvisoryEngine advisory)
{
    public const string UncertainHint = "RETAKE_PHOTO_OR_ASK_STORE";

    // An UNCERTAIN guess the AI barely leans to: the Farmer is asked to retake the photo, no disease is named (D20).
    public const string NotRecognizedHint = "PHOTO_NOT_RECOGNIZED";

    public sealed record LatestInference(
        Guid? PredictedDiseaseId, bool PassedPolicy, string PredictedClassLabel, decimal Confidence,
        IReadOnlyList<AiClassScore> Scores);

    // How an AI result is worded for the Farmer (D20): whether the guess is named, and the second class named with it.
    public sealed record Wording(bool Recognized, string? AlternativeLabel, string? Hint);

    public static Wording WordingOf(DiagnosisCertainty certainty, LatestInference inference)
    {
        var recognized = DiagnosisResultPolicy.Recognizes(certainty, inference.Confidence);
        var alternative = DiagnosisResultPolicy.AlternativeOf(
            certainty, inference.Confidence, inference.PredictedClassLabel,
            inference.Scores.Select(s => (s.ClassLabel, s.Confidence)));
        var hint = certainty != DiagnosisCertainty.Uncertain ? null : recognized ? UncertainHint : NotRecognizedHint;

        return new Wording(recognized, alternative, hint);
    }

    // The stored top predictions (ai_inferences.top_predictions), highest first; unreadable JSON reads as none.
    public static List<AiClassScore> ParseScores(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(json);

            return document.RootElement.EnumerateArray()
                .Select(e => new AiClassScore(
                    e.GetProperty("classLabel").GetString() ?? string.Empty, e.GetProperty("confidence").GetDecimal()))
                .OrderByDescending(s => s.Confidence)
                .ToList();
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return [];
        }
    }

    // The latest SUCCESS inference of each case; a case without one is absent.
    public async Task<IReadOnlyDictionary<Guid, LatestInference>> LatestAsync(
        IReadOnlyCollection<Guid> caseIds, CancellationToken cancellationToken)
    {
        var rows = await context.AiInferences.AsNoTracking()
            .Where(i => caseIds.Contains(i.DiagnosisCaseId) && i.Status == AiInferenceStatus.Success)
            .Select(i => new
            {
                i.Id, i.DiagnosisCaseId, i.PredictedDiseaseId, i.PassedPolicy, i.InferredAt, i.PredictedClassLabel, i.Confidence,
                i.TopPredictions
            })
            .ToListAsync(cancellationToken);

        return rows.GroupBy(r => r.DiagnosisCaseId).ToDictionary(
            g => g.Key,
            g =>
            {
                var latest = g.OrderByDescending(r => r.InferredAt).ThenByDescending(r => r.Id).First();

                return new LatestInference(
                    latest.PredictedDiseaseId, latest.PassedPolicy, latest.PredictedClassLabel, latest.Confidence,
                    ParseScores(latest.TopPredictions));
            });
    }

    // Null when there is nothing to show yet (or any more): see DiagnosisResultPolicy.CertaintyOf.
    public async Task<DiagnosisResultResponse?> ForCaseAsync(
        Guid caseId, Guid farmerProfileId, DiagnosisCaseStatus status, Disease? finalDisease, CancellationToken cancellationToken)
    {
        if (status == DiagnosisCaseStatus.Verified)
        {
            return finalDisease is null ? null : await ReviewedAsync(caseId, finalDisease, cancellationToken);
        }

        var latest = (await LatestAsync([caseId], cancellationToken)).GetValueOrDefault(caseId);
        if (DiagnosisResultPolicy.CertaintyOf(status, latest?.PassedPolicy) is not { } certainty
            || latest?.PredictedDiseaseId is not { } diseaseId)
        {
            return null;
        }

        var wording = WordingOf(certainty, latest);

        var disease = await context.Diseases.AsNoTracking().FirstOrDefaultAsync(d => d.Id == diseaseId, cancellationToken);
        if (disease is null)
        {
            return null;
        }

        var treatments = (await context.DiseaseTreatments.AsNoTracking()
                .Where(t => t.DiseaseId == disease.Id && t.IsActive)
                .OrderByDescending(t => t.Priority).ThenBy(t => t.Title).ThenBy(t => t.Id)
                .Select(t => new
                {
                    t.Id, t.TreatmentType, t.Title, t.Instructions, t.Precautions,
                    Ingredient = t.ActiveIngredient != null ? t.ActiveIngredient.Name : null
                })
                .ToListAsync(cancellationToken))
            // A guess the AI did not recognise gets no guidance at all: it would be about a disease no one named.
            .Where(t => wording.Recognized && DiagnosisResultPolicy.ShowsTreatment(certainty, t.TreatmentType))
            .Select((t, index) => new TreatmentResponse(
                t.Id, EnumText.Format(t.TreatmentType), t.Title, t.Instructions, t.Precautions, index + 1, null, t.Ingredient))
            .ToList();

        var products = DiagnosisResultPolicy.OffersProducts(certainty, disease.IsHealthyClass)
            ? await SuggestAsync(disease, farmerProfileId, cancellationToken)
            : [];

        var alternative = wording.AlternativeLabel is { } label
            ? await context.Diseases.AsNoTracking()
                .Where(d => d.Code == label)
                .Select(d => new DiseaseNameResponse(d.Code, d.Name))
                .FirstOrDefaultAsync(cancellationToken)
            : null;

        return new DiagnosisResultResponse(
            Summary(disease), null, treatments, products, EnumText.Format(certainty), wording.Hint, alternative);
    }

    // The approved crop-protection links of the disease, limited to what the Farmer can buy now (sellable, priced for the
    // Farmer's group, stock status). Order and limit: ADVISORY.md V8. A product with the same active ingredient but no
    // approved link is never offered.
    public async Task<IReadOnlyList<RecommendedProductResponse>> SuggestAsync(
        Disease disease, Guid? farmerProfileId, CancellationToken cancellationToken)
    {
        var outcome = await advisory.BuildAsync(disease, farmerProfileId, areaSqm: null, stage: null, cancellationToken);

        return outcome.Protection
            .Where(entry => entry.Product.StockStatus != AdvisoryStock.OutOfStock)
            .Select((entry, index) => new RecommendedProductResponse(
                entry.Product.StoreProductId, entry.Product.ProductId, entry.Product.Name, entry.Product.Sku,
                entry.Product.ImageUrl, entry.Product.Reason, index + 1))
            .ToList();
    }

    // A case decided before 2.0: the reviewer's disease and the recommendations stored on the current review, limited to
    // what can still be bought today.
    private async Task<DiagnosisResultResponse?> ReviewedAsync(Guid caseId, Disease disease, CancellationToken cancellationToken)
    {
        var review = await context.AgentReviews.AsNoTracking()
            .FirstOrDefaultAsync(r => r.DiagnosisCaseId == caseId && r.IsCurrent, cancellationToken);
        if (review is null)
        {
            return null;
        }

        var items = await context.RecommendationItems.AsNoTracking()
            .Include(r => r.DiseaseTreatment).ThenInclude(t => t!.ActiveIngredient)
            .Include(r => r.StoreProduct).ThenInclude(p => p!.Product)
            .Where(r => r.DiagnosisCaseId == caseId && r.AgentReviewId == review.Id && r.IsActive)
            .OrderBy(r => r.RankOrder).ThenBy(r => r.ApprovedAt)
            .ToListAsync(cancellationToken);

        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        var productIds = items.Where(r => r.StoreProductId != null).Select(r => r.StoreProductId!.Value).ToList();
        var sellable = (await CatalogRules.Sellable(context.StoreProducts.AsNoTracking(), storeId)
                .Where(sp => productIds.Contains(sp.Id)).Select(sp => sp.Id).ToListAsync(cancellationToken))
            .ToHashSet();

        var treatments = items
            .Where(r => r is { RecommendationType: RecommendationType.Treatment, DiseaseTreatment.IsActive: true })
            .Select(r => new TreatmentResponse(
                r.DiseaseTreatment!.Id,
                EnumText.Format(r.DiseaseTreatment.TreatmentType),
                r.DiseaseTreatment.Title,
                r.DiseaseTreatment.Instructions,
                r.DiseaseTreatment.Precautions,
                r.RankOrder,
                r.Reason,
                r.DiseaseTreatment.ActiveIngredient?.Name))
            .ToList();

        var products = items
            .Where(r => r.RecommendationType == RecommendationType.Product && r.StoreProduct is not null
                && sellable.Contains(r.StoreProduct.Id))
            .Select(r => new RecommendedProductResponse(
                r.StoreProduct!.Id,
                r.StoreProduct.ProductId,
                r.StoreProduct.Product.Name,
                r.StoreProduct.StoreSku ?? r.StoreProduct.Product.Sku,
                r.StoreProduct.Product.ImageUrl,
                r.Reason,
                r.RankOrder))
            .ToList();

        return new DiagnosisResultResponse(
            Summary(disease), review.Comment, treatments, products, EnumText.Format(DiagnosisCertainty.Verified), null, null);
    }

    public static DiseaseSummary Summary(Disease disease) =>
        new(disease.Id, disease.Code, disease.Name, disease.IsHealthyClass, disease.Symptoms, disease.Prevention);
}
