using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Files;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Deliveries;

// A photo saved on a delivery attempt, incident, return pickup, or refund — including soft-deleted rows, which keep their
// history — cannot be deleted from storage (decision C-D3). Saved URLs may end with the storage key, query or fragment.
public sealed class DeliveryProofUsage(IAgriSageDbContext context) : IProofPhotoUsage
{
    public async Task<bool> IsUsedAsync(string storageKey, CancellationToken cancellationToken)
    {
        var suffix = "/" + storageKey;
        var query = suffix + "?";
        var fragment = suffix + "#";

        // Adjustment evidence is kept with its immutable submission audit, including rejected requests.
        await foreach (var values in context.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "STOCK_ADJUSTMENT_SUBMITTED" && a.NewValues != null)
            .Select(a => a.NewValues!).AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            using var json = System.Text.Json.JsonDocument.Parse(values);
            if (json.RootElement.TryGetProperty("evidenceImageUrl", out var image) && image.GetString() is { } url
                && (url.EndsWith(suffix, StringComparison.Ordinal) || url.Contains(query, StringComparison.Ordinal) || url.Contains(fragment, StringComparison.Ordinal)))
                return true;
        }

        if (await context.DebtEntries.IgnoreQueryFilters().AsNoTracking().AnyAsync(e => e.ProofFileUrl != null
            && (e.ProofFileUrl.EndsWith(suffix) || e.ProofFileUrl.Contains(query) || e.ProofFileUrl.Contains(fragment)), cancellationToken)) return true;
        return await context.Payments.IgnoreQueryFilters().AsNoTracking()
                   .AnyAsync(p => p.ProofFileUrl != null
                       && (p.ProofFileUrl.EndsWith(suffix) || p.ProofFileUrl.Contains(query) || p.ProofFileUrl.Contains(fragment)), cancellationToken)
               || await context.Refunds.IgnoreQueryFilters().AsNoTracking()
                   .AnyAsync(r => r.ProofFileUrl != null
                       && (r.ProofFileUrl.EndsWith(suffix) || r.ProofFileUrl.Contains(query) || r.ProofFileUrl.Contains(fragment)),
                       cancellationToken)
               || await context.DeliveryAttempts.IgnoreQueryFilters().AsNoTracking()
                   .AnyAsync(a => a.ProofImageUrl != null
                       && (a.ProofImageUrl.EndsWith(suffix) || a.ProofImageUrl.Contains(query) || a.ProofImageUrl.Contains(fragment)),
                       cancellationToken)
               || await context.SalesReturns.IgnoreQueryFilters().AsNoTracking()
                   .AnyAsync(r => r.EvidenceImageUrl != null
                       && (r.EvidenceImageUrl.EndsWith(suffix) || r.EvidenceImageUrl.Contains(query) || r.EvidenceImageUrl.Contains(fragment)),
                       cancellationToken)
               || await context.SalesReturnPickups.IgnoreQueryFilters().AsNoTracking()
                   .AnyAsync(p => p.ProofImageUrl != null
                       && (p.ProofImageUrl.EndsWith(suffix) || p.ProofImageUrl.Contains(query) || p.ProofImageUrl.Contains(fragment)),
                       cancellationToken)
               || await context.DeliveryIncidents.IgnoreQueryFilters().AsNoTracking()
                   .AnyAsync(i => i.EvidenceImageUrl != null
                       && (i.EvidenceImageUrl.EndsWith(suffix) || i.EvidenceImageUrl.Contains(query) || i.EvidenceImageUrl.Contains(fragment)),
                       cancellationToken);
    }
}
