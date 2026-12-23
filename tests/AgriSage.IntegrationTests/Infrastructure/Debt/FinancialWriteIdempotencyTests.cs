using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Payments;
using AgriSage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AgriSage.IntegrationTests.Infrastructure.Debt;

public sealed class FinancialWriteIdempotencyTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [CreditDbFact]
    public async Task Cash_manual_and_bank_retries_are_atomic_and_different_payloads_conflict()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await e.FulfillAsync(4, Token);
        var cash = new CashPaymentRequest("DEBT_REPAYMENT", 50_000m, FarmerProfileId: e.FarmerId, OperationKey: Guid.NewGuid());
        async Task<Guid> Cash(CashPaymentRequest request)
        {
            using var scope = e.Scope();
            return (await scope.ServiceProvider.GetRequiredService<IPaymentService>().ReceiveCashAsync(request, Token)).Id;
        }
        var pair = await Task.WhenAll(Cash(cash), Cash(cash));
        Assert.Equal(pair[0], pair[1]);
        Assert.Equal(pair[0], await Cash(cash));
        Assert.Equal(pair[0], await Cash(cash with { Amount = 50_000.00m }));
        await Assert.ThrowsAsync<ConflictException>(() => Cash(cash with { Amount = 50_001m }));

        var manual = new ManualDebtEntryRequest(100_000m, new DateOnly(2027, 1, 1), "Imported opening balance", OperationKey: Guid.NewGuid());
        using (var reviewScope = e.Scope())
            manual = manual with { IncurredOn = new DateOnly(2020, 1, 1), ExpectedBalance = (await reviewScope.ServiceProvider.GetRequiredService<IDebtService>().AccountAsync(e.FarmerId, Token)).CurrentBalance };
        async Task<Guid> Manual(ManualDebtEntryRequest request)
        {
            using var scope = e.Scope();
            return (await scope.ServiceProvider.GetRequiredService<IDebtService>().ReviewedManualAsync(e.FarmerId, request, Token)).Id;
        }
        var entries = await Task.WhenAll(Manual(manual), Manual(manual));
        Assert.Equal(entries[0], entries[1]);
        await Assert.ThrowsAsync<ConflictException>(() => Manual(manual with { Amount = 100_001m }));

        var bank = new BankDebtPaymentRequest(e.FarmerId, 40_000m, OperationKey: Guid.NewGuid(), BankTransactionCode: " BANK-001 ");
        async Task<Guid> Bank(BankDebtPaymentRequest request)
        {
            using var scope = e.Scope();
            return (await scope.ServiceProvider.GetRequiredService<IBankDebtPaymentService>().RecordAsync(request, Token)).Id;
        }
        var payments = await Task.WhenAll(Bank(bank), Bank(bank));
        Assert.Equal(payments[0], payments[1]);
        await Assert.ThrowsAsync<ConflictException>(() => Bank(bank with { Amount = 40_001m }));
        await Assert.ThrowsAsync<ConflictException>(() => Bank(bank with { OperationKey = Guid.NewGuid(), BankTransactionCode = "bank-001" }));
        // Same customer, amount and timestamp remain legitimate with a different bank transaction code.
        Assert.NotEqual(payments[0], await Bank(bank with { OperationKey = Guid.NewGuid(), BankTransactionCode = "BANK-002" }));
        using (var scope = e.Scope())
        {
            var service = scope.ServiceProvider.GetRequiredService<IBankDebtPaymentService>();
            await service.ConfirmAsync(payments[0], Token);
            await service.ConfirmAsync(payments[0], Token);
        }
        using var check = e.Scope();
        var db = check.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        Assert.Equal(4_010_000m, await db.DebtAccounts.Where(a => a.Id == e.AccountId).Select(a => a.CurrentBalance).SingleAsync(Token));
        Assert.Equal(4, await db.FinancialWriteOperations.CountAsync(Token));
        Assert.Equal(3, await db.Payments.CountAsync(Token));
        Assert.Equal(2, await db.DebtEntries.CountAsync(Token));
    }

    [CreditDbFact]
    public async Task Failed_allocation_rolls_back_the_operation_key_and_money()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await e.FulfillAsync(1, Token);
        var key = Guid.NewGuid();
        using (var scope = e.Scope())
        {
            var service = scope.ServiceProvider.GetRequiredService<IPaymentService>();
            var invalid = new CashPaymentRequest("DEBT_REPAYMENT", 100m, FarmerProfileId: e.FarmerId,
                DebtAllocations: [new(Guid.NewGuid(), 100m)], OperationKey: key);
            await Assert.ThrowsAnyAsync<Exception>(() => service.ReceiveCashAsync(invalid, Token));
        }
        using var check = e.Scope();
        var db = check.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        Assert.Empty(await db.FinancialWriteOperations.ToListAsync(Token));
        Assert.Empty(await db.Payments.ToListAsync(Token));
        Assert.Equal(1_000_000m, await db.DebtAccounts.Where(a => a.Id == e.AccountId).Select(a => a.CurrentBalance).SingleAsync(Token));
        await check.ServiceProvider.GetRequiredService<IPaymentService>().ReceiveCashAsync(
            new("DEBT_REPAYMENT", 100m, FarmerProfileId: e.FarmerId, OperationKey: key), Token);
        Assert.Single(await db.FinancialWriteOperations.ToListAsync(Token));
    }
    [CreditDbFact]
    public async Task Debt_adjustments_replay_under_concurrency_and_reject_changed_payloads()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await e.FulfillAsync(2, Token);
        Guid entryId;
        using (var scope = e.Scope())
            entryId = await scope.ServiceProvider.GetRequiredService<AgriSageDbContext>().DebtEntries.Select(d => d.Id).SingleAsync(Token);
        var request = new DebtAdjustmentRequest(100m, "Correction", "KHAC", Guid.NewGuid());
        async Task<decimal> Adjust(DebtAdjustmentRequest body)
        {
            using var scope = e.Scope();
            return (await scope.ServiceProvider.GetRequiredService<IDebtService>().AdjustOnceAsync(entryId, body, Token)).OutstandingAmount;
        }
        var pair = await Task.WhenAll(Adjust(request), Adjust(request));
        Assert.All(pair, value => Assert.Equal(1_999_900m, value));
        await Assert.ThrowsAsync<ConflictException>(() => Adjust(request with { Amount = 101m }));
        using var check = e.Scope();
        var db = check.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        Assert.Single(await db.FinancialWriteOperations.ToListAsync(Token));
        Assert.Equal(2, await db.DebtTransactions.CountAsync(Token));
    }

    [CreditDbFact]
    public async Task Legacy_pending_receipts_must_claim_a_verified_bank_identity_before_posting()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await e.FulfillAsync(1, Token);
        Guid first, second;
        using (var scope = e.Scope())
        {
            var bank = scope.ServiceProvider.GetRequiredService<IBankDebtPaymentService>();
            first = (await bank.RecordAsync(new(e.FarmerId, 100m, Reference: "Ambiguous legacy reference"), Token)).Id;
            second = (await bank.RecordAsync(new(e.FarmerId, 100m, Reference: "Ambiguous legacy reference"), Token)).Id;
            await Assert.ThrowsAsync<BusinessRuleException>(() => bank.ConfirmAsync(first, Token));
        }
        async Task<bool> Confirm(Guid id)
        {
            using var scope = e.Scope();
            try { await scope.ServiceProvider.GetRequiredService<IBankDebtPaymentService>().ConfirmAsync(id, Token, "VERIFIED-LEGACY-001"); return true; }
            catch (ConflictException) { return false; }
        }
        var pair = await Task.WhenAll(Confirm(first), Confirm(second));
        Assert.Single(pair, success => success);
        using var check = e.Scope();
        var db = check.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        Assert.Equal(999_900m, await db.DebtAccounts.Where(a => a.Id == e.AccountId).Select(a => a.CurrentBalance).SingleAsync(Token));
        Assert.Equal(1, await db.Payments.CountAsync(p => p.BankTransactionCode == "VERIFIED-LEGACY-001", Token));
        Assert.Equal(2, await db.DebtTransactions.CountAsync(Token));
    }

}
