namespace AgriSage.IntegrationTests.Api;

// Test clients model separate user intents by default. Retry tests supply a fixed key explicitly.
internal sealed class FinancialOperationKeyHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri?.AbsolutePath ?? "";
        if (request.Method == HttpMethod.Post && !request.Headers.Contains("Idempotency-Key") &&
            (path == "/api/payments/cash" || path == "/api/payments/bank-transfer" ||
             path.EndsWith("/debt/manual-entries", StringComparison.Ordinal) || path.EndsWith("/adjust", StringComparison.Ordinal)))
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return base.SendAsync(request, cancellationToken);
    }
}
