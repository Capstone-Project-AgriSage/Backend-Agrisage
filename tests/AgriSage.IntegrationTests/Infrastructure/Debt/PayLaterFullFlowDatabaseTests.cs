using AgriSage.Application.Common;
using AgriSage.Application.Features.Credit;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Orders;
using AgriSage.Application.Features.Payments;
using AgriSage.Domain.Features.Debt;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Debt.Enums;
using AgriSage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AgriSage.IntegrationTests.Infrastructure.Debt;

// Step 5 of the pay-later plan: a whole purchase of 10,000,000 d for each plan and tier, repaid early, on time and late,
// with the money of the signed-off tables. Goods are received on 5 October 2026; the open season is due four months later.
public sealed class PayLaterFullFlowDatabaseTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly DateOnly Received = new(2026, 10, 5);
    private static readonly CreateCropSeasonRequest FourMonths =
        new("DX-2026", "Đông Xuân 2026–2027", new DateOnly(2026, 12, 20), new DateOnly(2027, 1, 6), 30, new DateOnly(2026, 10, 1));

    private enum Pay { FirstDays, AfterThreeMonths, OnTime, FirstPaymentThirtyDaysLate }

    private sealed record Case(CreditTerms Terms, Pay How, decimal Interest, decimal LateInterest);

    private static CreditTerms Instalments(int count, int free) => CreditTerms.InInstallments(count, free, 1m, 1.5m);
    private static CreditTerms Season(int free) => CreditTerms.SeasonEnd(free, 1m, 1.5m);
    private static readonly CreditTerms Month = CreditTerms.EndOfMonth(1, 1.5m);

    [CreditDbFact]
    public Task Paying_on_time_costs_the_interest_of_the_signed_off_tables() => RunAsync(
    [
        new(Month, Pay.OnTime, 0m, 0m),
        new(Instalments(2, 1), Pay.OnTime, 50_000m, 0m), new(Instalments(2, 2), Pay.OnTime, 0m, 0m),
        new(Instalments(3, 1), Pay.OnTime, 100_000m, 0m), new(Instalments(3, 2), Pay.OnTime, 33_333m, 0m), new(Instalments(3, 3), Pay.OnTime, 0m, 0m),
        new(Instalments(6, 1), Pay.OnTime, 250_000m, 0m), new(Instalments(6, 2), Pay.OnTime, 166_668m, 0m), new(Instalments(6, 3), Pay.OnTime, 99_999m, 0m),
        new(Instalments(9, 1), Pay.OnTime, 400_000m, 0m), new(Instalments(9, 2), Pay.OnTime, 311_108m, 0m), new(Instalments(9, 3), Pay.OnTime, 233_334m, 0m),
        new(Instalments(12, 1), Pay.OnTime, 550_000m, 0m), new(Instalments(12, 2), Pay.OnTime, 458_330m, 0m), new(Instalments(12, 3), Pay.OnTime, 375_003m, 0m),
        new(Season(1), Pay.OnTime, 300_000m, 0m), new(Season(2), Pay.OnTime, 200_000m, 0m), new(Season(3), Pay.OnTime, 100_000m, 0m),
    ]);

    [CreditDbFact]
    public Task Paying_early_leaves_out_the_months_that_have_not_started() => RunAsync(
    [
        new(Month, Pay.FirstDays, 0m, 0m), new(Instalments(6, 1), Pay.FirstDays, 0m, 0m), new(Instalments(12, 1), Pay.FirstDays, 0m, 0m),
        new(Season(1), Pay.FirstDays, 0m, 0m),
        // Two payments on their dates, everything left on the third date: only the interest of months 2 and 3.
        new(Instalments(6, 1), Pay.AfterThreeMonths, 100_000m, 0m),
        new(Season(1), Pay.AfterThreeMonths, 200_000m, 0m),
    ]);

    [CreditDbFact]
    public Task Paying_the_first_payment_thirty_days_late_adds_the_late_rate_on_its_goods() => RunAsync(
    [
        new(Month, Pay.FirstPaymentThirtyDaysLate, 0m, 150_000m),
        new(Instalments(6, 1), Pay.FirstPaymentThirtyDaysLate, 250_000m, 25_000m),
        new(Season(1), Pay.FirstPaymentThirtyDaysLate, 300_000m, 150_000m),
    ]);

    // Reminders (app notice and SMS) name what the debt holds: a few days before a payment is due that must already be
    // everything to pay on the date, with no interest still to be added.
    [CreditDbFact]
    public async Task A_reminder_before_the_due_date_names_the_full_amount_of_that_payment()
    {
        foreach (var terms in new[] { Month, Instalments(6, 1), Instalments(12, 3), Season(1) })
        {
            await using var e = await CreditTestDatabase.StartAsync(Token);
            if (terms.Plan == CreditPlanType.SeasonEnd)
                await Run(e, sp => sp.GetRequiredService<ICropSeasonService>().CreateAsync(FourMonths, Token));
            await ReceiveAsync(e, terms);
            foreach (var debt in await DebtsAsync(e))
            {
                e.Clock.UtcNow = BusinessCalendar.StartOfDay(debt.DueDate.AddDays(-3)).AddHours(9);
                await JobAsync(e);
                var listed = (await Run(e, sp => sp.GetRequiredService<IDebtService>().EntriesAsync(new() { PageSize = 100 }, Token)))
                    .Items.Single(x => x.Id == debt.Id);
                Assert.Equal((terms.Plan, debt.InstallmentNumber, 0m), (terms.Plan, debt.InstallmentNumber, listed.Interest!.UpcomingInterest));
            }
        }
    }

    private static async Task RunAsync(IReadOnlyList<Case> cases)
    {
        var wrong = new List<string>();
        foreach (var c in cases)
        {
            await using var e = await CreditTestDatabase.StartAsync(Token);
            var (interest, late, paid, blockedWhileLate) = await PurchaseAsync(e, c);
            var label = $"{c.Terms.Plan} {c.Terms.Installments} payments, {c.Terms.InterestFreeMonths} free, {c.How}";
            if ((interest, late, paid) != (c.Interest, c.LateInterest, 10_000_000m + c.Interest + c.LateInterest))
                wrong.Add($"{label}: interest {interest}, late {late}, paid {paid}; expected {c.Interest}, {c.LateInterest}");
            if (c.How == Pay.FirstPaymentThirtyDaysLate && !blockedWhileLate) wrong.Add($"{label}: new credit was not refused while overdue");
        }

        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    private static async Task<(decimal Interest, decimal Late, decimal Paid, bool Blocked)> PurchaseAsync(CreditTestDatabase e, Case c)
    {
        if (c.Terms.Plan == CreditPlanType.SeasonEnd)
            await Run(e, sp => sp.GetRequiredService<ICropSeasonService>().CreateAsync(FourMonths, Token));
        await ReceiveAsync(e, c.Terms);

        var debts = await DebtsAsync(e);
        // The day each debt is paid.
        var dates = debts.Select((x, i) => (x.Id, Day: c.How switch
        {
            Pay.FirstDays => Received.AddDays(10),
            Pay.AfterThreeMonths => x.DueDate < Received.AddMonths(3) ? x.DueDate : Received.AddMonths(3),
            Pay.FirstPaymentThirtyDaysLate when i == 0 => x.DueDate.AddDays(30),
            _ => x.DueDate,
        })).ToList();

        var paid = 0m;
        var blocked = false;
        foreach (var day in dates.Select(d => d.Day).Distinct().Order())
        {
            // The daily job, then the farmer pays what those debts hold that day (earliest due first).
            e.Clock.UtcNow = BusinessCalendar.StartOfDay(day).AddHours(9);
            await JobAsync(e);
            var due = dates.Where(d => d.Day == day).Select(d => d.Id).ToHashSet();
            var now = await DebtsAsync(e);
            if (c.How == Pay.FirstPaymentThirtyDaysLate && now.Any(x => x.OutstandingAmount > 0 && x.DueDate < day))
                blocked = (await Run(e, sp => sp.GetRequiredService<ICreditPlanService>().QuoteAsync(e.FarmerId, 1_000_000m, Token))).ReasonCode == "OVERDUE_DEBT";
            var amount = now.Where(x => due.Contains(x.Id)).Sum(x => x.OutstandingAmount);
            if (amount == 0) continue;
            await Run(e, sp => sp.GetRequiredService<IPaymentService>().ReceiveCashAsync(new("DEBT_REPAYMENT", amount, FarmerProfileId: e.FarmerId), Token));
            paid += amount;
        }

        var done = await DebtsAsync(e);
        Assert.All(done, x => Assert.Equal((0m, DebtEntryStatus.Paid), (x.OutstandingAmount, x.Status)));
        var account = await Run(e, sp => sp.GetRequiredService<AgriSageDbContext>().DebtAccounts.Where(a => a.Id == e.AccountId).Select(a => a.CurrentBalance).SingleAsync(Token));
        Assert.Equal(0m, account);
        Assert.Empty(await Run(e, sp => sp.GetRequiredService<DebtInterestJob>().DueAccountsAsync(Token)));
        return (done.Sum(x => x.InterestAmount), done.Sum(x => x.OverdueInterestAmount), paid, blocked);
    }

    private static async Task ReceiveAsync(CreditTestDatabase e, CreditTerms terms)
    {
        var order = await e.OrderAsync(10, Token);
        using (var s = e.Scope())
        {
            var db = s.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            (await db.Orders.SingleAsync(o => o.Id == order.Id, Token)).AcceptCreditTerms(terms, e.FarmerUserId, e.Clock.UtcNow);
            await db.SaveChangesAsync(Token);
        }

        await Run(e, sp => sp.GetRequiredService<IOrderConfirmationService>().ConfirmAsync(order.Id, Token));
        await Run(e, sp => sp.GetRequiredService<IOrderPickupService>().PickupAsync(order.Id,
            new([new(order.Items.Single().Id, [new(e.LotId, 10)])]), Token));
    }

    private static async Task<T> Run<T>(CreditTestDatabase e, Func<IServiceProvider, Task<T>> act)
    {
        using var s = e.Scope();
        return await act(s.ServiceProvider);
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
}
