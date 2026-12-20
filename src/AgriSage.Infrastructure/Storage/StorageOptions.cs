using AgriSage.Application.Common.Interfaces;

namespace AgriSage.Infrastructure.Storage;

// Supabase Storage settings ("Storage" section). Url and Bucket are not secret and are committed per environment;
// the secret key comes only from User Secrets (Storage:SecretKey) or the Storage__SecretKey environment variable.
public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    // Project URL, e.g. https://<project-ref>.supabase.co
    public string? Url { get; set; }

    public string Bucket { get; init; } = "product-images";

    // Public bucket for delivery proof and incident photos (kept apart from catalog images).
    public string DeliveryProofBucket { get; init; } = "delivery-proofs";

    // PRIVATE bucket for the photos Farmers send for AI diagnosis. Objects are only reachable through signed URLs.
    public string DiagnosisImageBucket { get; init; } = "diagnosis-images";

    // Supabase secret key (sb_secret_...) or legacy service_role key. Server side only; never sent to clients.
    public string? SecretKey { get; set; }

    // Set only by the Local host, never by configuration binding.
    public bool LocalFixture { get; private set; }

    public void UseLoopbackFixture()
    {
        LocalFixture = true;
        Url = "http://127.0.0.1:55997";
        SecretKey = "local-fixture-only";
    }

    public bool IsConfigured =>
        Uri.TryCreate(Url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps
            || (LocalFixture && Url == "http://127.0.0.1:55997" && SecretKey == "local-fixture-only"))
        && !string.IsNullOrWhiteSpace(Bucket) && !string.IsNullOrWhiteSpace(SecretKey);

    public string BucketFor(StorageArea area) => area switch
    {
        StorageArea.DeliveryProofs => DeliveryProofBucket,
        StorageArea.DiagnosisImages => DiagnosisImageBucket,
        _ => Bucket
    };
}
