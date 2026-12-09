using AgriSage.Domain.Features.Diagnosis.Enums;

namespace AgriSage.Domain.Features.Diagnosis;

// What the Farmer may read for a diagnosis case, now that no one reviews the AI (AI_DIAGNOSIS.md 2.0, D2, D3, D14, D15).
public static class DiagnosisResultPolicy
{
    // At most this many products are suggested for one result (D13).
    public const int MaxSuggestedProducts = 5;

    // A case left SUBMITTED this long was interrupted between its two saves (D4) and may be retried.
    public static readonly TimeSpan StuckSubmittedAfter = TimeSpan.FromMinutes(2);

    // Null when the case has no result to show: still running, failed, cancelled, or decided INCONCLUSIVE before 2.0.
    // latestPassedPolicy is the stored value of the latest SUCCESS inference, or null when there is none.
    public static DiagnosisCertainty? CertaintyOf(DiagnosisCaseStatus status, bool? latestPassedPolicy) => status switch
    {
        DiagnosisCaseStatus.Verified => DiagnosisCertainty.Verified,
        DiagnosisCaseStatus.AiCompleted or DiagnosisCaseStatus.UnderReview when latestPassedPolicy is { } passed =>
            passed ? DiagnosisCertainty.Confident : DiagnosisCertainty.Uncertain,
        _ => null
    };

    // Products only when the AI is confident about a disease; a Healthy leaf gets care tips only.
    public static bool OffersProducts(DiagnosisCertainty certainty, bool isHealthyClass) =>
        certainty == DiagnosisCertainty.Confident && !isHealthyClass;

    // An uncertain guess never comes with a pesticide.
    public static bool ShowsTreatment(DiagnosisCertainty certainty, TreatmentType type) =>
        certainty != DiagnosisCertainty.Uncertain || type != TreatmentType.Chemical;

    // Below this, an UNCERTAIN guess is not named to the Farmer: the AI did not recognise the photo (D20).
    public const decimal RecognizedFrom = 0.60m;

    // A second class at least this likely is named next to an UNCERTAIN guess ("A or B", D20).
    public const decimal AlternativeFrom = 0.25m;

    // False when the AI barely leans to any class (an object, a blurred photo, a general model's NONE).
    public static bool Recognizes(DiagnosisCertainty certainty, decimal confidence) =>
        certainty != DiagnosisCertainty.Uncertain || confidence >= RecognizedFrom;

    // The second class named with a recognised UNCERTAIN guess, or null. scores = the stored top predictions.
    public static string? AlternativeOf(
        DiagnosisCertainty certainty, decimal confidence, string predictedLabel,
        IEnumerable<(string Label, decimal Confidence)> scores) =>
        certainty == DiagnosisCertainty.Uncertain && Recognizes(certainty, confidence)
            ? scores.Where(s => s.Label != predictedLabel && s.Confidence >= AlternativeFrom)
                .OrderByDescending(s => s.Confidence).ThenBy(s => s.Label, StringComparer.Ordinal)
                .Select(s => s.Label).FirstOrDefault()
            : null;

    // A general model's judgement of a photo it was asked to check first (D21, D22).
    public const string PhotoNotAPlant = "NOT_A_PLANT";
    public const string PhotoNotThisCrop = "NOT_THIS_CROP";

    // A crop model with fixed classes always names one of its own classes, whatever the photo shows. A photo a general
    // model judged to show no plant, or another plant, is therefore not sent to it: the result is "not recognised" (D22).
    // Any other judgement, or none (the check could not be made), lets the photo through.
    public static bool KeepsFromCropModel(string? photoCheck) =>
        photoCheck is PhotoNotAPlant or PhotoNotThisCrop;

    public static bool CanRetry(DiagnosisCaseStatus status, DateTimeOffset submittedAt, DateTimeOffset now) =>
        status == DiagnosisCaseStatus.Failed
        || (status == DiagnosisCaseStatus.Submitted && now - submittedAt >= StuckSubmittedAfter);
}
