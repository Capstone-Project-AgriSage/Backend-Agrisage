using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Features.Debt;
using Microsoft.Extensions.DependencyInjection;

namespace AgriSage.IntegrationTests.Infrastructure.Debt;

public class ManualDebtReviewDatabaseTests
{
    [CreditDbFact]
    public async Task Manual_posting_preserves_evidence_and_rejects_a_stale_review_without_increasing_debt()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        var today = BusinessCalendar.Today(e.Clock.UtcNow);
        var request = new ManualDebtEntryRequest(2_000_000, today.AddDays(30), "Đối chiếu sổ ký nhận",
            IncurredOn: today.AddYears(-2), IsOpeningDebt: true, ProofFileUrl: "https://example.test/proof.png", ExpectedBalance: 0);
        using (var scope = e.Scope())
        {
            var service = scope.ServiceProvider.GetRequiredService<IDebtService>();
            await Assert.ThrowsAsync<BusinessRuleException>(() => service.ManualAsync(e.FarmerId, request with { ProofFileUrl = null }, token));
            var saved = await service.ManualAsync(e.FarmerId, request, token);
            Assert.Equal(request.IncurredOn, saved.IncurredOn);
            Assert.Equal(request.ProofFileUrl, saved.ProofFileUrl);
            Assert.True(saved.IsOpeningDebt);
            Assert.Null(saved.InterestStartsOn);
        }
        using (var scope = e.Scope())
        {
            var service = scope.ServiceProvider.GetRequiredService<IDebtService>();
            await Assert.ThrowsAsync<ConflictException>(() => service.ManualAsync(e.FarmerId, request, token));
            Assert.Equal(2_000_000, (await service.AccountAsync(e.FarmerId, token)).CurrentBalance);
        }
    }
}
