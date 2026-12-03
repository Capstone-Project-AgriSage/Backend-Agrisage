using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExchangeAtHome : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "method",
                table: "sales_exchanges",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "IN_STORE");

            migrationBuilder.AddColumn<string>(
                name: "refund_bank_account_holder",
                table: "sales_exchanges",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "refund_bank_account_number",
                table: "sales_exchanges",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "refund_bank_name",
                table: "sales_exchanges",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "refund_method",
                table: "sales_exchanges",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_exchanges_method",
                table: "sales_exchanges",
                sql: "method IN ('IN_STORE', 'AT_HOME')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_exchanges_refund_bank",
                table: "sales_exchanges",
                sql: "(refund_method = 'BANK_TRANSFER' AND refund_bank_name IS NOT NULL AND refund_bank_account_number IS NOT NULL AND refund_bank_account_holder IS NOT NULL) OR (refund_method IS DISTINCT FROM 'BANK_TRANSFER' AND refund_bank_name IS NULL AND refund_bank_account_number IS NULL AND refund_bank_account_holder IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_exchanges_refund_method",
                table: "sales_exchanges",
                sql: "refund_method IN ('CASH_ON_DELIVERY', 'BANK_TRANSFER')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_exchanges_refund_method_by_method",
                table: "sales_exchanges",
                sql: "(method = 'IN_STORE' AND refund_method IS NULL) OR (method = 'AT_HOME' AND refund_method IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Like SalesExchanges: never drop recorded data. An AT_HOME exchange keeps its method and refund details.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM sales_exchanges WHERE method <> 'IN_STORE') THEN
                        RAISE EXCEPTION 'Cannot downgrade after exchanges at home have been recorded; preserve their method and refund details.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_exchanges_method",
                table: "sales_exchanges");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_exchanges_refund_bank",
                table: "sales_exchanges");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_exchanges_refund_method",
                table: "sales_exchanges");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_exchanges_refund_method_by_method",
                table: "sales_exchanges");

            migrationBuilder.DropColumn(
                name: "method",
                table: "sales_exchanges");

            migrationBuilder.DropColumn(
                name: "refund_bank_account_holder",
                table: "sales_exchanges");

            migrationBuilder.DropColumn(
                name: "refund_bank_account_number",
                table: "sales_exchanges");

            migrationBuilder.DropColumn(
                name: "refund_bank_name",
                table: "sales_exchanges");

            migrationBuilder.DropColumn(
                name: "refund_method",
                table: "sales_exchanges");
        }
    }
}
