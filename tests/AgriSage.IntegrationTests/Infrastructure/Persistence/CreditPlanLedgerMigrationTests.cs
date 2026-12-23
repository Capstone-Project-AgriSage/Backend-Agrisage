using AgriSage.Infrastructure.Persistence;
using AgriSage.Infrastructure.Persistence.Migrations;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public sealed class CreditPlanLedgerMigrationTests
{
    [Fact]
    public void Adds_columns_without_touching_existing_data()
    {
        var operations = new CreditPlanLedger().UpOperations;
        Assert.DoesNotContain(operations, op => op is DropColumnOperation or DropTableOperation or AlterColumnOperation or RenameColumnOperation);
        var columns = operations.OfType<AddColumnOperation>().ToList();
        Assert.Equal(["debt_entries", "debt_transactions", "orders"], columns.Select(c => c.Table).Distinct().Order());
        // Old rows: no plan, no interest, one payment.
        Assert.All(columns, c => Assert.True(c.IsNullable || c.DefaultValue is 0m or 1, c.Name));
    }

    [CreditDbFact]
    public async Task Goes_back_and_forward_on_a_database_with_an_old_debt()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        using (var s = e.Scope())
            await s.ServiceProvider.GetRequiredService<AgriSage.Application.Features.Debt.IDebtService>()
                .ReviewedManualAsync(e.FarmerId, new(1_000_000m, new DateOnly(2026, 12, 1), "Nợ cũ"), token);

        using var scope = e.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261215155112_CreditInterestPolicy", cancellationToken: token);
        await migrator.MigrateAsync(cancellationToken: token);
        var entry = await db.DebtEntries.AsNoTracking().SingleAsync(token);
        Assert.Equal((1_000_000m, 0m, 1, 1, true),
            (entry.OutstandingAmount, entry.InterestAmount, entry.InstallmentNumber, entry.InstallmentCount, entry.PlanType is null));
        Assert.Equal(2, await db.Database.SqlQueryRaw<int>(
            "SELECT count(*)::int AS \"Value\" FROM pg_trigger WHERE tgname = 'whole_vnd_write' AND tgrelid IN ('debt_entries'::regclass, 'debt_transactions'::regclass)")
            .SingleAsync(token));
    }
}
