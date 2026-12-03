using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public sealed class InventoryForwardOnlySafetyMigrationTests
{
    [Fact]
    public void Migration_is_non_destructive_and_refuses_automatic_downgrade()
    {
        var migration = new InventoryForwardOnlySafety();
        Assert.Empty(migration.UpOperations);
        var guard = Assert.Single(migration.DownOperations.OfType<SqlOperation>()).Sql;
        Assert.Contains("P0001", guard);
        Assert.Contains("restore a verified pre-upgrade backup", guard);
    }
}
