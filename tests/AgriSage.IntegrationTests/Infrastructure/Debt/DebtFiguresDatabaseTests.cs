using AgriSage.Application.Features.Customers;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Payments;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AgriSage.IntegrationTests.Infrastructure.Debt;

// Committee revision, round 1, against real PostgreSQL: every debt figure adds up the same way wherever it is shown.
// A1: original = paid + reduced + outstanding on every entry. A2: a list's "total for the filter" equals the dashboard card
// it came from. A3: the customer list's totals do not depend on the page. A4: "outside any season" is a filter. D2: an
// extension request closes once nothing is owed on its entry.
public sealed class DebtFiguresDatabaseTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<T> Run<T>(CreditTestDatabase e, Func<IServiceProvider, Task<T>> act)
    {
        using var s = e.Scope();
        return await act(s.ServiceProvider);
    }

    private static Task<T> Debts<T>(CreditTestDatabase e, Func<IDebtService, Task<T>> act) =>
        Run(e, sp => act(sp.GetRequiredService<IDebtService>()));

    private static async Task<Guid> DebtAsync(CreditTestDatabase e, long quantity = 1)
    {
        var order = await e.FulfillAsync(quantity, Token, withoutSeason: true);
        using var s = e.Scope();
        return (await s.ServiceProvider.GetRequiredService<AgriSageDbContext>().DebtEntries.AsNoTracking()
            .SingleAsync(x => x.OrderId == order.Id, Token)).Id;
    }

    private static async Task SetDueAsync(CreditTestDatabase e, Guid id, DateOnly due)
    {
        using var s = e.Scope();
        await s.ServiceProvider.GetRequiredService<AgriSageDbContext>().Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE debt_entries SET due_date = {due}, original_due_date = {due} WHERE id = {id}", Token);
    }

    private static Task PayAsync(CreditTestDatabase e, decimal amount) =>
        Run(e, async sp => await sp.GetRequiredService<IPaymentService>()
            .ReceiveCashAsync(new("DEBT_REPAYMENT", amount, FarmerProfileId: e.FarmerId), Token));

    private static async Task<Guid> AskExtensionAsync(CreditTestDatabase e, Guid entry)
    {
        using var s = e.Scope();
        var db = s.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        var request = new DebtExtensionRequest(e.StoreId, entry, e.FarmerId, "MAT_MUA", "Mất mùa nên xin dời", e.FarmerUserId, e.Clock.UtcNow);
        db.DebtExtensionRequests.Add(request);
        await db.SaveChangesAsync(Token);
        return request.Id;
    }

    private static async Task<DebtExtensionRequest> RequestAsync(CreditTestDatabase e, Guid id)
    {
        using var s = e.Scope();
        return await s.ServiceProvider.GetRequiredService<AgriSageDbContext>().DebtExtensionRequests.AsNoTracking()
            .SingleAsync(r => r.Id == id, Token);
    }

    [CreditDbFact]
    public async Task Every_entry_adds_up_and_the_filtered_totals_match_the_dashboard()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        // Fixture today: 05/10/2026. Four entries of 1, 2, 1 and 1 million.
        var paidOff = await DebtAsync(e);
        var reduced = await DebtAsync(e, 2);
        var writtenOff = await DebtAsync(e);
        var open = await DebtAsync(e);
        await SetDueAsync(e, paidOff, new DateOnly(2026, 9, 1));
        await SetDueAsync(e, reduced, new DateOnly(2026, 9, 20));
        await SetDueAsync(e, writtenOff, new DateOnly(2026, 9, 25));
        // Paid oldest-first: 1.3 million clears "paidOff" and takes 0.3 million off "reduced".
        await PayAsync(e, 1_300_000);
        await Debts(e, d => d.ActionAsync(reduced, "ADJUST", "Giảm do sai giá", 500_000, null, "SAI_SOT", Token));
        await Debts(e, d => d.ActionAsync(writtenOff, "CANCEL", "Tri ân khách", null, null, "TRI_AN", Token));

        var items = (await Debts(e, d => d.EntriesAsync(new() { PageSize = 100 }, Token))).Items.ToDictionary(i => i.Id);
        Assert.All(items.Values, i => Assert.Equal(i.OriginalAmount, i.TotalPaid + i.ReducedAmount + i.OutstandingAmount));
        Assert.Equal((1_000_000m, 0m, 0m), (items[paidOff].TotalPaid, items[paidOff].ReducedAmount, items[paidOff].OutstandingAmount));
        Assert.Equal((300_000m, 500_000m, 1_200_000m), (items[reduced].TotalPaid, items[reduced].ReducedAmount, items[reduced].OutstandingAmount));
        Assert.Equal((0m, 1_000_000m, 0m), (items[writtenOff].TotalPaid, items[writtenOff].ReducedAmount, items[writtenOff].OutstandingAmount));
        var detail = await Debts(e, d => d.EntryAsync(reduced, Token));
        Assert.Equal(detail.OriginalAmount, detail.TotalPaid + detail.ReducedAmount + detail.OutstandingAmount);
        Assert.Equal(500_000m, detail.ReducedAmount);

        var dashboard = await Debts(e, d => d.DashboardAsync(Token));
        var all = await Debts(e, d => d.EntriesSummaryAsync(new(), Token));
        Assert.Equal((4L, 5_000_000m, 1_300_000m, 1_500_000m, 2_200_000m), (all.Count, all.OriginalAmount, all.TotalPaid, all.ReducedAmount, all.OutstandingAmount));
        Assert.Equal(all.OriginalAmount, all.TotalPaid + all.ReducedAmount + all.OutstandingAmount);
        Assert.Equal(dashboard.TotalOutstandingDebt, all.OutstandingAmount);
        Assert.Equal(dashboard.TotalOverdueDebt, all.OverdueAmount);

        var owed = await Debts(e, d => d.EntriesSummaryAsync(new() { HasOutstanding = true }, Token));
        Assert.Equal((2L, dashboard.TotalOutstandingDebt), (owed.Count, owed.OutstandingAmount));
        var late = await Debts(e, d => d.EntriesSummaryAsync(new() { OverdueOnly = true }, Token));
        Assert.Equal((1L, dashboard.TotalOverdueDebt, 1_200_000m), (late.Count, late.OutstandingAmount, late.OverdueAmount));
        // Paging never changes the totals.
        Assert.Equal(all, await Debts(e, d => d.EntriesSummaryAsync(new() { Page = 2, PageSize = 1 }, Token)));

        var accounts = await Debts(e, d => d.AccountsSummaryAsync(new() { HasOutstanding = true }, Token));
        Assert.Equal((1L, dashboard.TotalOutstandingDebt, dashboard.TotalOverdueDebt), (accounts.Count, accounts.CurrentBalance, accounts.OverdueAmount));

        // "Thu nợ hôm nay / tháng này" open the repayments confirmed in that period; their total is the card's.
        var today = new DateOnly(2026, 10, 5);
        var collected = await Run(e, sp => sp.GetRequiredService<IPaymentService>().SummaryAsync(new()
            { PaymentContext = "DEBT_REPAYMENT", Status = "PAID", ConfirmedFrom = today, ConfirmedTo = today }, Token));
        Assert.Equal((1L, dashboard.CollectedToday, 1_300_000m), (collected.Count, collected.Amount, dashboard.CollectedToday));
        var month = await Run(e, sp => sp.GetRequiredService<IPaymentService>().SummaryAsync(new()
            { PaymentContext = "DEBT_REPAYMENT", Status = "PAID", ConfirmedFrom = new DateOnly(2026, 10, 1), ConfirmedTo = today }, Token));
        Assert.Equal(dashboard.CollectedThisMonth, month.Amount);
        var yesterday = await Run(e, sp => sp.GetRequiredService<IPaymentService>().SummaryAsync(new()
            { PaymentContext = "DEBT_REPAYMENT", ConfirmedFrom = today.AddDays(-1), ConfirmedTo = today.AddDays(-1) }, Token));
        Assert.Equal((0L, 0m), (yesterday.Count, yesterday.Amount));
    }

    [CreditDbFact]
    public async Task Entries_outside_any_season_can_be_listed_on_their_own()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var season = await Run(e, sp => sp.GetRequiredService<ICropSeasonService>().CreateAsync(
            new("DX-2026", "Đông Xuân 2026–2027", new DateOnly(2027, 2, 15), new DateOnly(2027, 3, 15), 30, new DateOnly(2026, 10, 1)), Token));
        var outside = await DebtAsync(e);
        var inSeason = await DebtAsync(e, 2);
        using (var s = e.Scope())
            await s.ServiceProvider.GetRequiredService<AgriSageDbContext>().Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE debt_entries SET origin_crop_season_id = {season.Id}, collection_crop_season_id = {season.Id} WHERE id = {inSeason}", Token);

        var ids = (await Debts(e, d => d.EntriesAsync(new() { WithoutCollectionSeason = true, PageSize = 100 }, Token))).Items.Select(i => i.Id);
        Assert.Equal([outside], ids);
        var summary = await Debts(e, d => d.EntriesSummaryAsync(new() { WithoutCollectionSeason = true }, Token));
        Assert.Equal((1L, 1_000_000m), (summary.Count, summary.OutstandingAmount));
        var refused = new DebtEntryListRequestValidator().Validate(new DebtEntryListRequest { WithoutCollectionSeason = true, CollectionSeasonId = season.Id });
        Assert.False(refused.IsValid);
    }

    [CreditDbFact]
    public async Task The_customer_list_totals_cover_every_page_and_match_the_dashboard()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var late = await DebtAsync(e, 3);
        await DebtAsync(e);
        await SetDueAsync(e, late, new DateOnly(2026, 9, 1));

        var dashboard = await Debts(e, d => d.DashboardAsync(Token));
        var customers = await Run(e, sp => sp.GetRequiredService<ICustomerService>().ListSummaryAsync(new() { Page = 5, PageSize = 1 }, Token));
        Assert.Equal((dashboard.TotalOutstandingDebt, dashboard.TotalOverdueDebt), (customers.CurrentDebt, customers.OverdueDebt));
        Assert.Equal((4_000_000m, 3_000_000m, 1L, 1L), (customers.CurrentDebt, customers.OverdueDebt, customers.Count, customers.CreditPurchaseCount));
        var noDebt = await Run(e, sp => sp.GetRequiredService<ICustomerService>().ListSummaryAsync(new() { HasDebt = false }, Token));
        Assert.Equal((0L, 0m, 0m), (noDebt.Count, noDebt.CurrentDebt, noDebt.OverdueDebt));
    }

    [CreditDbFact]
    public async Task An_extension_request_closes_once_nothing_is_owed_on_its_entry()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var paid = await DebtAsync(e);
        var cancelled = await DebtAsync(e);
        var adjusted = await DebtAsync(e);
        var partly = await DebtAsync(e);
        await SetDueAsync(e, paid, new DateOnly(2026, 9, 1));
        await SetDueAsync(e, partly, new DateOnly(2026, 9, 2));
        var onPaid = await AskExtensionAsync(e, paid);
        var onCancelled = await AskExtensionAsync(e, cancelled);
        var onAdjusted = await AskExtensionAsync(e, adjusted);
        var onPartly = await AskExtensionAsync(e, partly);

        // Oldest first: clears "paid", leaves 0.5 million on "partly".
        await PayAsync(e, 1_500_000);
        await Debts(e, d => d.ActionAsync(cancelled, "CANCEL", "Tri ân khách", null, null, "TRI_AN", Token));
        await Debts(e, d => d.ActionAsync(adjusted, "ADJUST", "Giảm hết do sai giá", 1_000_000, null, "SAI_SOT", Token));

        foreach (var id in new[] { onPaid, onCancelled, onAdjusted })
        {
            var closed = await RequestAsync(e, id);
            Assert.Equal((DebtExtensionRequest.Closed, (Guid?)null), (closed.Status, closed.DecidedBy));
            Assert.NotNull(closed.DecidedAt);
            Assert.False(string.IsNullOrWhiteSpace(closed.DecisionNote));
        }
        Assert.Equal(DebtExtensionRequest.Pending, (await RequestAsync(e, onPartly)).Status);
        var pending = await Run(e, sp => sp.GetRequiredService<IDebtExtensionService>().ListAsync(new("PENDING"), Token));
        Assert.Equal([onPartly], pending.Select(r => r.Id));
    }
}
