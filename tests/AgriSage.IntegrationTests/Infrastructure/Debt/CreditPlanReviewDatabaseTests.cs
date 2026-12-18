using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Features.Credit;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Orders;
using AgriSage.Application.Features.Payments;
using AgriSage.Domain.Features.Debt;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AgriSage.IntegrationTests.Infrastructure.Debt;

// Review of the credit plans (2026-12-18): block after X overdue days with an owner exception per order, rates per credit
// tier, waiving interest, moving instalments later, and the prepay preview. One unit costs 1,000,000 d.
public sealed class CreditPlanReviewDatabaseTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly CreditTerms Month = CreditTerms.EndOfMonth(1, 1.5m);
    private static CreditTerms SixPayments => CreditTerms.InInstallments(6, 1, 1m, 1.5m);

    private static async Task<T> Run<T>(CreditTestDatabase e, Func<IServiceProvider, Task<T>> act)
    {
        using var s = e.Scope();
        return await act(s.ServiceProvider);
    }

    private static Task<CreditPlanQuote> QuoteAsync(CreditTestDatabase e, decimal amount) =>
        Run(e, sp => sp.GetRequiredService<ICreditPlanService>().QuoteAsync(e.FarmerId, amount, Token));

    // A counter order paid at the end of the month, with the terms of today's quote.
    private static async Task<OrderResponse> CounterOrderAsync(CreditTestDatabase e, string? overdueReason = null)
    {
        var quote = await QuoteAsync(e, 1_000_000m);
        return await Run(e, sp => sp.GetRequiredService<IOrderService>().CreateAsync(new("REGISTERED", "CREDIT", "PICKUP",
            [new(e.StoreProductId, e.PackagingId, 1)], e.FarmerId,
            CreditPlan: new("END_OF_MONTH", TermsAccepted: true, TermsKey: quote.TermsKey), OverdueCreditReason: overdueReason), Token));
    }

    private static async Task ReceiveAsync(CreditTestDatabase e, CreditTerms terms, long quantity)
    {
        var order = await e.OrderAsync(quantity, Token);
        using (var s = e.Scope())
        {
            var db = s.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            (await db.Orders.SingleAsync(o => o.Id == order.Id, Token)).AcceptCreditTerms(terms, e.FarmerUserId, e.Clock.UtcNow);
            await db.SaveChangesAsync(Token);
        }

        await Run(e, sp => sp.GetRequiredService<IOrderConfirmationService>().ConfirmAsync(order.Id, Token));
        await Run(e, sp => sp.GetRequiredService<IOrderPickupService>().PickupAsync(order.Id,
            new([new(order.Items.Single().Id, [new(e.LotId, quantity)])]), Token));
    }

    private static Task<List<DebtEntry>> DebtsAsync(CreditTestDatabase e) => Run(e, sp => sp.GetRequiredService<AgriSageDbContext>()
        .DebtEntries.AsNoTracking().OrderBy(x => x.InstallmentNumber).ToListAsync(Token));

    private static async Task JobAsync(CreditTestDatabase e)
    {
        foreach (var account in await Run(e, sp => sp.GetRequiredService<DebtInterestJob>().DueAccountsAsync(Token)))
        {
            using var s = e.Scope();
            await s.ServiceProvider.GetRequiredService<DebtInterestJob>().AccrueAsync(account, Token);
        }
    }

    private static void At(CreditTestDatabase e, DateOnly day) => e.Clock.UtcNow = BusinessCalendar.StartOfDay(day).AddHours(9);

    [CreditDbFact]
    public async Task New_credit_is_refused_only_after_the_policy_days_and_the_owner_may_let_one_order_through()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await ReceiveAsync(e, Month, 1);
        var due = (await DebtsAsync(e)).Single().DueDate;

        // Default 7 days: a debt 7 days late does not block yet, 8 days late does.
        At(e, due.AddDays(7));
        var quote = await QuoteAsync(e, 1_000_000m);
        Assert.Equal((true, 7), (quote.Eligible, quote.OverdueCreditBlockDays));
        At(e, due.AddDays(8));
        Assert.Equal("OVERDUE_DEBT", (await QuoteAsync(e, 1_000_000m)).ReasonCode);
        await Assert.ThrowsAsync<BusinessRuleException>(() => CounterOrderAsync(e));

        // Staff cannot let it through; the owner can, with a reason kept on the order, and the order can be confirmed.
        e.User.Role = "SALES_STAFF";
        await Assert.ThrowsAnyAsync<Exception>(() => CounterOrderAsync(e, "Khách quen, hứa trả tuần sau"));
        e.User.Role = "STORE_OWNER";
        var allowed = await CounterOrderAsync(e, "Khách quen, hứa trả tuần sau");
        await Run(e, sp => sp.GetRequiredService<IOrderConfirmationService>().ConfirmAsync(allowed.Id, Token));
        var stored = await Run(e, sp => sp.GetRequiredService<AgriSageDbContext>().Orders.AsNoTracking().SingleAsync(o => o.Id == allowed.Id, Token));
        Assert.Equal((e.User.UserId, "Khách quen, hứa trả tuần sau"), (stored.OverdueCreditAllowedBy, stored.OverdueCreditReason));

        // 0 days: blocked from the first overdue day.
        await e.SetOverdueCreditBlockDaysAsync(0, Token);
        At(e, due.AddDays(1));
        Assert.Equal(("OVERDUE_DEBT", 0), ((await QuoteAsync(e, 1_000_000m)).ReasonCode, (await QuoteAsync(e, 1_000_000m)).OverdueCreditBlockDays));
    }

    [CreditDbFact]
    public async Task A_credit_tier_rate_replaces_the_store_rate_and_zero_means_no_interest()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        Assert.Equal(1m, (await QuoteAsync(e, 10_000_000m)).MonthlyInterestRate);

        await SetTierRatesAsync(e, 0m, 0m);
        var free = await QuoteAsync(e, 10_000_000m);
        Assert.Equal((0m, 0m), (free.MonthlyInterestRate, free.OverdueMonthlyRate));
        Assert.All(free.Plans.Where(p => p.Available), p => Assert.Equal(0m, p.TotalInterest));

        await SetTierRatesAsync(e, 0.5m, null);
        var half = await QuoteAsync(e, 10_000_000m);
        Assert.Equal((0.5m, 1.5m), (half.MonthlyInterestRate, half.OverdueMonthlyRate));
        Assert.Equal(125_000m, half.Plans.Single(p => p.Plan == "INSTALLMENTS" && p.Installments == 6).TotalInterest);
    }

    private static async Task SetTierRatesAsync(CreditTestDatabase e, decimal? monthly, decimal? overdue)
    {
        using var s = e.Scope();
        var db = s.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        (await db.CreditTiers.SingleAsync(t => t.Id == e.TierId, Token)).SetInterestRates(monthly, overdue);
        await db.SaveChangesAsync(Token);
    }

    [CreditDbFact]
    public async Task The_owner_may_waive_unpaid_interest_but_never_more_than_it()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await ReceiveAsync(e, SixPayments, 10);
        var debts = await DebtsAsync(e);
        At(e, debts[2].DueDate);
        await JobAsync(e);
        var entry = (await DebtsAsync(e)).First(x => x.InterestOutstanding > 0);
        var (interest, principal) = (entry.InterestOutstanding + entry.OverdueInterestOutstanding, entry.OutstandingAmount - entry.InterestOutstanding - entry.OverdueInterestOutstanding);

        var refused = await Assert.ThrowsAsync<BusinessRuleException>(() => Run(e, sp => sp.GetRequiredService<IDebtService>()
            .WaiveInterestAsync(entry.Id, new(interest + 1, "Khách khó khăn", "KHO_KHAN"), Token)));
        Assert.Equal("MORE_THAN_INTEREST", refused.Errors!["amount"].Single());

        e.User.Role = "SALES_STAFF";
        await Assert.ThrowsAnyAsync<Exception>(() => Run(e, sp => sp.GetRequiredService<IDebtService>()
            .WaiveInterestAsync(entry.Id, new(interest, "Khách khó khăn", "KHO_KHAN"), Token)));
        e.User.Role = "STORE_OWNER";

        await Run(e, sp => sp.GetRequiredService<IDebtService>().WaiveInterestAsync(entry.Id, new(interest, "Khách khó khăn", "KHO_KHAN"), Token));
        var after = (await DebtsAsync(e)).Single(x => x.Id == entry.Id);
        Assert.Equal((0m, 0m, principal), (after.InterestOutstanding, after.OverdueInterestOutstanding, after.OutstandingAmount));
    }

    [CreditDbFact]
    public async Task Moving_instalments_later_keeps_the_interest_unless_the_owner_charges_the_added_months()
    {
        foreach (var charge in new[] { false, true })
        {
            await using var e = await CreditTestDatabase.StartAsync(Token);
            await ReceiveAsync(e, SixPayments, 10);
            var before = await DebtsAsync(e);
            At(e, before[0].DueDate);
            await JobAsync(e);
            await Run(e, sp => sp.GetRequiredService<IDebtService>().RescheduleAsync(before[1].Id,
                new(2, charge, "Mất mùa do mưa trái vụ", "MAT_MUA"), Token));

            // Every payment not yet paid moves two months later; nothing is paid yet, so all six move.
            var moved = await DebtsAsync(e);
            Assert.Equal(before.Select(x => x.DueDate.AddMonths(2)), moved.Select(x => x.DueDate));
            Assert.Equal(before.Select(x => charge ? (DateOnly?)null : x.DueDate), moved.Select(x => x.InterestEndsOn));

            // Paid on the new dates: no late interest; without charging, the interest is the signed-off 250,000 d.
            var paid = 0m;
            foreach (var day in moved.Select(x => x.DueDate).Distinct().Order())
            {
                At(e, day);
                await JobAsync(e);
                var amount = (await DebtsAsync(e)).Where(x => x.DueDate == day).Sum(x => x.OutstandingAmount);
                await Run(e, sp => sp.GetRequiredService<IPaymentService>()
                    .ReceiveCashAsync(new("DEBT_REPAYMENT", amount, FarmerProfileId: e.FarmerId), Token));
                paid += amount;
            }
            var done = await DebtsAsync(e);
            Assert.Equal(0m, done.Sum(x => x.OverdueInterestAmount));
            if (charge) Assert.True(done.Sum(x => x.InterestAmount) > 250_000m);
            else Assert.Equal(250_000m, done.Sum(x => x.InterestAmount));
            Assert.Equal(10_000_000m + done.Sum(x => x.InterestAmount), paid);
        }
    }

    [CreditDbFact]
    public async Task Rescheduling_is_only_for_instalments_and_a_hardship_reason()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await ReceiveAsync(e, Month, 1);
        var entry = (await DebtsAsync(e)).Single();
        await Assert.ThrowsAsync<BusinessRuleException>(() => Run(e, sp => sp.GetRequiredService<IDebtService>()
            .RescheduleAsync(entry.Id, new(1, false, "Mất mùa", "MAT_MUA"), Token)));

        await using var f = await CreditTestDatabase.StartAsync(Token);
        await ReceiveAsync(f, SixPayments, 10);
        var first = (await DebtsAsync(f)).First();
        await Assert.ThrowsAsync<BusinessRuleException>(() => Run(f, sp => sp.GetRequiredService<IDebtService>()
            .RescheduleAsync(first.Id, new(1, false, "Ghi nhầm", "SAI_SOT"), Token)));
    }

    [CreditDbFact]
    public async Task Paying_part_early_shows_the_interest_it_saves()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await ReceiveAsync(e, SixPayments, 10);
        var last = (await DebtsAsync(e)).Last();
        At(e, BusinessCalendar.Today(e.Clock.UtcNow).AddDays(10));

        var preview = await Run(e, sp => sp.GetRequiredService<IDebtService>().PrepayPreviewAsync(last.Id, last.OutstandingAmount, Token));
        Assert.Equal((0m, last.OutstandingAmount), (preview.ToInterest, preview.ToPrincipal));
        Assert.True(preview.InterestSaved > 0, $"saved {preview.InterestSaved}");
        Assert.Equal(preview.UpcomingInterestBefore - preview.UpcomingInterestAfter, preview.InterestSaved);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Run(e, sp => sp.GetRequiredService<IDebtService>()
            .PrepayPreviewAsync(last.Id, last.OutstandingAmount + 1, Token)));

        // End of the month: no interest before the due date, so nothing to save.
        await using var m = await CreditTestDatabase.StartAsync(Token);
        await ReceiveAsync(m, Month, 1);
        var month = (await DebtsAsync(m)).Single();
        Assert.Equal(0m, (await Run(m, sp => sp.GetRequiredService<IDebtService>().PrepayPreviewAsync(month.Id, 500_000m, Token))).InterestSaved);
    }
}
