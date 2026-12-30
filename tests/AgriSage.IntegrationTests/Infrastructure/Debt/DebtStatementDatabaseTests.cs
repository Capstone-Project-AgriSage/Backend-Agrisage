using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Payments;
using AgriSage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AgriSage.IntegrationTests.Infrastructure.Debt;

// F3.25: the customer's debt statement on real PostgreSQL.
public sealed class DebtStatementDatabaseTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<T> Run<T>(CreditTestDatabase e, Func<IServiceProvider, Task<T>> act)
    {
        using var s = e.Scope();
        return await act(s.ServiceProvider);
    }

    private static Task<T> Db<T>(CreditTestDatabase e, Func<AgriSageDbContext, Task<T>> act) =>
        Run(e, sp => act(sp.GetRequiredService<AgriSageDbContext>()));

    private static Task<PaymentResponse> PayAsync(CreditTestDatabase e, decimal amount) => Run(e, sp =>
        sp.GetRequiredService<IPaymentService>().ReceiveCashAsync(new("DEBT_REPAYMENT", amount, FarmerProfileId: e.FarmerId), Token));

    private static Task<DebtStatementResponse> StatementAsync(CreditTestDatabase e, DateOnly from, DateOnly to) => Run(e, sp =>
        sp.GetRequiredService<IDebtStatementService>().GetAsync(e.FarmerId, new() { FromDate = from, ToDate = to }, Token));

    private static DateOnly Today(CreditTestDatabase e) => BusinessCalendar.Today(e.Clock.UtcNow);

    private static void AddsUp(DebtStatementResponse s)
    {
        var t = s.Totals;
        Assert.Equal(s.Closing.Total, s.Opening.Total + t.Purchases + t.Interest + t.OverdueInterest - t.Payments - t.Returns - t.Reductions);
        Assert.Equal(s.Closing.Total, s.Lines.Count == 0 ? s.Opening.Total : s.Lines[^1].Balance);
        Assert.Equal(s.Closing.Total, s.OpenEntries.Sum(x => x.Total));
        Assert.Equal(s.Opening.Total + s.Lines.Sum(l => l.Increase - l.Decrease), s.Closing.Total);
    }

    [CreditDbFact]
    public async Task A_receipt_cancelled_as_a_mistake_is_not_on_the_statement_and_every_column_still_adds_up()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await e.FulfillAsync(1, Token, withoutSeason: true);
        await e.FulfillAsync(2, Token, withoutSeason: true);
        e.Clock.UtcNow = e.Clock.UtcNow.AddMinutes(1);
        await PayAsync(e, 200_000);
        e.Clock.UtcNow = e.Clock.UtcNow.AddMinutes(1);
        // Clears the first debt and takes 0.7 million off the second.
        var wrong = await PayAsync(e, 1_500_000);
        Assert.Equal((2, 1_300_000m), (wrong.Allocations.Count, wrong.DebtBalanceAfter));

        var preview = await Run(e, sp => sp.GetRequiredService<DebtReceiptReversals>().PreviewAsync(wrong.Id, Token));
        Assert.Null(preview.BlockedReason);
        await Run(e, sp => sp.GetRequiredService<DebtReceiptReversals>()
            .ReverseAsync(wrong.Id, new("Nhập nhầm số tiền", preview.AccountVersion, Guid.NewGuid()), Token));
        var today = Today(e);
        var corrected = await StatementAsync(e, today, today);
        AddsUp(corrected);
        Assert.Equal((2_800_000m, 200_000m, 2), (corrected.Closing.Total, corrected.Totals.Payments, corrected.OpenEntries.Count));

        // The right amount is then taken as usual.
        e.Clock.UtcNow = e.Clock.UtcNow.AddMinutes(1);
        Assert.Equal(2_300_000m, (await PayAsync(e, 500_000)).DebtBalanceAfter);
        var statement = await StatementAsync(e, today, today);
        AddsUp(statement);
        Assert.DoesNotContain(statement.Lines, l => l.Reference == wrong.PaymentNumber || l.Kind == "REDUCTION");
        Assert.Equal((3_000_000m, 700_000m, 2), (statement.Totals.Purchases, statement.Totals.Payments, statement.Lines.Count(l => l.Kind == "PAYMENT")));
        // The cancelled receipt is not in the opening balance of the next period either.
        e.Clock.UtcNow = e.Clock.UtcNow.AddDays(1);
        var next = await StatementAsync(e, Today(e), Today(e));
        AddsUp(next);
        Assert.Equal((2_300_000m, 0), (next.Opening.Total, next.Lines.Count));
    }

    [CreditDbFact]
    public async Task The_statement_carries_one_period_into_the_next()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var first = Today(e);
        await e.FulfillAsync(3, Token, withoutSeason: true);
        await PayAsync(e, 400_000);
        e.Clock.UtcNow = e.Clock.UtcNow.AddDays(10);
        await e.FulfillAsync(1, Token, withoutSeason: true);
        var entries = await Db(e, db => db.DebtEntries.AsNoTracking().OrderBy(x => x.CreatedAt).Select(x => x.Id).ToListAsync(Token));
        await Run(e, sp => sp.GetRequiredService<IDebtService>().ActionAsync(entries[0], "ADJUST", "Giảm do sai giá", 100_000, null, "SAI_SOT", Token));
        var later = Today(e);

        var october = await StatementAsync(e, first, later.AddDays(-1));
        var next = await StatementAsync(e, later, later.AddDays(30));
        var all = await StatementAsync(e, first, later);
        foreach (var s in new[] { october, next, all }) AddsUp(s);
        Assert.Equal((0m, 2_600_000m), (october.Opening.Total, october.Closing.Total));
        Assert.Equal((october.Closing, 3_500_000m, later), (next.Opening, next.Closing.Total, next.ToDate));
        Assert.Equal((next.Closing, 4_000_000m, 400_000m, 100_000m), (all.Closing, all.Totals.Purchases, all.Totals.Payments, all.Totals.Reductions));
        Assert.Equal(["PURCHASE", "PAYMENT", "PURCHASE", "REDUCTION"], all.Lines.Select(l => l.Kind));
        Assert.Equal("Farmer Test", all.Customer.Name);
        Assert.Equal((await Run(e, sp => sp.GetRequiredService<IDebtService>().AccountAsync(e.FarmerId, Token))).CurrentBalance, all.Closing.Total);
        await Assert.ThrowsAsync<BusinessRuleException>(() => StatementAsync(e, later.AddDays(1), later.AddDays(2)));
        await Assert.ThrowsAsync<NotFoundException>(() => Run(e, sp => sp.GetRequiredService<IDebtStatementService>()
            .GetAsync(Guid.NewGuid(), new() { FromDate = first, ToDate = later }, Token)));
    }
}
