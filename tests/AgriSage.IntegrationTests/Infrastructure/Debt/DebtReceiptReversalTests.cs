using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Payments;
using AgriSage.Domain.Features.Debt.Enums;
using AgriSage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AgriSage.IntegrationTests.Infrastructure.Debt;

public sealed class DebtReceiptReversalTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<PaymentResponse> Receive(CreditTestDatabase e, decimal amount, long? version = null)
    {
        using var scope = e.Scope();
        return await scope.ServiceProvider.GetRequiredService<IPaymentService>().ReceiveCashAsync(
            new("DEBT_REPAYMENT", amount, FarmerProfileId: e.FarmerId, ExpectedVersion: version, OperationKey: Guid.NewGuid()), Token);
    }

    private static async Task<ReverseDebtReceiptPreview> Preview(CreditTestDatabase e, Guid id)
    {
        using var scope = e.Scope();
        return await scope.ServiceProvider.GetRequiredService<DebtReceiptReversals>().PreviewAsync(id, Token);
    }

    private static async Task<PaymentResponse> Reverse(CreditTestDatabase e, Guid id, ReverseDebtReceiptRequest request)
    {
        using var scope = e.Scope();
        return await scope.ServiceProvider.GetRequiredService<DebtReceiptReversals>().ReverseAsync(id, request, Token);
    }

    [CreditDbFact]
    public async Task Correcting_one_million_to_seven_hundred_thousand_preserves_the_original_and_net_receivable()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await e.FulfillAsync(5, Token);
        e.Clock.UtcNow = e.Clock.UtcNow.AddMinutes(2);
        var wrong = await Receive(e, 1_000_000m);
        var preview = await Preview(e, wrong.Id);
        Assert.Equal((4_000_000m, 5_000_000m), (preview.Before, preview.After));
        await Reverse(e, wrong.Id, new("Sai số tiền", preview.AccountVersion, Guid.NewGuid()));
        e.Clock.UtcNow = e.Clock.UtcNow.AddMinutes(2);
        var replacement = await Receive(e, 700_000m);
        Assert.NotEqual(wrong.Id, replacement.Id);
        using var scope = e.Scope();
        var service = scope.ServiceProvider.GetRequiredService<IDebtService>();
        var account = await service.AccountAsync(e.FarmerId, Token);
        var dashboard = await service.DashboardAsync(Token);
        Assert.Equal(4_300_000m, account.CurrentBalance);
        Assert.Equal(account.CurrentBalance, dashboard.TotalOutstandingDebt);
        Assert.Equal(700_000m, dashboard.CollectedToday);
        Assert.NotNull((await Preview(e, wrong.Id)).BlockedReason);
    }

    [CreditDbFact]
    public async Task Two_collectors_with_distinct_keys_and_same_snapshot_post_once_even_for_small_receipt()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await e.FulfillAsync(5, Token);
        using var read = e.Scope();
        var p = await read.ServiceProvider.GetRequiredService<IDebtService>().PreviewAsync(e.FarmerId, 200_000, Token);
        Assert.Equal(5_000_000, p.PrincipalBefore);
        Assert.Equal(200_000, p.ToPrincipal);
        async Task<bool> TryReceive()
        {
            try { await Receive(e, 200_000, p.AccountVersion); return true; }
            catch (ConflictException) { return false; }
        }
        Assert.Single(await Task.WhenAll(TryReceive(), TryReceive()), ok => ok);
        using var verify = e.Scope();
        var db = verify.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        Assert.Equal(4_800_000, (await db.DebtAccounts.SingleAsync(Token)).CurrentBalance);
        Assert.Single(await db.DebtTransactions.Where(t => t.TransactionType == DebtTransactionType.Payment).ToListAsync(Token));
    }

    [CreditDbFact]
    public async Task Full_reversal_restores_many_entries_links_sources_and_retries_without_duplicates()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await e.FulfillAsync(5, Token);
        await e.FulfillAsync(3, Token);
        e.Clock.UtcNow = e.Clock.UtcNow.AddMinutes(1);
        using var read = e.Scope();
        var before = await read.ServiceProvider.GetRequiredService<AgriSageDbContext>().DebtEntries.AsNoTracking().ToDictionaryAsync(t => t.Id, Token);
        var receipt = await Receive(e, 8_000_000);
        var p = await Preview(e, receipt.Id);
        Assert.Null(p.BlockedReason);
        Assert.Equal(2, p.Lines.Count);
        Assert.Equal(0, p.Before);
        Assert.Equal(8_000_000, p.After);
        var request = new ReverseDebtReceiptRequest("Sai số tiền", p.AccountVersion, Guid.NewGuid());
        await Assert.ThrowsAsync<BusinessRuleException>(() => Reverse(e, receipt.Id, request with { Reason = " " }));
        await Assert.ThrowsAsync<ConflictException>(() => Reverse(e, receipt.Id, request with { AccountVersion = p.AccountVersion - 1 }));
        var results = await Task.WhenAll(Reverse(e, receipt.Id, request), Reverse(e, receipt.Id, request));
        Assert.All(results, r => Assert.Equal("CANCELLED", r.Status));
        await Assert.ThrowsAsync<ConflictException>(() => Reverse(e, receipt.Id, request with { Reason = "Khác lý do" }));
        await Assert.ThrowsAsync<BusinessRuleException>(() => Reverse(e, receipt.Id, request with { OperationKey = Guid.NewGuid() }));
        using var verify = e.Scope();
        var db = verify.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        Assert.Equal(p.After, (await db.DebtAccounts.SingleAsync(Token)).CurrentBalance);
        var ledger = await db.DebtTransactions.ToListAsync(Token);
        Assert.Equal(2, ledger.Count(t => t.TransactionType == DebtTransactionType.Reversal));
        foreach (var original in ledger.Where(t => t.TransactionType == DebtTransactionType.Payment))
        {
            var r = Assert.Single(ledger, t => t.ReversalOfTransactionId == original.Id);
            Assert.Equal((-original.PrincipalDelta, -original.InterestDelta, -original.OverdueInterestDelta),
                (r.PrincipalDelta, r.InterestDelta, r.OverdueInterestDelta));
        }
        foreach (var entry in await db.DebtEntries.ToListAsync(Token))
        {
            var prior = before[entry.Id];
            Assert.Equal((prior.Status, prior.OutstandingAmount), (entry.Status, entry.OutstandingAmount));
        }
        Assert.Equal(0, (await verify.ServiceProvider.GetRequiredService<IDebtService>().DashboardAsync(Token)).CollectedToday);
    }

    [CreditDbFact]
    public async Task Bank_confirmation_rechecks_balance_and_bank_receipts_require_manual_reconciliation()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await e.FulfillAsync(5, Token);
        using var read = e.Scope();
        var snapshot = await read.ServiceProvider.GetRequiredService<IDebtService>().PreviewAsync(e.FarmerId, 400_000, Token);
        var bank = await read.ServiceProvider.GetRequiredService<IBankDebtPaymentService>().RecordAsync(
            new(e.FarmerId, 400_000, BankTransactionCode: "BANK-STALE", ExpectedVersion: snapshot.AccountVersion), Token);
        await Receive(e, 100_000);
        using (var stale = e.Scope())
            await Assert.ThrowsAsync<ConflictException>(() => stale.ServiceProvider.GetRequiredService<IBankDebtPaymentService>()
                .ConfirmAsync(bank.Id, Token, expectedVersion: snapshot.AccountVersion));
        using (var fresh = e.Scope())
        {
            var updated = await fresh.ServiceProvider.GetRequiredService<IDebtService>().PreviewAsync(e.FarmerId, 400_000, Token);
            await fresh.ServiceProvider.GetRequiredService<IBankDebtPaymentService>()
                .ConfirmAsync(bank.Id, Token, expectedVersion: updated.AccountVersion);
        }
        var impact = await Preview(e, bank.Id);
        Assert.NotNull(impact.BlockedReason);
        Assert.Equal(4_500_000, impact.Before);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Reverse(e, bank.Id, new("Bank", impact.AccountVersion, Guid.NewGuid())));
    }

    [CreditDbFact]
    public async Task Dependency_and_previous_business_day_block_reversal()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await e.FulfillAsync(5, Token);
        e.Clock.UtcNow = e.Clock.UtcNow.AddMinutes(1);
        var first = await Receive(e, 1_000_000);
        e.Clock.UtcNow = e.Clock.UtcNow.AddMinutes(1);
        var last = await Receive(e, 2_000_000);
        Assert.NotNull((await Preview(e, first.Id)).BlockedReason);
        Assert.Null((await Preview(e, last.Id)).BlockedReason);
        e.Clock.UtcNow = e.Clock.UtcNow.AddDays(1);
        Assert.NotNull((await Preview(e, last.Id)).BlockedReason);
    }
}
