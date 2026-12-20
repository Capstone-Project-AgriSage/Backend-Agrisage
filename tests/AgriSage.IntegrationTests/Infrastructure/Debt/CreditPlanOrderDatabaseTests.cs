using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Credit;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Deliveries;
using AgriSage.Application.Features.Exchanges;
using AgriSage.Application.Features.Orders;
using AgriSage.Application.Features.Payments;
using AgriSage.Application.Features.Returns;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Debt.Enums;
using AgriSage.Domain.Features.Identity.Entities;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Stores.Entities;
using AgriSage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AgriSage.IntegrationTests.Infrastructure.Debt;

// Choosing a credit plan when ordering (2026-12-15): quote → order with consent → one receipt → the debts the quote showed.
// The fixture's clock starts on 5 October 2026 (Vietnam); one unit costs 1,000,000 d and 1,000 units are in stock.
public sealed class CreditPlanOrderDatabaseTests
{
    private const string Proof = "https://cdn.example.com/2026/12/0123456789abcdef0123456789abcdef.jpg";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<T> Run<T>(CreditTestDatabase e, Func<IServiceProvider, Task<T>> act)
    {
        using var s = e.Scope();
        return await act(s.ServiceProvider);
    }

    private static CreditPlanService Plans(CreditTestDatabase e, IServiceProvider sp) => new(sp.GetRequiredService<IAgriSageDbContext>(),
        sp.GetRequiredService<ICreditEligibilityService>(), new(sp.GetRequiredService<IAgriSageDbContext>(), e.User), e.Clock);

    private static Task<CreditPlanQuote> QuoteAsync(CreditTestDatabase e, decimal amount) =>
        Run(e, sp => Plans(e, sp).QuoteAsync(e.FarmerId, amount, Token));

    private static Task<OrderResponse> OrderAsync(CreditTestDatabase e, long quantity, CreditPlanChoice? choice, string fulfillment = "PICKUP",
        string settlement = "CREDIT") =>
        Run(e, sp => sp.GetRequiredService<IOrderService>().CreateAsync(new("REGISTERED", settlement, fulfillment,
            [new(e.StoreProductId, e.PackagingId, quantity)], e.FarmerId,
            DeliveryAddress: fulfillment == "DELIVERY" ? new("Nông dân", "0912345678", "1 Đường Ruộng", "Đồng Tháp") : null, CreditPlan: choice), Token));

    private static Task<OrderResponse> ConfirmAsync(CreditTestDatabase e, OrderResponse o) =>
        Run(e, sp => sp.GetRequiredService<IOrderConfirmationService>().ConfirmAsync(o.Id, Token));

    private static Task<OrderResponse> PickupAsync(CreditTestDatabase e, OrderResponse o, long quantity) =>
        Run(e, sp => sp.GetRequiredService<IOrderPickupService>().PickupAsync(o.Id, new([new(o.Items.Single().Id, [new(e.LotId, quantity)])]), Token));

    private static Task<List<DebtEntry>> DebtsAsync(CreditTestDatabase e, Guid orderId) =>
        Run(e, sp => sp.GetRequiredService<AgriSageDbContext>().DebtEntries.AsNoTracking().Where(x => x.OrderId == orderId)
            .OrderBy(x => x.InstallmentNumber).ToListAsync(Token));

    // (on hand, reserved stock, credit still held)
    private static Task<(long, long, decimal)> HeldAsync(CreditTestDatabase e) => Run(e, async sp =>
    {
        var db = sp.GetRequiredService<AgriSageDbContext>();
        var lot = await db.InventoryLots.AsNoTracking().Include(l => l.Balance).SingleAsync(l => l.Id == e.LotId, Token);
        return (lot.Balance.QuantityOnHand, lot.Balance.QuantityReserved,
            (await db.CreditReservations.AsNoTracking().ToListAsync(Token)).Sum(r => r.RemainingAmount));
    });

    private static async Task<string> RefusedAsync(Func<Task> act) =>
        (await Assert.ThrowsAsync<BusinessRuleException>(act)).Errors!.Single().Value.Single();

    [CreditDbFact]
    public async Task Installment_extensions_use_the_limits_of_the_order_and_keep_the_first_move()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        using var scope = e.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        var policy = new StoreDebtPolicy(e.StoreId);
        policy.ConfigureSchedule(20, 100_000, [2, 3], new(1, 2, 4));
        db.StoreDebtPolicies.Add(policy);
        await db.SaveChangesAsync(Token);
        var quote = await QuoteAsync(e, 3_000_000);
        var order = await OrderAsync(e, 3, new("INSTALLMENTS", 3, true, quote.TermsKey));
        policy.ConfigureSchedule(null, null, null, new());
        await db.SaveChangesAsync(Token);
        await ConfirmAsync(e, order);
        await PickupAsync(e, order, 3);
        var first = (await DebtsAsync(e, order.Id)).First();
        Task<DebtEntryResponse> Move(int months) => Run(e, sp => sp.GetRequiredService<IDebtService>()
            .RescheduleAsync(first.Id, new(months, false, "Mất mùa", "MAT_MUA", Guid.NewGuid()), Token));
        await Assert.ThrowsAsync<BusinessRuleException>(() => Move(2));
        await Move(1);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Move(1));
        Assert.Equal(first.DueDate.AddMonths(1), (await DebtsAsync(e, order.Id)).First().DueDate);
    }

    [CreditDbFact]
    public async Task Schedule_changes_expire_quotes_and_preserve_the_accepted_rules()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var previous = await QuoteAsync(e, 1_000_000m);
        using var scope = e.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        var policy = await db.StoreDebtPolicies.SingleOrDefaultAsync(Token);
        if (policy is null)
        {
            policy = new StoreDebtPolicy(await db.Stores.Select(s => s.Id).SingleAsync(Token));
            db.StoreDebtPolicies.Add(policy);
        }
        policy.ConfigureSchedule(4, 200_000, [3, 6]);
        await db.SaveChangesAsync(Token);
        var quote = await QuoteAsync(e, 1_000_000m);
        Assert.Equal(new DateOnly(2026, 11, 30), quote.Plans[0].Payments.Single().DueDate);
        Assert.Equal([3], quote.Plans.Where(p => p.Available && p.Plan == "INSTALLMENTS").Select(p => p.Installments));
        Assert.Equal("TERMS_CHANGED", await RefusedAsync(() => OrderAsync(e, 1, new("END_OF_MONTH", null, true, previous.TermsKey))));
        var order = await OrderAsync(e, 1, new("END_OF_MONTH", null, true, quote.TermsKey));
        policy.ConfigureSchedule(20, 100_000, [2]);
        await db.SaveChangesAsync(Token);
        var stored = await db.Orders.AsNoTracking().SingleAsync(o => o.Id == order.Id, Token);
        Assert.Equal(4, stored.AcceptedCreditTerms!.Rules.CutoffDay);
    }

    [CreditDbFact]
    public async Task The_quote_lists_every_plan_with_the_figures_of_the_policy()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var quote = await QuoteAsync(e, 10_000_000m);
        Assert.Equal((true, "ELIGIBLE", 1, 1m, 1.5m), (quote.Eligible, quote.ReasonCode, quote.InterestFreeMonths, quote.MonthlyInterestRate, quote.OverdueMonthlyRate));
        Assert.Equal([("END_OF_MONTH", 1, 0m), ("INSTALLMENTS", 2, 50_000m), ("INSTALLMENTS", 3, 100_000m), ("INSTALLMENTS", 6, 250_000m),
            ("INSTALLMENTS", 9, 400_000m), ("INSTALLMENTS", 12, 550_000m)], quote.Plans.Where(p => p.Available).Select(p => (p.Plan, p.Installments, p.TotalInterest)));
        Assert.Equal(("SEASON_END", "NO_OPEN_SEASON"), (quote.Plans[^1].Plan, quote.Plans[^1].UnavailableReason));
        Assert.All(quote.Plans.Where(p => p.Available), p => Assert.Equal((10_000_000m, p.TotalAmount),
            (p.Payments.Sum(x => x.Principal), p.Payments.Sum(x => x.Total))));

        // 250,000 d makes two instalments of at least 100,000, not three.
        Assert.Equal([2], (await QuoteAsync(e, 250_000m)).Plans.Where(p => p is { Available: true, Plan: "INSTALLMENTS" }).Select(p => p.Installments));
        Assert.False((await QuoteAsync(e, 20_000_001m)).Eligible);

        // With an open season its end may be chosen: due 14 April 2027, six months of which the first is free.
        await Run(e, sp => sp.GetRequiredService<ICropSeasonService>().CreateAsync(
            new("DX-2026", "Đông Xuân", new DateOnly(2027, 2, 15), new DateOnly(2027, 3, 15), 30, new DateOnly(2026, 10, 1)), Token));
        var season = (await QuoteAsync(e, 10_000_000m)).Plans[^1];
        Assert.Equal((true, "DX-2026", new DateOnly(2027, 4, 14)), (season.Available, season.Season!.Code, season.Payments.Single().DueDate));
        Assert.Equal(600_000m, season.TotalInterest);
    }

    [CreditDbFact]
    public async Task The_debts_are_exactly_the_payments_the_customer_agreed_to()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var quote = await QuoteAsync(e, 10_000_000m);
        var order = await OrderAsync(e, 10, new("INSTALLMENTS", 6, true, quote.TermsKey));
        var shown = quote.Plans.Single(p => p.Installments == 6).Payments;
        Assert.Equal(("INSTALLMENTS", 6, e.User.UserId!.Value, shown[0].DueDate),
            (order.CreditPlan!.Plan, order.CreditPlan.Installments, order.CreditPlan.AcceptedBy, order.ExpectedDueDate!.Value));
        Assert.Equal(shown, order.CreditPlan.Payments);

        // The owner changes the rates before the goods are received: the order keeps what was accepted.
        await Run(e, async sp =>
        {
            var db = sp.GetRequiredService<AgriSageDbContext>();
            var policy = new StoreDebtPolicy(e.StoreId);
            policy.UpdateInterestRates(0.5m, 1.2m);
            db.StoreDebtPolicies.Add(policy);
            return await db.SaveChangesAsync(Token);
        });
        await ConfirmAsync(e, order);
        var received = await PickupAsync(e, order, 10);
        Assert.Empty(received.CreditPlan!.Payments);
        var debts = await DebtsAsync(e, order.Id);
        Assert.Equal(shown.Select(p => (p.Number, p.DueDate, p.Principal)), debts.Select(d => (d.InstallmentNumber, d.DueDate, d.OriginalAmount)));
        Assert.All(debts, d => Assert.Equal((1m, 1.5m), (d.MonthlyInterestRate!.Value, d.OverdueMonthlyRate!.Value)));
    }

    [CreditDbFact]
    public async Task An_order_needs_consent_to_the_current_terms_and_a_plan_that_fits()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var key = (await QuoteAsync(e, 1_000_000m)).TermsKey;
        Assert.Equal("TERMS_NOT_ACCEPTED", await RefusedAsync(() => OrderAsync(e, 1, new("END_OF_MONTH", null, false, key))));
        Assert.Equal("TERMS_CHANGED", await RefusedAsync(() => OrderAsync(e, 1, new("END_OF_MONTH", null, true, "3-1-1.5"))));
        Assert.Equal("AMOUNT_TOO_SMALL", await RefusedAsync(() => OrderAsync(e, 1, new("INSTALLMENTS", 12, true, key))));
        Assert.Equal("NO_OPEN_SEASON", await RefusedAsync(() => OrderAsync(e, 1, new("SEASON_END", null, true, key))));
        await Assert.ThrowsAsync<BusinessRuleException>(() => OrderAsync(e, 1, new("END_OF_MONTH", null, true, key), settlement: "FULL_PAYMENT"));
        Assert.Equal(0, await Run(e, sp => sp.GetRequiredService<AgriSageDbContext>().Orders.CountAsync(Token)));

        // Clients that do not send a plan yet keep the former single debt without interest, and may receive it in parts.
        var old = await OrderAsync(e, 2, null);
        Assert.Null(old.CreditPlan);
        await ConfirmAsync(e, old);
        Assert.Equal("PARTIALLY_FULFILLED", (await PickupAsync(e, old, 1)).Status);
        Assert.Null(Assert.Single(await DebtsAsync(e, old.Id)).PlanType);
    }

    [CreditDbFact]
    public async Task Taking_part_of_the_goods_at_the_counter_cancels_the_rest_and_frees_stock_and_credit()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var order = await OrderAsync(e, 10, new("INSTALLMENTS", 2, true, (await QuoteAsync(e, 10_000_000m)).TermsKey));
        await ConfirmAsync(e, order);
        Assert.Equal((1000L, 10L, 10_000_000m), await HeldAsync(e));
        var received = await PickupAsync(e, order, 4);
        Assert.Equal(("PARTIALLY_CANCELLED", 4L, 6L, FulfillmentPostingService.ReceivedOnceReason),
            (received.Status, received.Items[0].FulfilledBaseQuantity, received.Items[0].CancelledBaseQuantity, received.CancelReason));
        Assert.Equal((996L, 0L, 0m), await HeldAsync(e));
        Assert.Equal([2_000_000m, 2_000_000m], (await DebtsAsync(e, order.Id)).Select(d => d.OutstandingAmount));
        await Assert.ThrowsAsync<BusinessRuleException>(() => PickupAsync(e, order, 1));
    }

    // Money paid in advance on a credit order covers the goods received; what is left over goes back to the customer.
    [CreditDbFact]
    public async Task A_prepayment_larger_than_the_goods_received_is_refunded()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var order = await OrderAsync(e, 10, new("INSTALLMENTS", 2, true, (await QuoteAsync(e, 10_000_000m)).TermsKey));
        await Run(e, sp => sp.GetRequiredService<IPaymentService>().ReceiveCashAsync(new("ORDER_PAYMENT", 3_000_000m, order.Id), Token));
        await ConfirmAsync(e, order);
        await PickupAsync(e, order, 2);
        Assert.Empty(await DebtsAsync(e, order.Id));
        Assert.Equal((998L, 0L, 0m), await HeldAsync(e));
        Assert.Equal(1_000_000m, await Run(e, sp => sp.GetRequiredService<AgriSageDbContext>().Refunds.Where(r => r.OrderId == order.Id).SumAsync(r => r.Amount, Token)));
    }

    private sealed record Trip(DeliveryService Deliveries, DeliveryAttemptService Attempts, DeliveryPreparationService Preparation);

    private static Task<T> Deliver<T>(CreditTestDatabase e, Func<Trip, Task<T>> act) => Run(e, sp =>
    {
        var db = sp.GetRequiredService<AgriSageDbContext>();
        var locks = sp.GetRequiredService<IRowLockService>();
        var audit = sp.GetRequiredService<AuditTrail>();
        var posting = sp.GetRequiredService<FulfillmentPostingService>();
        var ledger = new OrderPrepaymentLedger(db);
        var sources = new ReturnSources(db);
        var returnQueries = new SalesReturnQueries(db, sources, e.Clock);
        var proofs = new DeliveryProofUrls(new AgriSage.IntegrationTests.Api.FilesHttpTests.FakeStorage());
        var access = new DeliveryAccess(db, e.User);
        var queries = new DeliveryQueries(db);
        var returns = new SalesReturnService(db, locks, e.User, e.Clock, audit, returnQueries, sources, sp.GetRequiredService<IDebtReturnPosting>(),
            new AgriSage.Application.Features.Permissions.PermissionEvaluator(db, e.User));
        var oneTrip = new ExchangeOneTrip(db, locks, e.Clock, audit, returnQueries, returns, sp.GetRequiredService<OrderCanceller>(), proofs);
        return act(new(new(db, access, queries, locks, e.Clock, new NpgsqlErrorClassifier(), audit, ledger, posting),
            new(db, access, queries, proofs, posting, locks, e.Clock, audit, new ExchangeCashHandover(db, locks, audit, proofs), oneTrip),
            new(db, access, locks, e.Clock, audit, queries, null, oneTrip)));
    });

    [CreditDbFact]
    public async Task A_credit_delivery_may_be_retried_but_is_received_once()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var driver = await Run(e, async sp =>
        {
            var db = sp.GetRequiredService<AgriSageDbContext>();
            var role = new Role(RoleCode.DeliveryStaff, "Delivery");
            var user = new User(role.Id, "Tài xế", "hash", "driver@example.test", null);
            db.AddRange(role, user, new StoreMember(e.StoreId, user.Id));
            await db.SaveChangesAsync(Token);
            return user.Id;
        });
        var order = await OrderAsync(e, 10, new("INSTALLMENTS", 3, true, (await QuoteAsync(e, 10_000_000m)).TermsKey), "DELIVERY");
        await ConfirmAsync(e, order);
        var item = order.Items.Single().Id;

        // The one note carries the whole order.
        await Assert.ThrowsAsync<BusinessRuleException>(() => Deliver(e, t => t.Deliveries.CreateAsync(new(order.Id, [new(item, 6)]), Token)));
        var note = await Deliver(e, t => t.Deliveries.CreateAsync(new(order.Id, [new(item, 10)]), Token));
        await Deliver(e, t => t.Deliveries.AssignAsync(note.Id, new(driver), Token));
        var lot = note.Items.Single().Allocations.Single().Id;

        // Nobody home: no debt, the hold stays, and the same note goes out again.
        await Deliver(e, t => t.Deliveries.DispatchAsync(note.Id, Token));
        var first = await Deliver(e, t => t.Attempts.StartAsync(note.Id, new(), Token));
        await Deliver(e, t => t.Attempts.CompleteAsync(note.Id, first.Id, new([], FailureReasonCode: "CUSTOMER_ABSENT"), Token));
        Assert.Empty(await DebtsAsync(e, order.Id));
        Assert.Equal((990L, 0L, 10_000_000m), await HeldAsync(e));

        // The second trip, two days later: the customer takes 7 of 10.
        e.Clock.UtcNow = e.Clock.UtcNow.AddDays(2);
        await Deliver(e, t => t.Deliveries.DispatchAsync(note.Id, Token));
        var second = await Deliver(e, t => t.Attempts.StartAsync(note.Id, new(), Token));
        await Deliver(e, t => t.Attempts.CompleteAsync(note.Id, second.Id,
            new([new(lot, 7)], "Nông dân", Proof, FailureReasonCode: "OTHER"), Token));
        var day = BusinessCalendar.Today(e.Clock.UtcNow);
        var debts = await DebtsAsync(e, order.Id);
        Assert.Equal([(day.AddMonths(1), 2_333_333m), (day.AddMonths(2), 2_333_333m), (day.AddMonths(3), 2_333_334m)], debts.Select(d => (d.DueDate, d.OriginalAmount)));
        var after = await Run(e, sp => sp.GetRequiredService<OrderQueries>().GetAsync(order.Id, Token));
        Assert.Equal(("PARTIALLY_CANCELLED", 3L), (after.Status, after.Items[0].CancelledBaseQuantity));
        Assert.Equal((990L, 0L, 0m), await HeldAsync(e));

        // No third trip: the driver brings the rest back, and it is free stock again.
        await Assert.ThrowsAsync<BusinessRuleException>(() => Deliver(e, t => t.Deliveries.DispatchAsync(note.Id, Token)));
        var closed = await Deliver(e, t => t.Preparation.ReceiveRemainderAsync(note.Id, new("Khách chỉ nhận 7", true), Token));
        Assert.Equal("DELIVERED", closed.Status);
        Assert.Equal((993L, 0L, 0m), await HeldAsync(e));
        Assert.Equal(3, (await DebtsAsync(e, order.Id)).Count);
        Assert.Equal("PARTIALLY_CANCELLED", (await Run(e, sp => sp.GetRequiredService<OrderQueries>().GetAsync(order.Id, Token))).Status);
    }
}
