using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public class WholeDongWriteSafetyMigrationTests
{
    [Fact]
    public void Migration_only_guards_writes_and_does_not_rewrite_history_or_cost_precision()
    {
        var migration = new WholeDongWriteSafety();
        var sql = Assert.IsType<SqlOperation>(Assert.Single(migration.UpOperations)).Sql;
        Assert.Contains("CREATE TRIGGER whole_vnd_write BEFORE INSERT OR UPDATE", sql);
        Assert.Contains("numeric_scale=2 AND numeric_precision IN (18,14)", sql);
        Assert.Contains("IS NOT DISTINCT FROM", sql);
        Assert.Contains("23514", sql);
        Assert.DoesNotContain("ALTER COLUMN", sql);
        Assert.DoesNotContain("UPDATE public.", sql);
        var down = Assert.IsType<SqlOperation>(Assert.Single(migration.DownOperations)).Sql;
        Assert.Contains("DROP TRIGGER whole_vnd_write", down);
        Assert.Contains("DROP FUNCTION agrisage_validate_whole_vnd()", down);
    }
}
