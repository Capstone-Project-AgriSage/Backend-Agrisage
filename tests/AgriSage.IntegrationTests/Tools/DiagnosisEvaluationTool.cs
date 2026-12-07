using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Diagnosis;
using AgriSage.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AgriSage.IntegrationTests.Tools;

// Measures photo diagnosis on labelled photos (AI_DIAGNOSIS.md D1, D21). NOT a test: it runs only when AGRISAGE_AI_EVAL_DIR
// is set, calls the real provider (it costs API calls) with the ACTIVE model, candidates and policy read from the configured
// database (read-only: no case, no inference, no audit is written), and writes a report next to the photos.
//
// Folder layout: <dir>/<CROP_TYPE>/<EXPECTED>/<photo>.jpg|jpeg|png|webp
//   CROP_TYPE = RICE, DURIAN, COFFEE, CORN, MANGO, DRAGON_FRUIT
//   EXPECTED  = a disease code of that crop, HEALTHY, or NOT_RECOGNIZED (a hand, an object, another plant, a blurred photo)
//
//   AGRISAGE_AI_EVAL_DIR=D:\...\diagnosis-eval dotnet test tests/AgriSage.IntegrationTests --filter "FullyQualifiedName~DiagnosisEvaluationTool"
//   (optional) AGRISAGE_AI_EVAL_CROPS=RICE,DURIAN  only these crops
//
// Output: <dir>/report-<yyyyMMdd-HHmm>.csv (one row per photo) and .md (summary per crop + confidence threshold sweep).
public sealed class DiagnosisEvaluationTool
{
    public const string NotRecognized = "NOT_RECOGNIZED";
    private static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".webp"];

    public sealed class EvalFactAttribute : FactAttribute
    {
        public EvalFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
            : base(sourceFilePath, sourceLineNumber)
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AGRISAGE_AI_EVAL_DIR")))
            {
                Skip = "Diagnosis evaluation; set AGRISAGE_AI_EVAL_DIR to a folder of labelled photos to run it (calls the real AI).";
            }
        }
    }

    // Log: the warnings and errors the AI client logged for this photo (why a call failed).
    public sealed record Row(string Crop, string Expected, string File, DiagnosisEvaluator.Outcome Outcome, string? Log = null)
    {
        // What happened, from the Farmer's side.
        public string Verdict => Outcome.Error is not null ? "ERROR"
            : Expected == NotRecognized
                ? Outcome.Shown is null ? "REJECTED_OK" : Outcome.Certainty == "CONFIDENT" ? "JUNK_CONFIDENT" : "JUNK_NAMED"
                : Outcome.Shown is null ? "NOT_RECOGNIZED"
                : Outcome.Certainty == "CONFIDENT"
                    ? Outcome.Shown == Expected ? "CONFIDENT_RIGHT" : "CONFIDENT_WRONG"
                    : Outcome.Shown == Expected || Outcome.Alternative == Expected ? "UNCERTAIN_RIGHT" : "UNCERTAIN_WRONG";
    }

    [EvalFact]
    public async Task Run_labelled_photos_through_the_active_model()
    {
        var dir = Environment.GetEnvironmentVariable("AGRISAGE_AI_EVAL_DIR")!;
        var only = (Environment.GetEnvironmentVariable("AGRISAGE_AI_EVAL_CROPS") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var token = TestContext.Current.CancellationToken;

        var log = new LogCollector();
        await using var provider = Services(log);
        var rows = new List<Row>();
        foreach (var cropDir in Directory.GetDirectories(dir).OrderBy(d => d, StringComparer.Ordinal))
        {
            var crop = Path.GetFileName(cropDir).ToUpperInvariant();
            if (only.Count > 0 && !only.Contains(crop)) continue;
            foreach (var expectedDir in Directory.GetDirectories(cropDir).OrderBy(d => d, StringComparer.Ordinal))
            {
                var expected = Path.GetFileName(expectedDir).ToUpperInvariant();
                foreach (var file in Directory.GetFiles(expectedDir).Where(IsPhoto).OrderBy(f => f, StringComparer.Ordinal))
                {
                    // A scope per photo: a fresh DbContext, as for a real case.
                    await using var scope = provider.CreateAsyncScope();
                    var evaluator = scope.ServiceProvider.GetRequiredService<DiagnosisEvaluator>();
                    var outcome = await evaluator.EvaluateAsync(
                        crop, await File.ReadAllBytesAsync(file, token), ContentType(file), Path.GetFileName(file), null, token);
                    var row = new Row(crop, expected, Path.GetRelativePath(dir, file), outcome, log.Take());
                    rows.Add(row);
                    TestContext.Current.SendDiagnosticMessage($"{row.File}: {row.Verdict} ({outcome.Shown ?? "-"} {outcome.Certainty} {outcome.PhotoCheck})");
                }
            }
        }

        Assert.NotEmpty(rows);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);
        await File.WriteAllTextAsync(Path.Combine(dir, $"report-{stamp}.csv"), Csv(rows), new UTF8Encoding(true), token);
        await File.WriteAllTextAsync(Path.Combine(dir, $"report-{stamp}.md"), Summary(rows), new UTF8Encoding(false), token);
    }

    private static bool IsPhoto(string file) => Extensions.Contains(Path.GetExtension(file).ToLowerInvariant());

    private static string ContentType(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".webp" => "image/webp",
        _ => "image/jpeg",
    };

    // The API's own configuration (appsettings + Development + User Secrets + environment): the same database, providers,
    // keys and AI service as the local API. Only the AI client, the DbContext and the evaluator are used; nothing is hosted.
    private static ServiceProvider Services(ILoggerProvider log)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "AgriSage.sln"))) root = root.Parent;
        var api = Path.Combine(root!.FullName, "src", "AgriSage.Api");
        var secrets = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "UserSecrets", "6846d3dd-c916-4f07-a77a-fc69a19797d2", "secrets.json");
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(api, "appsettings.json"))
            .AddJsonFile(Path.Combine(api, "appsettings.Development.json"))
            .AddJsonFile(Path.Combine(api, "appsettings.Local.json"), optional: true)
            .AddJsonFile(secrets, optional: true)
            .AddEnvironmentVariables()
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning).AddProvider(log));
        services.AddHttpContextAccessor();
        services.AddInfrastructure(configuration);
        services.AddScoped<DiagnosisEvaluator>();

        return services.BuildServiceProvider();
    }

    internal static string Csv(IReadOnlyList<Row> rows)
    {
        static string Cell(object? value)
        {
            var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            return text.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
        }

        var csv = new StringBuilder("crop,expected,file,verdict,shown,certainty,predicted,confidence,margin,alternative,photo_check,error,duration_ms,reason,log\n");
        foreach (var r in rows)
        {
            var o = r.Outcome;
            csv.AppendJoin(',', new object?[]
            {
                r.Crop, r.Expected, r.File, r.Verdict, o.Shown, o.Certainty, o.PredictedClassLabel, o.Confidence, o.Margin,
                o.Alternative, o.PhotoCheck, o.Error, o.DurationMs, o.Reason, r.Log,
            }.Select(Cell)).Append('\n');
        }

        return csv.ToString();
    }

    internal static string Summary(IReadOnlyList<Row> rows)
    {
        static string Pct(int part, int whole) => whole == 0 ? "-" : $"{part} ({100.0 * part / whole:0}%)";

        var md = new StringBuilder("# Diagnosis evaluation\n\n");
        md.Append("Model: ").AppendJoin(", ", rows.Select(r => r.Outcome.ModelVersion).Where(v => v is not null).Distinct()).Append("\n\n");
        md.Append("Verdicts: CONFIDENT_RIGHT / CONFIDENT_WRONG (dangerous: a product is suggested) / UNCERTAIN_RIGHT (the right disease is named, ")
            .Append("alone or as \"A hoặc B\") / UNCERTAIN_WRONG / NOT_RECOGNIZED (\"chưa nhận ra ảnh\"); for NOT_RECOGNIZED photos: ")
            .Append("REJECTED_OK / JUNK_NAMED / JUNK_CONFIDENT.\n\n");

        md.Append("| Crop | Disease photos | Confident right | Confident WRONG | Uncertain right | Uncertain wrong | Not recognised | Junk photos | Junk rejected | Junk named | Errors |\n");
        md.Append("|---|---|---|---|---|---|---|---|---|---|---|\n");
        foreach (var crop in rows.GroupBy(r => r.Crop).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var labelled = crop.Where(r => r.Expected != NotRecognized && r.Outcome.Error is null).ToList();
            var junk = crop.Where(r => r.Expected == NotRecognized && r.Outcome.Error is null).ToList();
            int Count(IEnumerable<Row> set, params string[] verdicts) => set.Count(r => verdicts.Contains(r.Verdict));
            md.Append($"| {crop.Key} | {labelled.Count} | {Pct(Count(labelled, "CONFIDENT_RIGHT"), labelled.Count)} | ")
                .Append($"{Pct(Count(labelled, "CONFIDENT_WRONG"), labelled.Count)} | {Pct(Count(labelled, "UNCERTAIN_RIGHT"), labelled.Count)} | ")
                .Append($"{Pct(Count(labelled, "UNCERTAIN_WRONG"), labelled.Count)} | {Pct(Count(labelled, "NOT_RECOGNIZED"), labelled.Count)} | ")
                .Append($"{junk.Count} | {Pct(Count(junk, "REJECTED_OK"), junk.Count)} | {Pct(Count(junk, "JUNK_NAMED", "JUNK_CONFIDENT"), junk.Count)} | ")
                .Append($"{crop.Count(r => r.Outcome.Error is not null)} |\n");
        }

        // Which minimum confidence to choose: for each threshold, how many disease photos would be CONFIDENT and how many of
        // those would be right (margin ignored). The model's own number is not calibrated, so this is the evidence.
        md.Append("\n## Confidence threshold sweep (disease and healthy photos)\n\n");
        md.Append("| Crop | ≥ threshold | Confident | Of which right (precision) |\n|---|---|---|---|\n");
        foreach (var crop in rows.Where(r => r.Expected != NotRecognized && r.Outcome.Error is null).GroupBy(r => r.Crop)
                     .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            foreach (var threshold in new[] { 0.50m, 0.60m, 0.70m, 0.80m, 0.85m, 0.90m, 0.95m })
            {
                var confident = crop.Where(r => r.Outcome.Confidence >= threshold).ToList();
                var right = confident.Count(r => r.Outcome.PredictedClassLabel == r.Expected);
                md.Append($"| {crop.Key} | {threshold:0.00} | {Pct(confident.Count, crop.Count())} | {Pct(right, confident.Count)} |\n");
            }
        }

        var errors = rows.Where(r => r.Outcome.Error is not null).ToList();
        if (errors.Count > 0)
        {
            md.Append("\n## Errors\n\n");
            foreach (var r in errors) md.Append($"- {r.File}: {r.Outcome.Error}{(r.Log is null ? "" : " — " + r.Log)}\n");
        }

        return md.ToString();
    }

    // Collects the warnings and errors logged while one photo is evaluated; Take() hands them over and starts again.
    private sealed class LogCollector : ILoggerProvider, ILogger
    {
        private readonly List<string> _lines = [];

        public string? Take()
        {
            lock (_lines)
            {
                var text = _lines.Count == 0 ? null : string.Join(" | ", _lines);
                _lines.Clear();
                return text;
            }
        }

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            lock (_lines) _lines.Add(formatter(state, exception));
        }

        public void Dispose()
        {
        }
    }
}
