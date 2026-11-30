using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

// DATABASE_DESIGN §35.27: one new append-only table for the simulated SMS the Admin reads ("Tin nhắn hệ thống"), and the
// permission SYSTEM_MESSAGES.READ granted to ADMIN only. No existing table or column changes.
public class SimulatedSmsMessagesMigrationTests
{
    private const string PermissionId = "521edc97-d1a8-4629-95fd-2f2d5a0f2efe";
    public static readonly string[] NewCodes = ["SYSTEM_MESSAGES.READ"];

    [Fact]
    public void Up_creates_the_table_its_index_and_the_admin_only_permission()
    {
        var migration = new SimulatedSmsMessages();
        Assert.All(migration.UpOperations, o => Assert.True(
            o is CreateTableOperation or CreateIndexOperation or InsertDataOperation or SqlOperation,
            $"Unexpected operation {o.GetType().Name}"));

        var table = Assert.Single(migration.UpOperations.OfType<CreateTableOperation>());
        Assert.Equal("simulated_sms_messages", table.Name);
        Assert.Equal(["id", "destination", "purpose", "code", "text", "sent_at", "created_at", "updated_at"], table.Columns.Select(c => c.Name));
        Assert.Equal("character varying(20)", table.Columns.Single(c => c.Name == "destination").ColumnType);
        Assert.Equal("character varying(50)", table.Columns.Single(c => c.Name == "purpose").ColumnType);
        Assert.Equal("character varying(10)", table.Columns.Single(c => c.Name == "code").ColumnType);
        Assert.Equal("character varying(1000)", table.Columns.Single(c => c.Name == "text").ColumnType);
        Assert.Equal(["code"], table.Columns.Where(c => c.IsNullable).Select(c => c.Name));
        // Append-only: no soft delete, no version, no reference to anything.
        Assert.DoesNotContain(table.Columns, c => c.Name is "deleted_at" or "deleted_by" or "version");
        Assert.Empty(table.ForeignKeys);

        var index = Assert.Single(migration.UpOperations.OfType<CreateIndexOperation>());
        Assert.Equal(["sent_at"], index.Columns);
        Assert.False(index.IsUnique);
        // An empty array means every column descending: newest first, as the Admin page reads it.
        Assert.NotNull(index.IsDescending);
        Assert.Empty(index.IsDescending!);

        var permission = Assert.Single(migration.UpOperations.OfType<InsertDataOperation>());
        Assert.Equal("permissions", permission.Table);
        var values = permission.Columns.Zip(Enumerable.Range(0, permission.Columns.Length), (column, i) => (column, value: permission.Values[0, i]))
            .ToDictionary(x => x.column, x => x.value);
        Assert.Equal(new Guid(PermissionId), values["id"]);
        Assert.Equal("SYSTEM_MESSAGES.READ", values["code"]);
        Assert.Equal(false, values["is_delegable"]);

        // Granted to ADMIN only.
        var grant = Assert.Single(migration.UpOperations.OfType<SqlOperation>()).Sql;
        Assert.Contains("r.code = 'ADMIN'", grant);
        Assert.DoesNotContain("STORE_OWNER", grant);
        Assert.Contains("ON CONFLICT (role_id, permission_id) DO NOTHING", grant);
    }

    [Fact]
    public void Down_removes_the_grants_before_the_permission_and_drops_the_table()
    {
        var down = new SimulatedSmsMessages().DownOperations;

        Assert.Equal("simulated_sms_messages", Assert.IsType<DropTableOperation>(down[0]).Name);
        var cleanup = Assert.IsType<SqlOperation>(down[1]).Sql;
        Assert.Contains($"DELETE FROM role_permissions WHERE permission_id = '{PermissionId}'", cleanup);
        Assert.Contains($"DELETE FROM store_member_permissions WHERE permission_id = '{PermissionId}'", cleanup);
        Assert.Equal("permissions", Assert.IsType<DeleteDataOperation>(down[2]).Table);
    }
}
