using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

// DATABASE_DESIGN §35.28: each attempt to collect a sales return's goods. One new table sales_return_pickups, the
// RETURN_PICKUPS.READ/COMPLETE permissions with role defaults, and one ASSIGNED attempt for a return already assigned
// under ReturnCollection. Nothing existing is dropped, renamed or narrowed.
public class ReturnPickupAttemptsMigrationTests
{
    private const string Complete = "1dca42f1-84e5-4b64-94cb-b6d03b81f007";
    private const string Read = "adb13963-4188-44b8-a97d-42ec4e2a4d4e";
    public static readonly string[] NewCodes = ["RETURN_PICKUPS.COMPLETE", "RETURN_PICKUPS.READ"];

    [Fact]
    public void Up_is_additive()
    {
        Assert.All(new ReturnPickupAttempts().UpOperations, o => Assert.True(
            o is CreateTableOperation or CreateIndexOperation or InsertDataOperation or SqlOperation,
            $"Unexpected operation {o.GetType().Name}"));
    }

    [Fact]
    public void The_attempt_table_has_its_checks_restricted_keys_and_one_open_attempt_per_return()
    {
        var up = new ReturnPickupAttempts().UpOperations;
        var table = Assert.Single(up.OfType<CreateTableOperation>());
        Assert.Equal("sales_return_pickups", table.Name);
        Assert.Equal("character varying(1000)", table.Columns.Single(c => c.Name == "proof_image_url").ColumnType);
        Assert.Equal("character varying(1000)", table.Columns.Single(c => c.Name == "failure_reason").ColumnType);
        Assert.Equal("character varying(1000)", table.Columns.Single(c => c.Name == "cancel_reason").ColumnType);
        Assert.False(table.Columns.Single(c => c.Name == "assigned_to_member_id").IsNullable);
        Assert.True(table.Columns.Single(c => c.Name == "scheduled_at").IsNullable);
        // Where to collect is the return's snapshot (ReturnCollection), not repeated per attempt.
        Assert.DoesNotContain(table.Columns, c => c.Name.Contains("address") || c.Name.Contains("phone"));
        Assert.Contains(table.Columns, c => c.Name == "deleted_at");
        Assert.All(table.ForeignKeys, f => Assert.NotEqual(ReferentialAction.Cascade, f.OnDelete));
        Assert.Equal(["sales_returns", "store_members", "stores", "users"],
            table.ForeignKeys.Select(f => f.PrincipalTable).Distinct().Order());

        var checks = table.CheckConstraints.ToDictionary(c => c.Name, c => c.Sql);
        Assert.Equal("status IN ('ASSIGNED', 'PICKED_UP', 'FAILED', 'CANCELLED')", checks["ck_sales_return_pickups_status"]);
        Assert.Contains("proof_image_url IS NOT NULL", checks["ck_sales_return_pickups_picked_up"]);
        Assert.Contains("failure_reason IS NOT NULL", checks["ck_sales_return_pickups_failed"]);
        Assert.Contains("cancel_reason IS NOT NULL", checks["ck_sales_return_pickups_cancelled"]);

        var open = up.OfType<CreateIndexOperation>().Single(i => i.Name == "ux_sales_return_pickups_open");
        Assert.True(open.IsUnique);
        Assert.Equal(["sales_return_id"], open.Columns);
        Assert.Equal("status IN ('ASSIGNED', 'PICKED_UP') AND deleted_at IS NULL", open.Filter);
    }

    [Fact]
    public void Permissions_are_seeded_and_granted_by_role()
    {
        var up = new ReturnPickupAttempts().UpOperations;
        var insert = Assert.Single(up.OfType<InsertDataOperation>());
        Assert.Equal("permissions", insert.Table);
        var codes = Enumerable.Range(0, insert.Values.GetLength(0))
            .Select(row => (string)insert.Values[row, Array.IndexOf(insert.Columns, "code")]!).Order();
        Assert.Equal(NewCodes, codes);

        var grant = up.OfType<SqlOperation>().Single(s => s.Sql.Contains("role_permissions")).Sql;
        foreach (var role in new[] { "ADMIN", "STORE_OWNER", "SALES_STAFF", "DELIVERY_STAFF" })
        {
            Assert.Contains($"('{role}', '{Complete}'::uuid)", grant);
            Assert.Contains($"('{role}', '{Read}'::uuid)", grant);
        }

        Assert.Contains("ON CONFLICT (role_id, permission_id) DO NOTHING", grant);
    }

    [Fact]
    public void An_assigned_approved_staff_pickup_becomes_one_assigned_attempt()
    {
        var backfill = new ReturnPickupAttempts().UpOperations.OfType<SqlOperation>()
            .Single(s => s.Sql.Contains("INSERT INTO sales_return_pickups")).Sql;
        Assert.Contains("'ASSIGNED'", backfill);
        Assert.Contains("r.status = 'APPROVED'", backfill);
        Assert.Contains("r.collection_method = 'STAFF_PICKUP'", backfill);
        Assert.Contains("r.pickup_assigned_store_member_id IS NOT NULL", backfill);
    }

    [Fact]
    public void Down_drops_the_table_and_removes_grants_before_the_permissions()
    {
        var down = new ReturnPickupAttempts().DownOperations.ToList();
        var cleanup = down.OfType<SqlOperation>().Single();
        var firstDelete = down.OfType<DeleteDataOperation>().First();
        Assert.True(down.IndexOf(cleanup) < down.IndexOf(firstDelete));
        Assert.Contains(Complete, cleanup.Sql);
        Assert.Contains(Read, cleanup.Sql);
        Assert.Contains(down.OfType<DropTableOperation>(), d => d.Name == "sales_return_pickups");
        Assert.DoesNotContain(down, o => o is DropColumnOperation);
    }
}
