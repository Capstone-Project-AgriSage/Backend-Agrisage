using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public sealed class SeasonalRuleItemPriorityMigrationTests
{
    [Fact]
    public void Migration_assigns_medium_to_existing_items_and_restricts_priority_values()
    {
        Assert.Collection(new SeasonalRuleItemPriority().UpOperations,
            operation =>
            {
                var column = Assert.IsType<AddColumnOperation>(operation);
                Assert.Equal("inventory_seasonal_rule_items", column.Table);
                Assert.Equal("priority", column.Name);
                Assert.False(column.IsNullable);
                Assert.Equal("MEDIUM", column.DefaultValue);
            },
            operation =>
            {
                var check = Assert.IsType<AddCheckConstraintOperation>(operation);
                Assert.Equal("inventory_seasonal_rule_items", check.Table);
                Assert.Equal("priority IN ('LOW', 'MEDIUM', 'HIGH')", check.Sql);
            });
    }
}
