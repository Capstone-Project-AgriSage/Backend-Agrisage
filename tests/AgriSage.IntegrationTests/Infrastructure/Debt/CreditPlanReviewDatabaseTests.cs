using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Features.Credit;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Orders;
using AgriSage.Application.Features.Payments;
using AgriSage.Application.Features.Reports;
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

    [CreditDbFact]
    public async Task Third_month_keeps_the_signed_rate_after_a_tier_change()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await ReceiveAsync(e, SixPayments, 10);
        var entries = await DebtsAsync(e);
        At(e, entries[1].DueDate);
        await JobAsync(e);
        var accrued = (await DebtsAsync(e)).Sum(x => x.InterestAmount);
        Assert.True(accrued > 0);
        await SetTierRatesAsync(e, 0.5m, null);
        Assert.Equal(0.5m, (await QuoteAsync(e, 10_000_000m)).MonthlyInterestRate);
        At(e, entries[2].DueDate);
        await JobAsync(e);
        var after = await DebtsAsync(e);
        Assert.All(after, x => Assert.Equal(1m, x.MonthlyInterestRate));
        Assert.True(after.Sum(x => x.InterestAmount) > accrued);
    }

    [CreditDbFact]
    public async Task Dashboard_keeps_one_snapshot_when_a_cash_receipt_arrives_mid_read()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await ReceiveAsync(e, Month, 10);
        e.CommandHook.When = sql => sql.Contains("debt_entries");
        e.CommandHook.Then = async () => await Run(e, sp => sp.GetRequiredService<IPaymentService>()
            .ReceiveCashAsync(new("DEBT_REPAYMENT", 2_000_000m, FarmerProfileId: e.FarmerId), Token));
        var first = await Run(e, sp => sp.GetRequiredService<IDebtService>().DashboardAsync(Token));
        Assert.Null(e.CommandHook.When);
        Assert.Equal((10_000_000m, 0m), (first.TotalOutstandingDebt, first.CollectedToday));
        var next = await Run(e, sp => sp.GetRequiredService<IDebtService>().DashboardAsync(Token));
        Assert.Equal((8_000_000m, 2_000_000m), (next.TotalOutstandingDebt, next.CollectedToday));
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
            var request = new DebtRescheduleRequest(2, charge, "Mất mùa do mưa trái vụ", "MAT_MUA", Guid.NewGuid());
            Task<DebtEntryResponse> Move(DebtRescheduleRequest input) =>
                Run(e, sp => sp.GetRequiredService<IDebtService>().RescheduleAsync(before[1].Id, input, Token));
            await Move(request);
            await Move(request);
            await Assert.ThrowsAsync<ConflictException>(() => Move(request with { Months = 1 }));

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

        Assert.Equal(0m, preview.RemainingTotal);
        var first = (await DebtsAsync(e)).First();
        At(e, first.DueDate.AddDays(2));
        var late = await Run(e, sp => sp.GetRequiredService<IDebtService>().PrepayPreviewAsync(first.Id, 100_000m, Token));
        Assert.True(late.ToInterest > 0);
        Assert.Equal(100_000m, late.ToPrincipal + late.ToInterest);
        Assert.Equal(first.OutstandingAmount, (await DebtsAsync(e)).First().OutstandingAmount);
        await JobAsync(e);
        Assert.Equal(late.RemainingTotal + 100_000m, (await DebtsAsync(e)).First().OutstandingAmount);

        // End of the month: no interest before the due date, so nothing to save.
        await using var m = await CreditTestDatabase.StartAsync(Token);
        await ReceiveAsync(m, Month, 1);
        var month = (await DebtsAsync(m)).Single();
        Assert.Equal(0m, (await Run(m, sp => sp.GetRequiredService<IDebtService>().PrepayPreviewAsync(month.Id, 500_000m, Token))).InterestSaved);
    }

    [CreditDbFact]
    public async Task Extension_quote_requires_a_choice_does_not_write_and_rejects_a_stale_review()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await ReceiveAsync(e, CreditTerms.InInstallments(2, 1, 1m, 1.5m), 2);
        var first = (await DebtsAsync(e)).First();
        Task<DebtExtensionQuote> Quote(bool? charge) => Run(e, sp => sp.GetRequiredService<IDebtRolloverService>()
            .PreviewAsync(first.Id, new(charge, Months: 1), Token));
        await Assert.ThrowsAsync<BusinessRuleException>(() => Quote(null));
        var free = await Quote(false);
        var paid = await Quote(true);
        Assert.Equal((2, 10_000m, 10_000m), (free.ChangedCount, free.UpcomingBefore, free.UpcomingAfter));
        Assert.Equal((2_000_000m, 30_000m), (paid.Outstanding, paid.UpcomingAfter));
        Task<DebtEntryResponse> Apply(DebtExtensionQuote review) => Run(e, sp => sp.GetRequiredService<IDebtService>()
            .RescheduleAsync(first.Id, new(1, false, "Mất mùa do mưa", "MAT_MUA", Guid.NewGuid(), review), Token));
        await Assert.ThrowsAsync<ConflictException>(() => Apply(paid));
        Assert.Equal(first.DueDate, (await DebtsAsync(e)).First().DueDate);
        await Apply(free);
        var debts = await DebtsAsync(e);
        Assert.Equal(first.DueDate.AddMonths(1), debts.First().DueDate);
        Assert.Equal(free.Outstanding, debts.Sum(x => x.OutstandingAmount));
    }

    [CreditDbFact]
    public async Task Alternating_extensions_do_not_recharge_free_months()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await ReceiveAsync(e, CreditTerms.InInstallments(2, 1, 1m, 1.5m), 2);
        var first = (await DebtsAsync(e)).First();
        foreach (var charge in new[] { false, true, false })
            await Run(e, sp => sp.GetRequiredService<IDebtService>().RescheduleAsync(first.Id,
                new(1, charge, "Mất mùa do mưa", "MAT_MUA", Guid.NewGuid()), Token));
        var preview = await Run(e, sp => sp.GetRequiredService<IDebtService>().PreviewAsync(e.FarmerId, 2_000_000m, Token));
        Assert.Equal(30_000m, preview.InterestSaved);
        foreach (var entry in await DebtsAsync(e))
        {
            At(e, entry.DueDate);
            await JobAsync(e);
            await JobAsync(e);
            var due = (await DebtsAsync(e)).Single(x => x.Id == entry.Id).OutstandingAmount;
            await Run(e, sp => sp.GetRequiredService<IPaymentService>()
                .ReceiveCashAsync(new("DEBT_REPAYMENT", due, FarmerProfileId: e.FarmerId), Token));
        }
        var done = await DebtsAsync(e);
        Assert.Equal(30_000m, done.Sum(x => x.InterestAmount));
        Assert.Equal(0m, done.Sum(x => x.OutstandingAmount + x.OverdueInterestAmount));
    }

    [CreditDbFact]
    public async Task Joint_preview_matches_cash_with_catchup_and_manual_splits()
    {
        foreach (var manual in new[] { false, true })
        {
            await using var e = await CreditTestDatabase.StartAsync(Token);
            await ReceiveAsync(e, SixPayments, 10);
            var entries = await DebtsAsync(e);
            At(e, entries[1].DueDate.AddDays(1));
            var overdueOnly = await Run(e, sp => sp.GetRequiredService<IDebtService>()
                .PreviewAsync(e.FarmerId, 2_000_000m, Token));
            Assert.Equal(2, overdueOnly.Allocations.Count);
            Assert.Equal(0m, overdueOnly.InterestSaved);
            Assert.True(overdueOnly.ToInterest > 0);
            var amount = manual ? 2_000_000m : 6_000_000m;
            var ids = new[] { entries[0].Id, entries[5].Id };
            var p = await Run(e, sp => sp.GetRequiredService<IDebtService>().PreviewAsync(e.FarmerId,
                amount, Token, manual ? ids : null, manual ? [1_000_000m, 1_000_000m] : null));
            Assert.Equal(manual ? 2 : 4, p.Allocations.Count);
            Assert.True(p.ToInterest > 0 && p.InterestSaved > 0);
            Assert.Equal(amount, p.ToPrincipal + p.ToInterest);
            Assert.Equal(10_000_000m, (await DebtsAsync(e)).Sum(x => x.OutstandingAmount));
            await Run(e, sp => sp.GetRequiredService<IPaymentService>()
                .ReceiveCashAsync(new("DEBT_REPAYMENT", p.Amount, FarmerProfileId: e.FarmerId,
                    DebtAllocations: manual ? [new(ids[0], 1_000_000m), new(ids[1], 1_000_000m)] : null), Token));
            var after = await DebtsAsync(e);
            foreach (var row in p.Allocations)
                Assert.Equal(row.OutstandingAmount - row.AllocatedAmount, after.Single(x => x.Id == row.DebtEntryId).OutstandingAmount);
            Assert.Equal(10_000_000m - p.ToPrincipal, after.Sum(x => x.PrincipalOutstanding));
        }
    }

    // FB2 (committee, 2026-12-13): with interest, late interest, a waiver and a repayment, every debt figure shown to the owner
    // (debt page cards, the lists they open, the overview reports) is the same number.
    [CreditDbFact]
    public async Task With_interest_a_waiver_and_a_repayment_every_debt_figure_agrees()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await ReceiveAsync(e, SixPayments, 10);
        var debts = await DebtsAsync(e);
        At(e, debts[2].DueDate.AddDays(10));
        await JobAsync(e);
        var charged = (await DebtsAsync(e)).First(x => x.InterestOutstanding > 0);
        await Run(e, sp => sp.GetRequiredService<IDebtService>().WaiveInterestAsync(charged.Id,
            new(Math.Floor(charged.InterestOutstanding / 2), "Khách khó khăn", "KHO_KHAN"), Token));
        await Run(e, sp => sp.GetRequiredService<IPaymentService>()
            .ReceiveCashAsync(new("DEBT_REPAYMENT", 1_500_000m, FarmerProfileId: e.FarmerId), Token));

        var today = BusinessCalendar.Today(e.Clock.UtcNow);
        var d = await Run(e, sp => sp.GetRequiredService<IDebtService>().DashboardAsync(Token));
        var owed = await Run(e, sp => sp.GetRequiredService<IDebtService>().EntriesSummaryAsync(new() { HasOutstanding = true }, Token));
        var all = await Run(e, sp => sp.GetRequiredService<IDebtService>().EntriesSummaryAsync(new(), Token));
        var late = await Run(e, sp => sp.GetRequiredService<IDebtService>().EntriesSummaryAsync(new() { OverdueOnly = true }, Token));
        var customers = await Run(e, sp => sp.GetRequiredService<IDebtService>().AccountsSummaryAsync(new() { HasOutstanding = true }, Token));
        var aging = (await Run(e, sp => sp.GetRequiredService<IDebtReportService>().AgingAsync(new(), Token))).Totals;
        var groups = (await Run(e, sp => sp.GetRequiredService<IDebtReportService>().GroupsAsync(Token))).Rows;
        var exposure = (await Run(e, sp => sp.GetRequiredService<IOperationalReportService>().CreditAsync(Token))).Totals;
        var collected = (await Run(e, sp => sp.GetRequiredService<IDebtReportService>().CollectionsAsync(
            new() { FromDate = today, ToDate = today, GroupBy = "METHOD" }, Token))).Totals;
        var repayments = await Run(e, sp => sp.GetRequiredService<IPaymentService>().SummaryAsync(
            new() { PaymentContext = "DEBT_REPAYMENT", Status = "PAID", ConfirmedFrom = today, ConfirmedTo = today }, Token));

        var statement = await Run(e, sp => new FinancialStatementService(
            sp.GetRequiredService<AgriSageDbContext>(), e.Clock, sp.GetRequiredService<ISalesReportService>(),
            sp.GetRequiredService<IOperationalReportService>(), sp.GetRequiredService<IDebtReportService>())
            .ReadAsync(new() { FromDate = today, ToDate = today }, Token));
        Assert.Equal(d.TotalOutstandingDebt, statement.Total.Outstanding);
        Assert.Equal(d.CollectedToday, statement.Total.PaidPrincipal + statement.Total.PaidInterest);
        Assert.Equal(Math.Floor(charged.InterestOutstanding / 2), statement.Total.Waived);
        Assert.Equal(d.TotalOutstandingDebt, statement.Seasons.Sum(x => x.Outstanding));
        // Q1: the receivable still reconciles in full, but only principal consumes the credit line.
        Assert.Equal(d.TotalOutstandingDebt, statement.Positions.Sum(x => x.Principal) + statement.Total.ClosingInterest);
        Assert.Equal(d.PrincipalOutstanding, statement.Positions.Sum(x => x.Principal));
        Assert.Equal(exposure.Exposure, statement.Positions.Sum(x => x.Used));
        var position = statement.Positions.Single(x => x.FarmerId == e.FarmerId);
        Assert.Equal(exposure.AvailableCredit, position.Available);
        var bytes = new AgriSage.Infrastructure.Spreadsheets.FinancialWorkbook().Export(statement, false);
        using var workbook = new ClosedXML.Excel.XLWorkbook(new MemoryStream(bytes));
        var sheet = workbook.Worksheet("Hạn mức và dự báo");
        var row = sheet.RowsUsed().Single(r => r.Cell(1).GetString() == position.Customer);
        Assert.Equal(position.Used, row.Cell(3).GetValue<decimal>());
        Assert.Equal(position.Held, row.Cell(4).GetValue<decimal>());
        Assert.Equal(exposure.AvailableCredit, row.Cell(5).GetValue<decimal>());
        var held = position with { Principal = 10_000_000m, Limit = 20_000_000m, Held = 400_000m };
        var export = new AgriSage.Infrastructure.Spreadsheets.FinancialWorkbook()
            .Export(statement with { Positions = [held] }, false);
        using var sample = new ClosedXML.Excel.XLWorkbook(new MemoryStream(export));
        var sampleRow = sample.Worksheet("Hạn mức và dự báo").Row(3);
        Assert.Equal(10_400_000m, sampleRow.Cell(3).GetValue<decimal>());
        Assert.Equal(9_600_000m, sampleRow.Cell(5).GetValue<decimal>());
        Assert.Equal(0m, (held with { Limit = 10_000_000m }).Available);

        // The scenario really has unpaid interest, late interest and an overdue part.
        Assert.True(d.InterestOutstanding > 0 && d.OverdueInterestOutstanding > 0 && d.TotalOverdueDebt > 0,
            $"interest {d.InterestOutstanding}, late {d.OverdueInterestOutstanding}, overdue {d.TotalOverdueDebt}");
        // "Tổng dư nợ" everywhere.
        Assert.All(new[] { owed.OutstandingAmount, customers.CurrentBalance, aging.Total, exposure.Outstanding, groups.Sum(g => g.Outstanding) },
            total => Assert.Equal(d.TotalOutstandingDebt, total));
        Assert.Equal(d.PrincipalOutstanding + exposure.ReservedCredit, exposure.Exposure);
        Assert.Equal(Math.Max(0, exposure.CreditLimit - exposure.Exposure), exposure.AvailableCredit);
        // Its parts, as the card shows them, are the list's unpaid parts.
        Assert.Equal((d.PrincipalOutstanding, d.InterestOutstanding, d.OverdueInterestOutstanding),
            (owed.PrincipalOutstanding, owed.InterestOutstanding, owed.OverdueInterestOutstanding));
        Assert.Equal(d.TotalOutstandingDebt, d.PrincipalOutstanding + d.InterestOutstanding + d.OverdueInterestOutstanding);
        // "Nợ quá hạn" everywhere.
        Assert.All(new[] { late.OutstandingAmount, owed.OverdueAmount, customers.OverdueAmount, aging.Total - aging.NotDue, groups.Sum(g => g.OverdueAmount) },
            total => Assert.Equal(d.TotalOverdueDebt, total));
        // "Khách đang nợ".
        Assert.Equal(d.CustomersWithDebt, customers.Count);
        Assert.Equal(d.CustomersWithDebt, groups.Sum(g => g.CustomersWithDebt));
        // "Thu nợ hôm nay": the card, the overview's collections and the repayment history.
        Assert.Equal(1_500_000m, d.CollectedToday);
        Assert.Equal((d.CollectedToday, d.CollectedToday), (collected.CollectedAmount, repayments.Amount));
        // Each row of the list adds up: goods + interest added = paid + reduced (the waiver included) + still owed.
        Assert.Equal(all.OriginalAmount + all.InterestAmount + all.OverdueInterestAmount, all.TotalPaid + all.ReducedAmount + all.OutstandingAmount);
        Assert.Equal(Math.Floor(charged.InterestOutstanding / 2), all.ReducedAmount);
    }
}
