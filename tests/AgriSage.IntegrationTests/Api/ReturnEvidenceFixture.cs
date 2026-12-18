using System.Net.Http.Headers;
using AgriSage.Application.Features.Deliveries;

namespace AgriSage.IntegrationTests.Api;

internal static class ReturnEvidenceFixture
{
    public const string Url = "https://cdn.example.com/2026/12/0123456789abcdef0123456789abcdef.jpg";
    public static DeliveryProofUrls ProofUrls() => new(new FilesHttpTests.FakeStorage());

    public static async Task<string> UploadAsync(HttpClient farmer, CancellationToken token)
    {
        using var form = new MultipartFormDataContent();
        using var image = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4]);
        image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(image, "file", "return.png");
        var uploaded = await EndToEndHost.OkAsync(await farmer.PostAsync("/api/files/return-evidence", form, token), token);
        return uploaded.GetProperty("url").GetString()!;
    }
}
