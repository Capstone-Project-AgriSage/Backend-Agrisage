using AgriSage.Domain.Features.Diagnosis;
using AgriSage.Domain.Features.Diagnosis.Enums;

namespace AgriSage.UnitTests.Domain.Features.Diagnosis;

// What the Farmer reads without Human Review (AI_DIAGNOSIS.md 2.0, D2, D3, D14, D15).
public class DiagnosisResultPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 21, 3, 0, 0, TimeSpan.Zero);

    // D22: only a photo of no plant or of another plant is kept from a crop model; anything else, or no check, goes through.
    [Theory]
    [InlineData("NOT_A_PLANT", true)]
    [InlineData("NOT_THIS_CROP", true)]
    [InlineData("OK", false)]
    [InlineData("BLURRED", false)]
    [InlineData("TOO_FAR", false)]
    [InlineData(null, false)]
    public void Only_a_photo_of_no_plant_or_another_plant_is_kept_from_a_crop_model(string? photoCheck, bool keptOut)
    {
        Assert.Equal(keptOut, DiagnosisResultPolicy.KeepsFromCropModel(photoCheck));
    }

    [Theory]
    [InlineData(DiagnosisCaseStatus.AiCompleted, true, DiagnosisCertainty.Confident)]
    [InlineData(DiagnosisCaseStatus.AiCompleted, false, DiagnosisCertainty.Uncertain)]
    [InlineData(DiagnosisCaseStatus.UnderReview, true, DiagnosisCertainty.Confident)]
    [InlineData(DiagnosisCaseStatus.UnderReview, false, DiagnosisCertainty.Uncertain)]
    [InlineData(DiagnosisCaseStatus.Verified, false, DiagnosisCertainty.Verified)]
    public void A_case_with_an_answer_has_a_certainty(DiagnosisCaseStatus status, bool passed, DiagnosisCertainty expected) =>
        Assert.Equal(expected, DiagnosisResultPolicy.CertaintyOf(status, passed));

    [Theory]
    [InlineData(DiagnosisCaseStatus.Submitted)]
    [InlineData(DiagnosisCaseStatus.Processing)]
    [InlineData(DiagnosisCaseStatus.Failed)]
    [InlineData(DiagnosisCaseStatus.Cancelled)]
    [InlineData(DiagnosisCaseStatus.Inconclusive)]
    public void Nothing_is_shown_while_running_after_a_failure_a_cancel_or_an_inconclusive_review(DiagnosisCaseStatus status) =>
        Assert.Null(DiagnosisResultPolicy.CertaintyOf(status, true));

    [Fact]
    public void A_completed_case_without_a_successful_inference_shows_nothing() =>
        Assert.Null(DiagnosisResultPolicy.CertaintyOf(DiagnosisCaseStatus.AiCompleted, null));

    [Fact]
    public void Products_only_for_a_confident_disease()
    {
        Assert.True(DiagnosisResultPolicy.OffersProducts(DiagnosisCertainty.Confident, isHealthyClass: false));
        Assert.False(DiagnosisResultPolicy.OffersProducts(DiagnosisCertainty.Confident, isHealthyClass: true));
        Assert.False(DiagnosisResultPolicy.OffersProducts(DiagnosisCertainty.Uncertain, isHealthyClass: false));
        // A case reviewed before 2.0 keeps its stored recommendations; nothing new is suggested for it.
        Assert.False(DiagnosisResultPolicy.OffersProducts(DiagnosisCertainty.Verified, isHealthyClass: false));
    }

    [Theory]
    [InlineData(TreatmentType.Chemical, false)]
    [InlineData(TreatmentType.Cultural, true)]
    [InlineData(TreatmentType.Preventive, true)]
    [InlineData(TreatmentType.Other, true)]
    public void An_uncertain_guess_never_comes_with_a_pesticide(TreatmentType type, bool shown)
    {
        Assert.Equal(shown, DiagnosisResultPolicy.ShowsTreatment(DiagnosisCertainty.Uncertain, type));
        Assert.True(DiagnosisResultPolicy.ShowsTreatment(DiagnosisCertainty.Confident, type));
    }

    [Fact]
    public void A_failed_case_or_one_stuck_in_submitted_can_be_retried()
    {
        Assert.True(DiagnosisResultPolicy.CanRetry(DiagnosisCaseStatus.Failed, Now, Now));
        Assert.False(DiagnosisResultPolicy.CanRetry(DiagnosisCaseStatus.Submitted, Now, Now.AddSeconds(30)));
        Assert.True(DiagnosisResultPolicy.CanRetry(DiagnosisCaseStatus.Submitted, Now, Now.Add(DiagnosisResultPolicy.StuckSubmittedAfter)));
        Assert.False(DiagnosisResultPolicy.CanRetry(DiagnosisCaseStatus.AiCompleted, Now, Now.AddHours(1)));
        Assert.False(DiagnosisResultPolicy.CanRetry(DiagnosisCaseStatus.Cancelled, Now, Now.AddHours(1)));
    }

    // D20: an UNCERTAIN guess is named only when the AI leans to it; a confident or reviewed result is always named.
    [Theory]
    [InlineData(DiagnosisCertainty.Uncertain, 0.54, false)]
    [InlineData(DiagnosisCertainty.Uncertain, 0.0, false)]
    [InlineData(DiagnosisCertainty.Uncertain, 0.60, true)]
    [InlineData(DiagnosisCertainty.Uncertain, 0.73, true)]
    [InlineData(DiagnosisCertainty.Confident, 0.10, true)]
    [InlineData(DiagnosisCertainty.Verified, 0.0, true)]
    public void A_guess_is_named_only_when_the_ai_leans_to_it(DiagnosisCertainty certainty, double confidence, bool expected) =>
        Assert.Equal(expected, DiagnosisResultPolicy.Recognizes(certainty, (decimal)confidence));

    [Fact]
    public void A_close_second_class_is_named_next_to_an_uncertain_guess()
    {
        (string, decimal)[] close = [("CANKER", 0.662m), ("ANTHRACNOSE", 0.337m), ("HEALTHY", 0.001m)];
        (string, decimal)[] far = [("CANKER", 0.727m), ("HEALTHY", 0.234m), ("ANTHRACNOSE", 0.040m)];
        (string, decimal)[] flat = [("ANTHRACNOSE", 0.541m), ("CANKER", 0.240m), ("HEALTHY", 0.220m)];

        Assert.Equal("ANTHRACNOSE", DiagnosisResultPolicy.AlternativeOf(DiagnosisCertainty.Uncertain, 0.662m, "CANKER", close));
        Assert.Null(DiagnosisResultPolicy.AlternativeOf(DiagnosisCertainty.Uncertain, 0.727m, "CANKER", far));
        // Not recognised at all: nothing is named, not even a pair.
        Assert.Null(DiagnosisResultPolicy.AlternativeOf(DiagnosisCertainty.Uncertain, 0.541m, "ANTHRACNOSE", flat));
        // A confident result names one disease.
        Assert.Null(DiagnosisResultPolicy.AlternativeOf(DiagnosisCertainty.Confident, 0.662m, "CANKER", close));
    }
}
