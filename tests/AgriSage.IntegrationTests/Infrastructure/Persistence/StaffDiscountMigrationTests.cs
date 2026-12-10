using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
namespace AgriSage.IntegrationTests.Infrastructure.Persistence;
public sealed class StaffDiscountMigrationTests
{
    [Fact]
    public void Adds_bounded_store_discount_limit_with_default_five_percent()
    {
        var operations = new StaffDiscountLimit().UpOperations;
        var column = Assert.Single(operations.OfType<AddColumnOperation>());
        Assert.Equal("stores", column.Table);
        Assert.Equal("staff_max_discount_percent", column.Name);
        Assert.Equal("numeric(5,2)", column.ColumnType);
        Assert.Equal(5m, column.DefaultValue);
        Assert.False(column.IsNullable);
        Assert.Contains(operations.OfType<AddCheckConstraintOperation>(), c => c.Sql.Contains("BETWEEN 0 AND 100"));
        Assert.Equal(2, operations.Count);
    }
}
