using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public class StocktakeSetupMigrationTests
{
    [Fact]
    public void Setup_migration_preserves_legacy_draft_scope_and_existing_tables()
    {
        var operations = new StocktakeSetup().UpOperations;
        var columns = operations.OfType<AddColumnOperation>().ToDictionary(c => c.Name);
        Assert.Equal("uuid[]", columns["scope_product_ids"].ColumnType);
        Assert.Equal(false, columns["blind_counting"].DefaultValue);
        Assert.Contains("WHERE s.status = 'DRAFT'", Assert.Single(operations.OfType<SqlOperation>()).Sql);
        Assert.DoesNotContain(operations, op => op is DropTableOperation or DropColumnOperation);
    }
}
