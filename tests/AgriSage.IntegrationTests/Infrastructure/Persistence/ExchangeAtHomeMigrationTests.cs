using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

// Reviews ExchangeAtHome (DATABASE_DESIGN, Exchange extension; api-flows/EXCHANGES.md "exchange at home"): five additive
// sales_exchanges columns with their CHECKs. Existing exchanges become IN_STORE through the column default; nothing is
// dropped, renamed or narrowed, and the downgrade refuses to lose a recorded exchange at home.
public class ExchangeAtHomeMigrationTests
{
    [Fact]
    public void Up_only_adds_nullable_refund_columns_and_a_defaulted_method()
    {
        var up = new ExchangeAtHome().UpOperations;
        Assert.All(up, o => Assert.True(o is AddColumnOperation or AddCheckConstraintOperation, $"Unexpected operation {o.GetType().Name}"));
        var columns = up.OfType<AddColumnOperation>().ToDictionary(c => c.Name);
        Assert.All(columns.Values, c => Assert.Equal("sales_exchanges", c.Table));
        Assert.Equal(["method", "refund_bank_account_holder", "refund_bank_account_number", "refund_bank_name", "refund_method"],
            columns.Keys.Order());

        var method = columns["method"];
        Assert.False(method.IsNullable);
        Assert.Equal("IN_STORE", method.DefaultValue);
        Assert.Equal("character varying(20)", method.ColumnType);
        Assert.All(columns.Values.Where(c => c.Name != "method"), c => Assert.True(c.IsNullable));
        Assert.Equal("character varying(30)", columns["refund_method"].ColumnType);
        Assert.Equal("character varying(100)", columns["refund_bank_name"].ColumnType);
        Assert.Equal("character varying(30)", columns["refund_bank_account_number"].ColumnType);
        Assert.Equal("character varying(150)", columns["refund_bank_account_holder"].ColumnType);
    }

    [Fact]
    public void Checks_tie_the_refund_choice_to_the_method_and_bank_details_to_a_transfer()
    {
        var checks = new ExchangeAtHome().UpOperations.OfType<AddCheckConstraintOperation>().ToDictionary(c => c.Name, c => c.Sql);
        Assert.Equal("method IN ('IN_STORE', 'AT_HOME')", checks["ck_sales_exchanges_method"]);
        Assert.Equal("refund_method IN ('CASH_ON_DELIVERY', 'BANK_TRANSFER')", checks["ck_sales_exchanges_refund_method"]);
        Assert.Equal("(method = 'IN_STORE' AND refund_method IS NULL) OR (method = 'AT_HOME' AND refund_method IS NOT NULL)",
            checks["ck_sales_exchanges_refund_method_by_method"]);
        var bank = checks["ck_sales_exchanges_refund_bank"];
        Assert.Contains("refund_method = 'BANK_TRANSFER' AND refund_bank_name IS NOT NULL AND refund_bank_account_number IS NOT NULL AND refund_bank_account_holder IS NOT NULL", bank);
        Assert.Contains("refund_method IS DISTINCT FROM 'BANK_TRANSFER' AND refund_bank_name IS NULL AND refund_bank_account_number IS NULL AND refund_bank_account_holder IS NULL", bank);
    }

    [Fact]
    public void Down_first_refuses_to_lose_an_exchange_at_home_then_drops_only_the_new_columns()
    {
        var down = new ExchangeAtHome().DownOperations;
        var guard = Assert.IsType<SqlOperation>(down[0]).Sql;
        Assert.Contains("method <> 'IN_STORE'", guard);
        Assert.Contains("RAISE EXCEPTION", guard);
        Assert.Equal(["method", "refund_bank_account_holder", "refund_bank_account_number", "refund_bank_name", "refund_method"],
            down.OfType<DropColumnOperation>().Select(c => c.Name).Order());
        Assert.All(down.OfType<DropColumnOperation>(), c => Assert.Equal("sales_exchanges", c.Table));
    }
}
