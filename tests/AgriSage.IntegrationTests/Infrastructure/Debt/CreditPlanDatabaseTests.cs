using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Credit;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Orders;
using AgriSage.Application.Features.Payments;
using AgriSage.Domain.Features.Debt;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Debt.Enums;
using AgriSage.Domain.Features.Returns.Entities;
using AgriSage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace AgriSage.IntegrationTests.Infrastructure.Debt;

// The credit plans of 2026-12-15 against real PostgreSQL: goods received → debts per payment → daily interest → repayment.
// The fixture's clock starts on 5 October 2026 (Vietnam); one unit costs 1,000,000 d.
public sealed class CreditPlanDatabaseTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly DateOnly Received = new(2026, 10, 5);
    private static readonly CreditTerms Six = CreditTerms.InInstallments(6, 1, 1m, 1.5m);
    private static readonly CreateCropSeasonRequest DongXuan =
        new("DX-2026", "Đông Xuân 2026–2027", new DateOnly(2027, 2, 15), new DateOnly(2027, 3, 15), 30, new DateOnly(2026, 10, 1));

    private static async Task<T> Run<T>(CreditTestDatabase e, Func<IServiceProvider, Task<T>> act)
    {
        using var s = e.Scope();
        return await act(s.ServiceProvider);
    }

    private static void On(CreditTestDatabase e, DateOnly day) => e.Clock.UtcNow = BusinessCalendar.StartOfDay(day).AddHours(9);

    private static async Task<OrderResponse> ReceiveAsync(CreditTestDatabase e, CreditTerms terms, long quantity, decimal prepaid = 0)
    {
        var order = await e.OrderAsync(quantity, Token);
        using (var s = e.Scope())
        {
            var db = s.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            (await db.Orders.SingleAsync(o => o.Id == order.Id, Token)).AcceptCreditTerms(terms, e.FarmerUserId, e.Clock.UtcNow);
            await db.SaveChangesAsync(Token);
        }

        if (prepaid > 0) await Run(e, sp => sp.GetRequiredService<IPaymentService>().ReceiveCashAsync(new("ORDER_PAYMENT", prepaid, order.Id), Token));
        await Run(e, sp => sp.GetRequiredService<IOrderConfirmationService>().ConfirmAsync(order.Id, Token));
        return await Run(e, sp => sp.GetRequiredService<IOrderPickupService>().PickupAsync(order.Id,
            new([new(order.Items.Single().Id, [new(e.LotId, quantity)])]), Token));
    }

    private static async Task JobAsync(CreditTestDatabase e)
    {
        foreach (var account in await Run(e, sp => sp.GetRequiredService<DebtInterestJob>().DueAccountsAsync(Token)))
        {
            using var s = e.Scope();
            await s.ServiceProvider.GetRequiredService<DebtInterestJob>().AccrueAsync(account, Token);
        }
    }

    private static Task PayAsync(CreditTestDatabase e, decimal amount) => Run(e, sp => sp.GetRequiredService<IPaymentService>()
        .ReceiveCashAsync(new("DEBT_REPAYMENT", amount, FarmerProfileId: e.FarmerId), Token));

    // Principal + interest = owed on every debt, the account, the ledger and the dashboard.
    private static async Task<List<DebtEntry>> BalancedAsync(CreditTestDatabase e)
    {
        using var s = e.Scope();
        var db = s.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        var entries = await db.DebtEntries.AsNoTracking().Include(x => x.Actions).OrderBy(x => x.InstallmentNumber).ToListAsync(Token);
        var ledger = await db.DebtTransactions.AsNoTracking().ToListAsync(Token);
        foreach (var x in entries)
        {
            var lines = ledger.Where(t => t.DebtEntryId == x.Id).ToList();
            Assert.Equal((x.OutstandingAmount, x.InterestOutstanding, x.OverdueInterestOutstanding),
                (lines.Sum(t => t.AmountDelta), lines.Sum(t => t.InterestDelta), lines.Sum(t => t.OverdueInterestDelta)));
        }

        var balance = await db.DebtAccounts.Where(a => a.Id == e.AccountId).Select(a => a.CurrentBalance).SingleAsync(Token);
        Assert.Equal(balance, entries.Sum(x => x.OutstandingAmount));
        var dashboard = await s.ServiceProvider.GetRequiredService<IDebtService>().DashboardAsync(Token);
        Assert.Equal((balance, balance), (dashboard.TotalOutstandingDebt,
            dashboard.PrincipalOutstanding + dashboard.InterestOutstanding + dashboard.OverdueInterestOutstanding));
        var check = await s.ServiceProvider.GetRequiredService<ICreditEligibilityService>().CheckAsync(e.FarmerId, 1m, Token);
        Assert.Equal(Math.Max(0m, check.CreditLimit - entries.Sum(x => x.PrincipalOutstanding) - check.ReservedCredit), check.AvailableCredit);
        return entries;
    }

    [CreditDbFact]
    public async Task Owner_preference_is_versioned_audited_expires_and_preserves_accepted_terms()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        Task<CreditOffer> Offer() => Run(e, sp => CreditPlans.OfferAsync(sp.GetRequiredService<AgriSageDbContext>(),
            e.StoreId, e.FarmerId, BusinessCalendar.Today(e.Clock.UtcNow), Token));
        var updatedTier = await Run(e, sp => sp.GetRequiredService<ICustomerCreditService>().UpdateTierAsync(e.TierId,
            new("Standard", 20_000_000, 30, Restrictions: new([3, 6], 0, true), Reason: "Season terms"), Token));
        Assert.Equal([3, 6], updatedTier.Restrictions!.Months);
        using (var setup = e.Scope())
        {
            var setupDb = setup.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var policy = new StoreDebtPolicy(e.StoreId);
            policy.SetDefaultFreeMonths(0);
            setupDb.StoreDebtPolicies.Add(policy);
            await setupDb.SaveChangesAsync(Token);
        }
        var original = await Offer();
        Assert.Equal([3, 6], original.Rules.Counts());
        Assert.Equal(0, original.InterestFreeMonths);
        var profile = await Run(e, sp => sp.GetRequiredService<ICustomerCreditService>().GetAsync(e.FarmerId, Token));
        var request = new CustomerCreditLimitRequest(profile.CreditLimit, "Season discount",
            Preference: new(0m, 3, Received), Version: profile.Version);
        Task<CreditSummaryResponse> Save() => Run(e, sp => sp.GetRequiredService<ICustomerCreditService>().LimitAsync(e.FarmerId, request, Token));
        e.User.Role = "SALES_STAFF";
        await Assert.ThrowsAsync<ForbiddenException>(Save);
        e.User.Role = "STORE_OWNER";
        Assert.Equal(request.Preference, (await Save()).Preference);
        await Assert.ThrowsAsync<ConflictException>(Save);
        var offer = await Offer();
        Assert.Equal(0m, offer.MonthlyRate);
        Assert.Equal([3], offer.Rules.Counts());
        var order = await ReceiveAsync(e, offer.Terms(CreditPlanType.Installments, 3), 3);
        On(e, Received.AddDays(1));
        Assert.Equal(original.TermsKey, (await Offer()).TermsKey);
        using var scope = e.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == "CREDIT_PREFERENCE_CHANGED", Token));
        Assert.All(await db.DebtEntries.Where(x => x.OrderId == order.Id).ToListAsync(Token), x => Assert.Equal(0m, x.MonthlyInterestRate));
    }

    [CreditDbFact]
    public async Task Six_instalments_are_created_on_receipt_and_paid_on_time_for_250000_interest()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var order = await ReceiveAsync(e, Six, 10);
        var entries = await BalancedAsync(e);
        var schedule = CreditInterest.Schedule(Six, 10_000_000m, Received);
        Assert.Equal(schedule.Select(p => (p.Number, p.DueDate, p.Principal)),
            entries.Select(x => (x.InstallmentNumber, x.DueDate, x.OriginalAmount)));
        Assert.All(entries, x => Assert.Equal((order.Id, Received, 6, (Guid?)null), (x.OrderId, x.ReceivedOn, x.InstallmentCount, x.OriginCropSeasonId)));
        Assert.Equal(6, entries.Select(x => x.EntryNumber).Distinct().Count());

        for (var n = 1; n <= 6; n++)
        {
            var listed = (await Run(e, sp => sp.GetRequiredService<IDebtService>().EntriesAsync(new() { PageSize = 100 }, Token))).Items
                .OrderBy(x => x.Interest!.InstallmentNumber).ToList();
            Assert.Equal(schedule.Where(p => p.Number >= n).Select(p => p.Total),
                listed.Where(x => x.OutstandingAmount > 0).Select(x => x.OutstandingAmount + x.Interest!.UpcomingInterest));
            On(e, Received.AddMonths(n));
            await JobAsync(e);
            await PayAsync(e, (await BalancedAsync(e))[n - 1].OutstandingAmount);
            Assert.Equal(DebtEntryStatus.Paid, (await BalancedAsync(e))[n - 1].Status);
        }

        var done = await BalancedAsync(e);
        Assert.Equal([0m, 50_000m, 50_000m, 50_000m, 50_000m, 50_000m], done.Select(x => x.InterestAmount));
        Assert.Equal((250_000m, 0m, 0m), (done.Sum(x => x.InterestAmount), done.Sum(x => x.OverdueInterestAmount), done.Sum(x => x.OutstandingAmount)));
        Assert.Empty(await Run(e, sp => sp.GetRequiredService<DebtInterestJob>().DueAccountsAsync(Token)));
    }

    [CreditDbFact]
    public async Task Missed_days_repeated_and_concurrent_runs_post_the_same_interest_once()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await ReceiveAsync(e, Six, 10);
        // Every day for ten days after the first due date, then the worker is down until the 30th day; two workers then run together.
        for (var day = 0; day <= 10; day++) { On(e, new DateOnly(2026, 11, 5).AddDays(day)); await JobAsync(e); await JobAsync(e); }
        On(e, new DateOnly(2026, 12, 5));
        await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            using var s = e.Scope();
            await s.ServiceProvider.GetRequiredService<DebtInterestJob>().AccrueAsync(e.AccountId, Token);
        }));

        var entries = await BalancedAsync(e);
        Assert.Equal((25_000m, 50_000m, 10_075_000m),
            (entries.Sum(x => x.OverdueInterestAmount), entries.Sum(x => x.InterestAmount), entries.Sum(x => x.OutstandingAmount)));
    }

    // No job ran at all: the payment itself brings the interest up to date before it is split.
    [CreditDbFact]
    public async Task A_payment_updates_the_interest_first_then_takes_interest_before_principal_and_the_earliest_payment_first()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await ReceiveAsync(e, Six, 10);
        On(e, new DateOnly(2026, 12, 5));
        await PayAsync(e, 2_000_000m);
        var entries = await BalancedAsync(e);
        // Payment 1: 1,666,666 + 25,000 late interest. The other 308,334 take 50,000 interest, then principal of payment 2.
        Assert.Equal((0m, DebtEntryStatus.Paid), (entries[0].OutstandingAmount, entries[0].Status));
        Assert.Equal((1_408_332m, 0m), (entries[1].PrincipalOutstanding, entries[1].InterestOutstanding));
        var detail = await Run(e, sp => sp.GetRequiredService<IDebtService>().EntryAsync(entries[1].Id, Token));
        Assert.Equal(("INSTALLMENTS", 2, 6, 1_408_332m, 50_000m), (detail.Interest!.PlanType, detail.Interest.InstallmentNumber,
            detail.Interest.InstallmentCount, detail.Interest.PrincipalOutstanding, detail.Interest.InterestAmount));
        Assert.Equal(detail.OriginalAmount + detail.Interest.InterestAmount + detail.Interest.OverdueInterestAmount,
            detail.TotalPaid + detail.ReducedAmount + detail.OutstandingAmount);
        // The list's totals split the same money, so its footer and the debt cards agree with the rows.
        var all = await Run(e, sp => sp.GetRequiredService<IDebtService>().EntriesSummaryAsync(new DebtEntryListRequest(), Token));
        Assert.Equal((entries.Sum(x => x.InterestAmount), entries.Sum(x => x.OverdueInterestAmount), entries.Sum(x => x.PrincipalOutstanding)),
            (all.InterestAmount, all.OverdueInterestAmount, all.PrincipalOutstanding));
        Assert.Equal(all.OriginalAmount + all.InterestAmount + all.OverdueInterestAmount,
            all.TotalPaid + all.ReducedAmount + all.OutstandingAmount);
        Assert.Equal(all.OutstandingAmount, all.PrincipalOutstanding + all.InterestOutstanding + all.OverdueInterestOutstanding);
    }

    [CreditDbFact]
    public async Task A_prepayment_reduces_the_debt_and_a_second_posting_of_the_same_goods_adds_nothing()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var order = await ReceiveAsync(e, CreditTerms.InInstallments(2, 1, 1m, 1.5m), 10, prepaid: 4_000_000m);
        var entries = await BalancedAsync(e);
        Assert.Equal([(7_000_000m, 4_000_000m, 3_000_000m), (3_000_000m, 0m, 3_000_000m)],
            entries.Select(x => (x.FulfillmentValue, x.PrepaymentAppliedAmount, x.OriginalAmount)));
        using (var s = e.Scope())
        {
            var db = s.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var tracked = await db.Orders.Include(o => o.Items).SingleAsync(o => o.Id == order.Id, Token);
            await using var tx = await db.BeginTransactionAsync(Token);
            await s.ServiceProvider.GetRequiredService<IFulfillmentFinancialPosting>().PostAsync(new(tracked,
                [new(tracked.Items.Single().Id, 10, 10_000_000)], FulfillmentSource.Pickup, null, null,
                entries[0].SourceStockMovementId!.Value, e.User.UserId!.Value, e.Clock.UtcNow), Token);
            await db.SaveChangesAsync(Token);
            await tx.CommitAsync(Token);
            Assert.Equal(0m, (await db.CreditReservations.AsNoTracking().SingleAsync(Token)).RemainingAmount);
        }

        Assert.Equal(2, (await BalancedAsync(e)).Count);
    }

    [CreditDbFact]
    public async Task Overdue_debt_blocks_new_credit_until_it_is_paid_or_disputed()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await e.SetOverdueCreditBlockDaysAsync(0, Token);
        await ReceiveAsync(e, Six, 6);
        Task<CreditEligibilityResponse> Check() => Run(e, sp => sp.GetRequiredService<ICreditEligibilityService>().CheckAsync(e.FarmerId, 1_000_000m, Token));
        On(e, new DateOnly(2026, 11, 5));
        Assert.True((await Check()).Eligible);
        On(e, new DateOnly(2026, 11, 6));
        var refused = await Check();
        Assert.Equal((false, "OVERDUE_DEBT", 1_000_000m), (refused.Eligible, refused.ReasonCode, refused.OverdueAmount));
        await Assert.ThrowsAsync<BusinessRuleException>(() => e.OrderAsync(1, Token));
        // Paying now is still possible.
        await Run(e, sp => sp.GetRequiredService<IOrderService>().CreateAsync(
            new("REGISTERED", "FULL_PAYMENT", "PICKUP", [new(e.StoreProductId, e.PackagingId, 1)], e.FarmerId), Token));

        var late = (await BalancedAsync(e))[0];
        await Run(e, sp => sp.GetRequiredService<IDebtService>().ActionAsync(late.Id, "DISPUTE", "Sai số lượng", null, null, Token));
        Assert.True((await Check()).Eligible);
        await Run(e, sp => sp.GetRequiredService<IDebtService>().ActionAsync(late.Id, "KEEP", "Đã kiểm tra", null, null, Token));
        Assert.False((await Check()).Eligible);
        // All of the overdue part, its interest included: one day of 1,000,000 at 1.5 % a month is 500.
        await PayAsync(e, 1_000_000m);
        Assert.False((await Check()).Eligible);
        Assert.Equal(500m, (await BalancedAsync(e))[0].OutstandingAmount);
        await PayAsync(e, 500m);
        Assert.True((await Check()).Eligible);
    }

    [CreditDbFact]
    public async Task Season_end_follows_the_season_and_the_other_plans_do_not()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var season = await Run(e, sp => sp.GetRequiredService<ICropSeasonService>().CreateAsync(DongXuan, Token));
        var ended = await ReceiveAsync(e, CreditTerms.SeasonEnd(1, 1m, 1.5m), 4);
        var monthly = await ReceiveAsync(e, CreditTerms.EndOfMonth(1, 1.5m), 3);
        var entries = await BalancedAsync(e);
        var seasonal = entries.Single(x => x.OrderId == ended.Id);
        var month = entries.Single(x => x.OrderId == monthly.Id);
        Assert.Equal((new DateOnly(2027, 4, 14), season.Id, CreditPlanType.SeasonEnd), (seasonal.DueDate, seasonal.CollectionCropSeasonId!.Value, seasonal.PlanType!.Value));
        Assert.Equal((new DateOnly(2026, 10, 31), (Guid?)null, CreditPlanType.EndOfMonth), (month.DueDate, month.CollectionCropSeasonId, month.PlanType!.Value));
        await Assert.ThrowsAsync<BusinessRuleException>(() => Run(e, sp => sp.GetRequiredService<IDebtRolloverService>()
            .RolloverAsync(month.Id, new("MAT_MUA", "Mất mùa", season.Id), Token)));
        // The owner may still move its date, and the days before the change keep their own interest.
        On(e, new DateOnly(2026, 11, 10));
        await Run(e, sp => sp.GetRequiredService<IDebtService>().ActionAsync(month.Id, "CHANGE_DUE_DATE", "Khách xin thêm", null,
            new DateOnly(2026, 11, 30), "KHO_KHAN", Token));
        On(e, new DateOnly(2026, 11, 30));
        await JobAsync(e);
        Assert.Equal(15_000m, (await BalancedAsync(e)).Single(x => x.Id == month.Id).OverdueInterestAmount);
    }

    [CreditDbFact]
    public async Task Season_extensions_preview_keeps_accrued_interest_and_free_periods_across_rollovers()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var season = await Run(e, sp => sp.GetRequiredService<ICropSeasonService>().CreateAsync(DongXuan, Token));
        await ReceiveAsync(e, CreditTerms.SeasonEnd(1, 1m, 1.5m), 2);
        On(e, new DateOnly(2027, 1, 6));
        var due = season.PaymentDueDate.AddDays(15);
        var quote = await Run(e, sp => sp.GetRequiredService<ICropSeasonService>().ExtensionPreviewAsync(season.Id, due, false, Token));
        Assert.True(quote.AccruedInterest > 0);
        Assert.Equal(quote.UpcomingBefore, quote.UpcomingAfter);
        await Run(e, sp => sp.GetRequiredService<ICropSeasonService>().UpdateAsync(season.Id,
            new(season.Name, season.HarvestStart, season.HarvestEnd, season.GraceDays + 15, season.Version,
                ApplyNewDueDateToCollectingDebts: true, Reason: "Mưa kéo dài", ReasonCode: "MAT_MUA",
                ChargeInterest: false, Review: quote), Token));
        var entry = Assert.Single(await BalancedAsync(e));
        Assert.Equal((due, quote.Outstanding), (entry.DueDate, entry.OutstandingAmount));
        var next = await Run(e, sp => sp.GetRequiredService<ICropSeasonService>().CreateAsync(
            new("HT-2027", "Hè Thu 2027", new DateOnly(2027, 6, 15), new DateOnly(2027, 7, 15), 30), Token));
        var move = new CropSeasonRolloverRequest("MAT_MUA", "Mưa kéo dài", next.Id, DryRun: true,
            OverrideExtensionLimit: true, ChargeInterest: false);
        Task<CropSeasonRolloverResponse> Move(CropSeasonRolloverRequest request) => Run(e, sp =>
            sp.GetRequiredService<IDebtRolloverService>().RolloverSeasonAsync(season.Id, request, Token));
        var dry = Assert.Single((await Move(move)).RolledOver).Review!;
        var single = await Run(e, sp => sp.GetRequiredService<IDebtRolloverService>().PreviewAsync(entry.Id,
            new(false, Rollover: true, TargetCropSeasonId: next.Id), Token));
        Assert.Equal(single, dry);
        Assert.Equal(quote.UpcomingBefore, dry.UpcomingAfter);
        await Move(move with { DryRun = false, Reviews = new Dictionary<Guid, DebtExtensionQuote> { [entry.Id] = dry } });
        var moved = Assert.Single(await BalancedAsync(e));
        Assert.Equal(season.Id, moved.OriginCropSeasonId);
        Assert.Equal(next.Id, moved.CollectionCropSeasonId);
        Assert.Equal(quote.Outstanding, moved.OutstandingAmount);
        Assert.Equal(season.PaymentDueDate, moved.OriginalDueDate);
    }

    [CreditDbFact]
    public async Task Goods_received_after_the_season_is_due_are_paid_at_the_end_of_the_month()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await Run(e, sp => sp.GetRequiredService<ICropSeasonService>().CreateAsync(DongXuan, Token));
        var order = await e.OrderAsync(2, Token);
        using (var s = e.Scope())
        {
            var db = s.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            (await db.Orders.SingleAsync(o => o.Id == order.Id, Token)).AcceptCreditTerms(CreditTerms.SeasonEnd(1, 1m, 1.5m), e.FarmerUserId, e.Clock.UtcNow);
            await db.SaveChangesAsync(Token);
        }

        await Run(e, sp => sp.GetRequiredService<IOrderConfirmationService>().ConfirmAsync(order.Id, Token));
        On(e, new DateOnly(2027, 4, 22));
        await Run(e, sp => sp.GetRequiredService<IOrderPickupService>().PickupAsync(order.Id, new([new(order.Items.Single().Id, [new(e.LotId, 2)])]), Token));
        var entry = Assert.Single(await BalancedAsync(e));
        Assert.Equal((CreditPlanType.EndOfMonth, new DateOnly(2027, 5, 31), (Guid?)null), (entry.PlanType!.Value, entry.DueDate, entry.OriginCropSeasonId));
    }

    [CreditDbFact]
    public async Task Returns_across_plans_never_reduce_posted_interest_or_more_than_unpaid_principal()
    {
        foreach (var terms in new[] { Six, CreditTerms.EndOfMonth(1, 1.5m), CreditTerms.SeasonEnd(1, 1m, 1.5m) })
        foreach (var scenario in new[] { "partial", "full", "part-paid", "settled", "late" })
        {
            await using var e = await CreditTestDatabase.StartAsync(Token);
            await Run(e, sp => sp.GetRequiredService<ICropSeasonService>().CreateAsync(DongXuan, Token));
            var order = await ReceiveAsync(e, terms, 10);
            if (scenario == "part-paid") await PayAsync(e, 8_000_000m);
            if (scenario == "settled") await PayAsync(e, 10_000_000m);
            if (scenario == "late")
            {
                On(e, (await BalancedAsync(e)).Min(x => x.DueDate).AddDays(5));
                await JobAsync(e);
            }
            var before = await BalancedAsync(e);
            var quantity = scenario == "full" ? 10 : 3;
            var reduction = Math.Min(quantity * 1_000_000m, before.Sum(x => x.PrincipalOutstanding));
            await ReturnAsync(e, order.Id, quantity, reduction);
            var after = await BalancedAsync(e);
            Assert.Equal(before.Sum(x => x.OutstandingAmount) - reduction, after.Sum(x => x.OutstandingAmount));
            Assert.Equal(before.Sum(x => x.InterestOutstanding + x.OverdueInterestOutstanding),
                after.Sum(x => x.InterestOutstanding + x.OverdueInterestOutstanding));
            Assert.All(after, x => Assert.True(x.PrincipalOutstanding >= 0));
        }
    }

    private static async Task ReturnAsync(CreditTestDatabase e, Guid orderId, int quantity, decimal principal)
    {
        using (var s = e.Scope())
        {
            var db = s.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var order = await db.Orders.Include(o => o.Items).SingleAsync(o => o.Id == orderId, Token);
            var movement = await db.StockMovements.Include(m => m.Items).SingleAsync(m => m.OrderId == order.Id, Token);
            var r = new SalesReturn(order, "RT-TEST", e.User.UserId!.Value, e.Clock.UtcNow);
            r.AddItem(order, order.Items.Single(), quantity, 0, e.LotId, "RETURN", originalStockMovementItemId: movement.Items.Single().Id);
            r.Approve(e.User.UserId.Value, e.Clock.UtcNow);
            r.MarkReceived(e.User.UserId.Value, e.Clock.UtcNow);
            db.SalesReturns.Add(r);
            await db.SaveChangesAsync(Token);
            await using var tx = await db.BeginTransactionAsync(Token);
            Assert.Equal(principal, await s.ServiceProvider.GetRequiredService<IDebtReturnPosting>()
                .ApplyReturnAsync(order.Id, r.Id, r.TotalReturnAmount, e.User.UserId.Value, movement.Id, Token));
            await db.SaveChangesAsync(Token);
            await tx.CommitAsync(Token);
        }

    }

    [CreditDbFact]
    public async Task Returned_goods_take_off_principal_and_the_rest_is_left_for_a_refund()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var response = await ReceiveAsync(e, Six, 10);
        On(e, new DateOnly(2026, 12, 5));
        await PayAsync(e, 8_000_000m);
        var owed = (await BalancedAsync(e)).Sum(x => x.OutstandingAmount);
        var principal = (await BalancedAsync(e)).Sum(x => x.PrincipalOutstanding);
        Assert.Equal((2_075_000m, 2_075_000m), (owed, principal));
        On(e, new DateOnly(2027, 1, 6));
        await JobAsync(e);
        var interest = (await BalancedAsync(e)).Sum(x => x.InterestOutstanding);
        Assert.True(interest > 0);

        using (var s = e.Scope())
        {
            var db = s.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var order = await db.Orders.Include(o => o.Items).SingleAsync(o => o.Id == response.Id, Token);
            var movement = await db.StockMovements.Include(m => m.Items).SingleAsync(m => m.OrderId == order.Id, Token);
            var r = new SalesReturn(order, "RT-TEST", e.User.UserId!.Value, e.Clock.UtcNow);
            r.AddItem(order, order.Items.Single(), 3, 0, e.LotId, "RETURN", originalStockMovementItemId: movement.Items.Single().Id);
            r.Approve(e.User.UserId.Value, e.Clock.UtcNow);
            r.MarkReceived(e.User.UserId.Value, e.Clock.UtcNow);
            db.SalesReturns.Add(r);
            await db.SaveChangesAsync(Token);
            await using var tx = await db.BeginTransactionAsync(Token);
            Assert.Equal(principal, await s.ServiceProvider.GetRequiredService<IDebtReturnPosting>()
                .ApplyReturnAsync(order.Id, r.Id, r.TotalReturnAmount, e.User.UserId.Value, movement.Id, Token));
            await db.SaveChangesAsync(Token);
            await tx.CommitAsync(Token);
        }

        var left = await BalancedAsync(e);
        Assert.Equal((0m, interest), (left.Sum(x => x.PrincipalOutstanding), left.Sum(x => x.OutstandingAmount)));
    }

    [CreditDbFact]
    public async Task The_database_refuses_fractions_of_a_dong_in_the_new_money_columns()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await ReceiveAsync(e, Six, 10);
        using var s = e.Scope();
        var db = s.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        foreach (var sql in new[]
        {
            "UPDATE debt_entries SET interest_amount = 0.5", "UPDATE debt_entries SET overdue_interest_amount = 0.5",
            "UPDATE debt_transactions SET interest_delta = 0.5", "UPDATE debt_entries SET original_amount = original_amount + 0.5",
        })
            Assert.Equal("23514", (await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(sql, Token))).SqlState);
        await db.Database.ExecuteSqlRawAsync("UPDATE debt_entries SET overdue_interest_exact = 0.123456", Token);
    }
}
