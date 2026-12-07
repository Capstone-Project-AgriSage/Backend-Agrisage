using AgriSage.Application.Features.Diagnosis;

namespace AgriSage.IntegrationTests.Tools;

// The evaluation report itself (no AI, no database): how each photo is judged from the Farmer's side.
public class DiagnosisEvaluationReportTests
{
    private static DiagnosisEvaluationTool.Row Row(
        string expected, string? shown, string? certainty, string? alternative = null, string? error = null, decimal confidence = 0.9m,
        string? predicted = null) =>
        new("RICE", expected, $"RICE/{expected}/x.jpg",
            new DiagnosisEvaluator.Outcome("gemini-x", predicted ?? shown, confidence, 0.5m, certainty, shown, alternative, "OK", "lý do, có phẩy", 900, error));

    [Theory]
    [InlineData("LEAF_BLAST", "LEAF_BLAST", "CONFIDENT", null, "CONFIDENT_RIGHT")]
    [InlineData("LEAF_BLAST", "BROWN_SPOT", "CONFIDENT", null, "CONFIDENT_WRONG")]
    [InlineData("LEAF_BLAST", "BROWN_SPOT", "UNCERTAIN", "LEAF_BLAST", "UNCERTAIN_RIGHT")]
    [InlineData("LEAF_BLAST", "BROWN_SPOT", "UNCERTAIN", null, "UNCERTAIN_WRONG")]
    [InlineData("LEAF_BLAST", null, "UNCERTAIN", null, "NOT_RECOGNIZED")]
    [InlineData("NOT_RECOGNIZED", null, "UNCERTAIN", null, "REJECTED_OK")]
    [InlineData("NOT_RECOGNIZED", "LEAF_BLAST", "UNCERTAIN", null, "JUNK_NAMED")]
    [InlineData("NOT_RECOGNIZED", "LEAF_BLAST", "CONFIDENT", null, "JUNK_CONFIDENT")]
    public void Each_photo_gets_a_verdict(string expected, string? shown, string certainty, string? alternative, string verdict) =>
        Assert.Equal(verdict, Row(expected, shown, certainty, alternative).Verdict);

    [Fact]
    public void Report_counts_per_crop_sweeps_thresholds_and_quotes_csv_cells()
    {
        DiagnosisEvaluationTool.Row[] rows =
        [
            Row("LEAF_BLAST", "LEAF_BLAST", "CONFIDENT", confidence: 0.92m),
            Row("LEAF_BLAST", "BROWN_SPOT", "CONFIDENT", confidence: 0.81m),
            Row("NOT_RECOGNIZED", null, "UNCERTAIN", confidence: 0m, predicted: "LEAF_BLAST"),
            Row("LEAF_BLAST", null, null, error: "AI_SERVICE_UNAVAILABLE"),
        ];

        var summary = DiagnosisEvaluationTool.Summary(rows);
        Assert.Contains("| RICE | 2 | 1 (50%) | 1 (50%) | 0 (0%) | 0 (0%) | 0 (0%) | 1 | 1 (100%) | 0 (0%) | 1 |", summary);
        Assert.Contains("| RICE | 0.90 | 1 (50%) | 1 (100%) |", summary);
        Assert.Contains("| RICE | 0.80 | 2 (100%) | 1 (50%) |", summary);
        Assert.Contains("RICE/LEAF_BLAST/x.jpg: AI_SERVICE_UNAVAILABLE", summary);

        var csv = DiagnosisEvaluationTool.Csv(rows);
        Assert.StartsWith("crop,expected,file,verdict,", csv);
        Assert.Contains("\"lý do, có phẩy\"", csv);
        Assert.Equal(5, csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }
}
