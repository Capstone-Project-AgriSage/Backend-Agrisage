using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgriSage.Domain.Features.Diagnosis.Entities;
using AgriSage.Infrastructure.Ai;
using AgriSage.Infrastructure.Persistence;
using AgriSage.Infrastructure.Security;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgriSage.IntegrationTests.Infrastructure.Ai;

// AI_DIAGNOSIS.md D22: Gemini checks a photo before a crop model sees it. It only judges the photo (OK, NOT_THIS_CROP,
// NOT_A_PLANT), sends the key in the header only, and every problem lets the photo through (null). A fake HTTP handler
// answers; nothing reaches Google.
public sealed class GeminiPhotoCheckTests
{
    private const string Key = "AIzaTESTGEMINISECRET-PHOTO";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Reply(string answer) => JsonSerializer.Serialize(new
    {
        candidates = new[] { new { content = new { role = "model", parts = new object[] { new { text = answer } } }, finishReason = "STOP" } },
        modelVersion = "gemini-3.5-flash-lite-001",
    });

    [Fact]
    public void The_request_names_the_crop_and_asks_only_for_the_photo_check()
    {
        var body = GeminiPhotoCheck.RequestBody("image/jpeg", [1, 2, 3], "DRAGON_FRUIT", "Thanh long");
        using var document = JsonDocument.Parse(body.ToJsonString());
        var root = document.RootElement;

        Assert.Equal(GeminiPhotoCheck.SystemPrompt, root.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
        var parts = root.GetProperty("contents")[0].GetProperty("parts");
        Assert.Equal(Convert.ToBase64String([1, 2, 3]), parts[0].GetProperty("inlineData").GetProperty("data").GetString());
        Assert.Equal("Crop chosen by the farmer: Thanh long (DRAGON_FRUIT)", parts[1].GetProperty("text").GetString());
        var schema = root.GetProperty("generationConfig").GetProperty("responseJsonSchema");
        Assert.Equal(["OK", "NOT_THIS_CROP", "NOT_A_PLANT"],
            schema.GetProperty("properties").GetProperty("photoCheck").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
        Assert.False(schema.GetProperty("properties").TryGetProperty("label", out _), "the check never diagnoses");
    }

    [Theory]
    [InlineData("""{"photoCheck":"NOT_A_PLANT","reason":"Ảnh chụp một cái cốc"}""", "NOT_A_PLANT")]
    [InlineData("""{"photoCheck":"OK","reason":"Cành thanh long"}""", "OK")]
    [InlineData("""{"photoCheck":"BLURRED","reason":"Mờ"}""", null)]
    [InlineData("""{"reason":"thiếu"}""", null)]
    [InlineData("not json", null)]
    public void Only_a_listed_answer_is_read(string text, string? expected)
    {
        Assert.Equal(expected, GeminiPhotoCheck.ParseAnswer(text)?.PhotoCheck);
    }

    [CreditDbFact]
    public async Task The_check_sends_the_key_in_the_header_and_lets_the_photo_through_on_any_problem()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var protector = Protector();

        using var s = e.Scope();
        var db = s.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        GeminiPhotoCheck Check(Handler h) => new(Http(h), db, protector, NullLogger<GeminiPhotoCheck>.Instance) { RetryDelay = TimeSpan.Zero };
        byte[] photo = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];

        // No Google key yet: no call, the photo goes through.
        var unused = new Handler((_, _) => Task.FromResult(Json(Reply("""{"photoCheck":"NOT_A_PLANT","reason":"x"}"""))));
        Assert.Null(await Check(unused).CheckAsync(photo, "image/jpeg", "DRAGON_FRUIT", "Thanh long", "DG-1", Token));
        Assert.Empty(unused.Requests);

        var setting = new AiProviderSetting(AiProviderSetting.Google, "gemini-3.5-flash-lite", timeoutSeconds: 30);
        setting.SetApiKey(protector.Protect(Key), Key);
        setting.Configure("gemini-3.5-flash-lite", 30, true);
        db.AiProviderSettings.Add(setting);
        await db.SaveChangesAsync(Token);

        var answers = new Handler((_, _) => Task.FromResult(Json(Reply("""{"photoCheck":"NOT_A_PLANT","reason":"Ảnh chụp một cái cốc"}"""))));
        var result = await Check(answers).CheckAsync(photo, "image/jpeg", "DRAGON_FRUIT", "Thanh long", "DG-2", Token);
        Assert.NotNull(result);
        Assert.Equal("NOT_A_PLANT", result.PhotoCheck);
        Assert.Equal("Ảnh chụp một cái cốc", result.Reason);
        Assert.Equal("google:gemini-3.5-flash-lite-001", result.ModelName);
        var sent = answers.Requests.Single();
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/gemini-3.5-flash-lite:generateContent", sent.RequestUri!.ToString());
        Assert.Equal(Key, sent.Headers.GetValues("x-goog-api-key").Single());

        // A busy answer is tried once more.
        var calls = 0;
        var busyOnce = new Handler((_, _) => Task.FromResult(++calls == 1
            ? Json("""{"error":{"code":503,"status":"UNAVAILABLE"}}""", HttpStatusCode.ServiceUnavailable)
            : Json(Reply("""{"photoCheck":"NOT_THIS_CROP","reason":"Lá lúa"}"""))));
        Assert.Equal("NOT_THIS_CROP", (await Check(busyOnce).CheckAsync(photo, "image/jpeg", "DRAGON_FRUIT", "Thanh long", "DG-4", Token))!.PhotoCheck);
        Assert.Equal(2, busyOnce.Requests.Count);

        // Busy provider (twice), refused key, blocked prompt, broken answer, unreachable: all let the photo through.
        var problems = new Func<HttpResponseMessage>[]
        {
            () => Json("""{"error":{"code":503,"status":"UNAVAILABLE"}}""", HttpStatusCode.ServiceUnavailable),
            () => Json("""{"error":{"code":400,"status":"INVALID_ARGUMENT"}}""", HttpStatusCode.BadRequest),
            () => Json("""{"promptFeedback":{"blockReason":"SAFETY"}}"""),
            () => Json(Reply("""{"photoCheck":"MAYBE"}""")),
            () => throw new HttpRequestException("down"),
        };
        foreach (var problem in problems)
        {
            Assert.Null(await Check(new Handler((_, _) => Task.FromResult(problem()))).CheckAsync(
                photo, "image/jpeg", "DRAGON_FRUIT", "Thanh long", "DG-3", Token));
        }
    }

    private static AesGcmSecretProtector Protector() =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [AesGcmSecretProtector.ConfigurationKey] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        }).Build());

    private static HttpClient Http(Handler handler) => new(handler) { BaseAddress = new Uri(GeminiDiagnosisClient.BaseUrl) };

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return respond(request, cancellationToken);
        }
    }
}
