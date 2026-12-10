using AgriSage.Application.Features.Permissions;
using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public class StaffStockDisposalPermissionTests
{
    [Fact]
    public void Migration_only_adds_disposal_submission_permission_and_safe_role_defaults()
    {
        var migration = new StaffStockDisposalPermission();
        Assert.All(migration.UpOperations, o => Assert.True(o is InsertDataOperation or SqlOperation));
        var permission = Assert.Single(migration.UpOperations.OfType<InsertDataOperation>());
        Assert.Equal("permissions", permission.Table);
        Assert.Contains("STOCK_DISPOSALS.CREATE", permission.Values.Cast<object>());
        var sql = Assert.Single(migration.UpOperations.OfType<SqlOperation>()).Sql;
        Assert.Contains("'ADMIN', 'STORE_OWNER', 'SALES_STAFF'", sql);
        Assert.Contains("ON CONFLICT (role_id, permission_id) DO NOTHING", sql);
        Assert.DoesNotContain("STOCK_ADJUSTMENTS.CREATE", sql);
        var definition = PermissionCatalog.ByCode["STOCK_DISPOSALS.CREATE"];
        Assert.Contains("SALES_STAFF", definition.DefaultRoles);
        Assert.False(definition.AllowsRole("FARMER"));
        Assert.DoesNotContain("SALES_STAFF", PermissionCatalog.ByCode["STOCK_ADJUSTMENTS.CREATE"].DefaultRoles);
    }
}
