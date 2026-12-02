using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public sealed class ReplenishmentOrderTermsMigrationTests
{
    [Fact]
    public void Migration_adds_order_terms_and_preserves_the_existing_target_method()
    {
        var operations = new ReplenishmentOrderTerms().UpOperations;
        var columns = operations.OfType<AddColumnOperation>().ToDictionary(c => c.Name);
        Assert.Equal(4, columns.Count);
        Assert.Equal("MIN_MAX", columns["replenishment_method"].DefaultValue);
        Assert.True(columns["minimum_order_quantity_base"].IsNullable);
        Assert.True(columns["order_multiple_base"].IsNullable);
        Assert.True(columns["preferred_supplier_id"].IsNullable);
        Assert.Contains("WHERE target_stock_level_base IS NULL", Assert.Single(operations.OfType<SqlOperation>()).Sql);
        Assert.Equal("suppliers", Assert.Single(operations.OfType<AddForeignKeyOperation>()).PrincipalTable);
        Assert.Equal("ck_store_product_order_terms", Assert.Single(operations.OfType<AddCheckConstraintOperation>()).Name);
    }
}
