using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public sealed class DemandBasedFallbackMinimumMigrationTests
{
    [Fact]
    public void Adds_an_optional_nonnegative_minimum_to_store_products()
    {
        var operations = new DemandBasedFallbackMinimum().UpOperations;
        Assert.Collection(operations,
            operation =>
            {
                var column = Assert.IsType<AddColumnOperation>(operation);
                Assert.Equal("store_products", column.Table);
                Assert.Equal("fallback_min_stock_level_base", column.Name);
                Assert.True(column.IsNullable);
            },
            operation => Assert.Equal("fallback_min_stock_level_base IS NULL OR fallback_min_stock_level_base >= 0",
                Assert.IsType<AddCheckConstraintOperation>(operation).Sql));
    }
}
