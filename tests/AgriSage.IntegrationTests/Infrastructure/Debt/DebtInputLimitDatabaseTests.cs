using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Features.Debt;
using Microsoft.Extensions.DependencyInjection;

namespace AgriSage.IntegrationTests.Infrastructure.Debt;

// A mistyped year must not be saved: a manual debt, a changed due date and a season stay within three years of today.
public sealed class DebtInputLimitDatabaseTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<T> Run<T>(CreditTestDatabase e, Func<IServiceProvider, Task<T>> act)
    {
        using var s = e.Scope();
        return await act(s.ServiceProvider);
    }

    [CreditDbFact]
    public async Task A_due_date_or_a_harvest_far_from_today_is_refused()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var today = new DateOnly(2026, 10, 5); // the test clock, Vietnam day
        Task<DebtEntryResponse> Manual(DateOnly due) => Run(e, sp =>
            sp.GetRequiredService<IDebtService>().ReviewedManualAsync(e.FarmerId, new(1_000_000m, due, "Nợ cũ"), Token));

        await Assert.ThrowsAsync<BusinessRuleException>(() => Manual(new DateOnly(1990, 1, 1)));
        await Assert.ThrowsAsync<BusinessRuleException>(() => Manual(new DateOnly(9999, 12, 31)));
        await Manual(today.AddDays(-1095)); // an old debt moved from the paper book is still accepted
        var entry = await Manual(today.AddDays(30));

        await Assert.ThrowsAsync<BusinessRuleException>(() => Run(e, sp => sp.GetRequiredService<IDebtService>()
            .ActionAsync(entry.Id, "CHANGE_DUE_DATE", "Gõ nhầm", null, new DateOnly(9999, 12, 31), "KHAC", Token)));

        await Assert.ThrowsAsync<BusinessRuleException>(() => Run(e, sp => sp.GetRequiredService<ICropSeasonService>()
            .CreateAsync(new("Y9000", "Gõ nhầm năm", new(9000, 1, 1), new(9000, 2, 1), 30, today), Token)));
    }
}
