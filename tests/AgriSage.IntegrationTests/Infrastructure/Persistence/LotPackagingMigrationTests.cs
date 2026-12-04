using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public class LotPackagingMigrationTests
{
    [Fact]
    public void Legacy_packaging_is_unknown_and_migration_never_infers_counts_or_rewrites_costs()
    {
        var ops = new LotPackagingInventory().UpOperations;
        var columns = ops.OfType<AddColumnOperation>().ToDictionary(c => c.Name);
        foreach (var name in new[] { "whole_package_count", "loose_base_quantity", "stock_packaging_id", "stock_packaging_conversion" })
        {
            Assert.True(columns[name].IsNullable);
            Assert.Null(columns[name].DefaultValue);
            Assert.Null(columns[name].DefaultValueSql);
        }
        Assert.Equal("UNVERIFIED", columns["packaging_kind"].DefaultValue);
        Assert.DoesNotContain(ops, o => o is DropColumnOperation or DropTableOperation or UpdateDataOperation);
        foreach (var sql in ops.OfType<SqlOperation>())
        {
            Assert.DoesNotContain("UPDATE inventory_lot_balances", sql.Sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("quantity_on_hand /", sql.Sql, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Contains(ops.OfType<AddCheckConstraintOperation>(), c => c.Name.EndsWith("packaging_counts") && c.Sql.Contains("quantity_on_hand"));
        Assert.Contains("P0001", Assert.Single(new LotPackagingInventory().DownOperations.OfType<SqlOperation>()).Sql);
    }
}
