using AgriSage.Infrastructure.Persistence;
using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public class ExchangeStaffDefaultsMigrationTests
{
    [Fact]
    public void Migration_only_adds_missing_staff_defaults_and_preserves_explicit_decisions()
    {
        var migration = new ExchangeStaffDefaults();
        var sql = Assert.IsType<SqlOperation>(Assert.Single(migration.UpOperations)).Sql;
        Assert.Contains("r.code = 'SALES_STAFF'", sql);
        Assert.Contains("ON CONFLICT (role_id, permission_id) DO NOTHING", sql);
        Assert.Contains("EXCHANGES.APPROVE", sql);
        Assert.Contains("EXCHANGES.COMPLETE_INSPECTION", sql);
        Assert.Contains("EXCHANGES.COMPLETE", sql);
        Assert.DoesNotContain("store_member_permissions", sql);
        Assert.DoesNotContain("DELETE", sql);
        var down = Assert.IsType<SqlOperation>(Assert.Single(migration.DownOperations)).Sql;
        Assert.Contains("rp.id = md5('ExchangeStaffDefaults:'", down);
    }

    [Fact]
    public void Provider_can_generate_the_permission_upgrade_script_without_schema_changes()
    {
        using var db = new AgriSageDbContext(new DbContextOptionsBuilder<AgriSageDbContext>()
            .UseNpgsql("Host=localhost;Database=agrisage_model_only").Options);
        var script = db.GetService<IMigrator>().GenerateScript("20261130144925_SimulatedSmsMessages", "20261201090000_ExchangeStaffDefaults");
        Assert.Contains("INSERT INTO role_permissions", script);
        Assert.DoesNotContain("CREATE TABLE", script);
        Assert.DoesNotContain("ALTER TABLE", script);
    }
}
