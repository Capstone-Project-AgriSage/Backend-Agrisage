using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Payments;
using AgriSage.Application.Features.Reports;
using AgriSage.Domain.Features.Debt.Enums;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Returns.Entities;
using AgriSage.Domain.Features.Returns.Enums;
using AgriSage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AgriSage.IntegrationTests.Infrastructure.Debt;

// F3.24 (taking back a repayment recorded by mistake) and F3.25 (the customer's debt statement) on real PostgreSQL.
public sealed class DebtPaymentReversalDatabaseTests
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

    private static Task<PaymentResponse> ReverseAsync(CreditTestDatabase e, Guid id, string reason = "Nhập nhầm số tiền") => Run(e, sp =>
        sp.GetRequiredService<IDebtPaymentReversalService>().ReverseAsync(id, new(reason), Token));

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
    public async Task A_reversed_repayment_disappears_from_every_figure_and_the_debts_open_again()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await e.FulfillAsync(1, Token, withoutSeason: true);
        await e.FulfillAsync(2, Token, withoutSeason: true);
        var kept = await PayAsync(e, 200_000);
        // Clears the first debt and takes 0.7 million off the second.
        var wrong = await PayAsync(e, 1_500_000);
        Assert.Equal((2, 1_300_000m), (wrong.Allocations.Count, wrong.DebtBalanceAfter));
        Assert.Equal(1, await Db(e, db => db.DebtEntries.CountAsync(x => x.Status == DebtEntryStatus.Paid, Token)));

        // The answer was lost and the owner pressed twice: the second call finds the work done.
        var answers = await Task.WhenAll(ReverseAsync(e, wrong.Id), ReverseAsync(e, wrong.Id));

        Assert.All(answers, r => Assert.Equal(("CANCELLED", "Nhập nhầm số tiền", "Owner"), (r.Status, r.ReversalReason, r.ReversedBy)));
        Assert.All(answers, r => Assert.All(r.Allocations, a => Assert.Equal("REVERSED", a.Status)));
        var today = Today(e);
        var account = await Run(e, sp => sp.GetRequiredService<IDebtService>().AccountAsync(e.FarmerId, Token));
        Assert.Equal((2_800_000m, 2), (account.CurrentBalance, account.OpenEntryCount));
        var items = (await Run(e, sp => sp.GetRequiredService<IDebtService>().EntriesAsync(new() { PageSize = 10 }, Token))).Items;
        Assert.All(items, i => Assert.Equal(i.OriginalAmount, i.TotalPaid + i.ReducedAmount + i.OutstandingAmount));
        Assert.Equal(200_000m, items.Sum(i => i.TotalPaid));
        var dashboard = await Run(e, sp => sp.GetRequiredService<IDebtService>().DashboardAsync(Token));
        Assert.Equal((2_800_000m, 200_000m, 200_000m), (dashboard.TotalOutstandingDebt, dashboard.CollectedToday, dashboard.CollectedThisMonth));
        var collections = await Run(e, sp => sp.GetRequiredService<IDebtReportService>().CollectionsAsync(new() { FromDate = today, ToDate = today }, Token));
        Assert.Equal((200_000m, kept.PaymentNumber), (collections.Totals.CollectedAmount, Assert.Single(collections.Receipts!).PaymentNumber));
        var aging = await Run(e, sp => sp.GetRequiredService<IDebtReportService>().AgingAsync(new(), Token));
        Assert.Equal(2_800_000m, aging.Totals.Total);

        await Db(e, async db =>
        {
            var ledger = await db.DebtTransactions.AsNoTracking().ToListAsync(Token);
            Assert.Equal(2, ledger.Count(t => t.TransactionType == DebtTransactionType.Reversal));
            Assert.Equal(4, ledger.Count(t => t.Status == DebtTransactionStatus.Reversed));
            Assert.Equal(2_800_000m, ledger.Sum(t => t.AmountDelta));
            Assert.Equal(2_800_000m, ledger.Where(t => t.Status == DebtTransactionStatus.Posted).Sum(t => t.AmountDelta));
            Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == "PAYMENT_REVERSED" && a.EntityId == wrong.Id, Token));
            return 0;
        });
        // The right amount is then taken as usual.
        Assert.Equal(1_300_000m + 0m, (await PayAsync(e, 1_500_000)).DebtBalanceAfter);
        var statement = await StatementAsync(e, today, today);
        AddsUp(statement);
        Assert.DoesNotContain(statement.Lines, l => l.Reference == wrong.PaymentNumber);
        Assert.Equal((3_000_000m, 1_700_000m, 2), (statement.Totals.Purchases, statement.Totals.Payments, statement.Lines.Count(l => l.Kind == "PAYMENT")));
    }

    [CreditDbFact]
    public async Task A_bank_transfer_taken_back_can_be_entered_again_with_the_same_code()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await e.FulfillAsync(3, Token);
        Task<T> Bank<T>(Func<IBankDebtPaymentService, Task<T>> act) => Run(e, sp => act(sp.GetRequiredService<IBankDebtPaymentService>()));
        BankDebtPaymentRequest Transfer(decimal amount) => new(e.FarmerId, amount, BankTransactionCode: "FT-777");

        var confirmed = await Bank(b => b.RecordAsync(Transfer(800_000), Token));
        await Bank(b => b.ConfirmAsync(confirmed.Id, Token));
        await Assert.ThrowsAsync<ConflictException>(() => Bank(b => b.RecordAsync(Transfer(700_000), Token)));
        await ReverseAsync(e, confirmed.Id, "Chuyển khoản của khách khác");
        var again = await Bank(b => b.RecordAsync(Transfer(700_000), Token));
        Assert.Equal("FT-777", (await Bank(b => b.ConfirmAsync(again.Id, Token))).BankTransactionCode);

        Assert.Equal(2_300_000m, (await Run(e, sp => sp.GetRequiredService<IDebtService>().AccountAsync(e.FarmerId, Token))).CurrentBalance);
        // The audit still says which code the reversed receipt carried.
        var audit = await Db(e, db => db.AuditLogs.AsNoTracking().SingleAsync(a => a.EntityId == confirmed.Id && a.Action == "PAYMENT_REVERSED", Token));
        Assert.Contains("FT-777", audit.OldValues);
    }

    [CreditDbFact]
    public async Task What_happened_after_the_repayment_can_make_a_reversal_impossible_and_nothing_changes()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var order = await e.FulfillAsync(3, Token);
        async Task RefusedAsync(Guid id, string text)
        {
            var before = await Db(e, db => db.DebtAccounts.AsNoTracking().Select(a => a.CurrentBalance).SingleAsync(Token));
            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => ReverseAsync(e, id));
            Assert.Contains(text, error.Message);
            Assert.Equal(before, await Db(e, db => db.DebtAccounts.AsNoTracking().Select(a => a.CurrentBalance).SingleAsync(Token)));
        }

        var pending = await Run(e, sp => sp.GetRequiredService<IBankDebtPaymentService>()
            .RecordAsync(new(e.FarmerId, 100_000, BankTransactionCode: "FT-1"), Token));
        await RefusedAsync(pending.Id, "confirmed repayment");
        await Assert.ThrowsAsync<NotFoundException>(() => ReverseAsync(e, Guid.NewGuid()));

        var paid = await PayAsync(e, 500_000);
        // Goods received back after the repayment.
        e.Clock.UtcNow = e.Clock.UtcNow.AddHours(1);
        await Db(e, async db =>
        {
            var sold = await db.Orders.Include(o => o.Items).SingleAsync(o => o.Id == order.Id, Token);
            var movement = await db.StockMovements.Include(m => m.Items).SingleAsync(m => m.OrderId == order.Id, Token);
            var r = new SalesReturn(sold, "RT-TEST", e.User.UserId!.Value, e.Clock.UtcNow);
            r.AddItem(sold, sold.Items.Single(), 1, 0, e.LotId, "RETURN", originalStockMovementItemId: movement.Items.Single().Id);
            r.Approve(e.User.UserId.Value, e.Clock.UtcNow);
            r.MarkReceived(e.User.UserId.Value, e.Clock.UtcNow);
            db.SalesReturns.Add(r);
            await db.SaveChangesAsync(Token);
            return 0;
        });
        await RefusedAsync(paid.Id, "returned or exchanged");

        // Written off: the owner forgave the rest of a debt this money had reduced.
        await Db(e, db => db.Database.ExecuteSqlRawAsync("UPDATE sales_returns SET received_at = NULL", Token));
        var entry = await Db(e, db => db.DebtEntries.AsNoTracking().Select(x => x.Id).SingleAsync(Token));
        await Run(e, sp => sp.GetRequiredService<IDebtService>().ActionAsync(entry, "CANCEL", "Tri ân", null, null, "TRI_AN", Token));
        await RefusedAsync(paid.Id, "written off");

        e.User.Role = "SALES_STAFF";
        await Assert.ThrowsAsync<ForbiddenException>(() => ReverseAsync(e, paid.Id));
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
