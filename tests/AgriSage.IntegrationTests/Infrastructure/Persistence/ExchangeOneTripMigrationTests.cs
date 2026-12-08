using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

// Reviews ExchangeOneTrip (api-flows/EXCHANGES.md, 2026-12-07: settle by the original payment, exchange at home in one
// trip): seven additive sales_exchanges columns, their CHECKs, a users FK and the completion CHECK widened so a one-trip
// exchange keeps its replacement order before completion. Existing exchanges become two-trip (one_trip = false) and keep
// their earlier rules; nothing is dropped or rewritten, and the downgrade refuses to lose a one-trip exchange.
public class ExchangeOneTripMigrationTests
{
    [Fact]
    public void Up_adds_nullable_columns_and_a_false_one_trip_flag_only()
    {
        var up = new ExchangeOneTrip().UpOperations;
        Assert.All(up, o => Assert.True(o is AddColumnOperation or AddCheckConstraintOperation or DropCheckConstraintOperation or AddForeignKeyOperation,
            $"Unexpected operation {o.GetType().Name}"));
        var columns = up.OfType<AddColumnOperation>().ToDictionary(c => c.Name);
        Assert.All(columns.Values, c => Assert.Equal("sales_exchanges", c.Table));
        Assert.Equal(["door_decided_by", "door_failure_reason", "door_proof_url", "one_trip", "original_settlement", "payment_due_at", "payment_reminded_at"],
            columns.Keys.Order());
        Assert.False(columns["one_trip"].IsNullable);
        Assert.Equal(false, columns["one_trip"].DefaultValue);
        Assert.All(columns.Values.Where(c => c.Name != "one_trip"), c => Assert.True(c.IsNullable));
        Assert.Equal("character varying(20)", columns["original_settlement"].ColumnType);
        Assert.Equal("timestamp with time zone", columns["payment_due_at"].ColumnType);

        var fk = Assert.Single(up.OfType<AddForeignKeyOperation>());
        Assert.Equal("users", fk.PrincipalTable);
        Assert.Equal(ReferentialAction.NoAction, fk.OnDelete);
        Assert.Equal("ck_sales_exchanges_completion", Assert.Single(up.OfType<DropCheckConstraintOperation>()).Name);
    }

    [Fact]
    public void Checks_keep_completion_strict_and_tie_door_refusal_to_a_rejected_one_trip()
    {
        var checks = new ExchangeOneTrip().UpOperations.OfType<AddCheckConstraintOperation>().ToDictionary(c => c.Name, c => c.Sql);
        Assert.Contains("status = 'COMPLETED' AND replacement_order_id IS NOT NULL AND completed_at IS NOT NULL", checks["ck_sales_exchanges_completion"]);
        Assert.Contains("status <> 'COMPLETED' AND (replacement_order_id IS NULL OR one_trip) AND completed_at IS NULL", checks["ck_sales_exchanges_completion"]);
        Assert.Equal("NOT one_trip OR method = 'AT_HOME'", checks["ck_sales_exchanges_one_trip_method"]);
        Assert.Equal("original_settlement IN ('CREDIT', 'ONLINE', 'CASH')", checks["ck_sales_exchanges_original_settlement"]);
        Assert.Contains("status = 'REJECTED' AND one_trip", checks["ck_sales_exchanges_door_refusal"]);
    }

    [Fact]
    public void Down_first_refuses_to_lose_a_one_trip_exchange()
    {
        var down = new ExchangeOneTrip().DownOperations;
        var guard = Assert.IsType<SqlOperation>(down[0]).Sql;
        Assert.Contains("one_trip OR original_settlement IS NOT NULL", guard);
        Assert.Contains("RAISE EXCEPTION", guard);
        Assert.Equal(["door_decided_by", "door_failure_reason", "door_proof_url", "one_trip", "original_settlement", "payment_due_at", "payment_reminded_at"],
            down.OfType<DropColumnOperation>().Select(c => c.Name).Order());
    }
}
