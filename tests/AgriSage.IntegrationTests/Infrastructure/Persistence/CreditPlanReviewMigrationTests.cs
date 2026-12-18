using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public sealed class CreditPlanReviewMigrationTests
{
    [Fact]
    public void Only_adds_optional_columns_checks_and_one_user_reference()
    {
        var operations = new CreditPlanReview().UpOperations;
        Assert.DoesNotContain(operations, op => op is DropColumnOperation or DropTableOperation or AlterColumnOperation
            or RenameColumnOperation or SqlOperation or DropCheckConstraintOperation);
        var columns = operations.OfType<AddColumnOperation>().ToList();
        Assert.Equal(["credit_tiers", "debt_entries", "orders", "store_debt_policies"], columns.Select(c => c.Table).Distinct().Order());
        // Existing rows: tiers use the store's rates, debts keep their interest, orders have no exception, stores wait 7 days.
        Assert.All(columns.Where(c => c.Name != "overdue_credit_block_days"), c => Assert.True(c.IsNullable, c.Name));
        Assert.Equal(7, columns.Single(c => c.Name == "overdue_credit_block_days").DefaultValue);
        Assert.Equal(["ck_credit_tiers_interest_rates", "ck_orders_overdue_credit_allowed", "ck_store_debt_policies_overdue_credit_block_days"],
            operations.OfType<AddCheckConstraintOperation>().Select(c => c.Name).Order());
        var reference = Assert.Single(operations.OfType<AddForeignKeyOperation>());
        Assert.Equal(("orders", "users", ReferentialAction.NoAction), (reference.Table, reference.PrincipalTable, reference.OnDelete));
    }
}
