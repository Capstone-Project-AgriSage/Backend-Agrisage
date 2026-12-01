using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

// DATABASE_DESIGN §35.28: return pickup by delivery staff. Two new sales_returns columns (receive_method with a default
// for existing rows, pickup_address_id), one new table sales_return_pickups, and RETURN_PICKUPS.* permissions.
// Nothing existing is dropped, renamed or narrowed.
public class ReturnPickupsMigrationTests
{
    private const string Assign = "db98a55b-0d14-4f80-b27c-0bb1ff3b9087";
    private const string Complete = "1dca42f1-84e5-4b64-94cb-b6d03b81f007";
    private const string Read = "adb13963-4188-44b8-a97d-42ec4e2a4d4e";
    public static readonly string[] NewCodes = ["RETURN_PICKUPS.ASSIGN", "RETURN_PICKUPS.COMPLETE", "RETURN_PICKUPS.READ"];

    [Fact]
    public void Up_is_additive()
    {
        Assert.All(new ReturnPickups().UpOperations, o => Assert.True(
            o is AddColumnOperation or CreateTableOperation or CreateIndexOperation or AddCheckConstraintOperation
                or AddForeignKeyOperation or InsertDataOperation or SqlOperation,
            $"Unexpected operation {o.GetType().Name}"));
    }

    [Fact]
    public void Sales_returns_gain_the_receive_method_and_the_chosen_address()
    {
        var up = new ReturnPickups().UpOperations;
        var method = up.OfType<AddColumnOperation>().Single(c => c.Name == "receive_method");
        Assert.Equal("sales_returns", method.Table);
        Assert.False(method.IsNullable);
        Assert.Equal("CUSTOMER_DROP_OFF", method.DefaultValue);
        Assert.Contains(up.OfType<AddCheckConstraintOperation>(), c => c.Table == "sales_returns"
            && c.Sql == "receive_method IN ('CUSTOMER_DROP_OFF', 'STORE_PICKUP')");

        var address = up.OfType<AddColumnOperation>().Single(c => c.Name == "pickup_address_id");
        Assert.True(address.IsNullable);
        var fk = up.OfType<AddForeignKeyOperation>().Single(f => f.Table == "sales_returns");
        Assert.Equal("user_addresses", fk.PrincipalTable);
        Assert.NotEqual(ReferentialAction.Cascade, fk.OnDelete);
    }

    [Fact]
    public void The_pickup_table_has_its_checks_restricted_keys_and_one_open_pickup_per_return()
    {
        var up = new ReturnPickups().UpOperations;
        var table = Assert.Single(up.OfType<CreateTableOperation>());
        Assert.Equal("sales_return_pickups", table.Name);
        Assert.Equal("character varying(1000)", table.Columns.Single(c => c.Name == "proof_image_url").ColumnType);
        Assert.Equal("character varying(1000)", table.Columns.Single(c => c.Name == "failure_reason").ColumnType);
        Assert.Equal("character varying(1000)", table.Columns.Single(c => c.Name == "cancel_reason").ColumnType);
        Assert.Contains(table.Columns, c => c.Name == "deleted_at");
        Assert.DoesNotContain(table.Columns, c => c.Name == "version");
        Assert.All(table.ForeignKeys, f => Assert.NotEqual(ReferentialAction.Cascade, f.OnDelete));
        Assert.Equal(["sales_returns", "store_members", "stores", "users"],
            table.ForeignKeys.Select(f => f.PrincipalTable).Distinct().Order());

        var checks = table.CheckConstraints.ToDictionary(c => c.Name, c => c.Sql);
        Assert.Equal("status IN ('ASSIGNED', 'PICKED_UP', 'FAILED', 'CANCELLED')", checks["ck_sales_return_pickups_status"]);
        Assert.Contains("proof_image_url IS NOT NULL", checks["ck_sales_return_pickups_picked_up"]);
        Assert.Contains("failure_reason IS NOT NULL", checks["ck_sales_return_pickups_failed"]);
        Assert.Contains("cancelled_at IS NOT NULL", checks["ck_sales_return_pickups_cancelled"]);

        var open = up.OfType<CreateIndexOperation>().Single(i => i.Name == "ux_sales_return_pickups_open");
        Assert.True(open.IsUnique);
        Assert.Equal(["sales_return_id"], open.Columns);
        Assert.Equal("status IN ('ASSIGNED', 'PICKED_UP') AND deleted_at IS NULL", open.Filter);
    }

    [Fact]
    public void Permissions_are_seeded_and_granted_by_role()
    {
        var up = new ReturnPickups().UpOperations;
        var insert = Assert.Single(up.OfType<InsertDataOperation>());
        Assert.Equal("permissions", insert.Table);
        var codes = Enumerable.Range(0, insert.Values.GetLength(0))
            .Select(row => (string)insert.Values[row, Array.IndexOf(insert.Columns, "code")]!).Order();
        Assert.Equal(NewCodes, codes);

        var grant = Assert.Single(up.OfType<SqlOperation>()).Sql;
        Assert.Contains($"('SALES_STAFF', '{Assign}'::uuid)", grant);
        Assert.DoesNotContain($"('DELIVERY_STAFF', '{Assign}'::uuid)", grant);
        Assert.Contains($"('DELIVERY_STAFF', '{Complete}'::uuid)", grant);
        Assert.Contains($"('DELIVERY_STAFF', '{Read}'::uuid)", grant);
        Assert.Contains("ON CONFLICT (role_id, permission_id) DO NOTHING", grant);
    }

    [Fact]
    public void Down_removes_grants_before_the_permissions()
    {
        var down = new ReturnPickups().DownOperations;
        var cleanup = down.OfType<SqlOperation>().Single();
        var firstDelete = down.OfType<DeleteDataOperation>().First();
        Assert.True(down.ToList().IndexOf(cleanup) < down.ToList().IndexOf(firstDelete));
        foreach (var id in new[] { Assign, Complete, Read })
        {
            Assert.Contains(id, cleanup.Sql);
        }

        Assert.Contains(down.OfType<DropTableOperation>(), d => d.Name == "sales_return_pickups");
        Assert.Contains(down.OfType<DropColumnOperation>(), d => d.Name == "receive_method");
    }
}
