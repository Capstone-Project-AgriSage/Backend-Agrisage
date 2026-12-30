using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DebtPrecisionAndReversal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "previous_debt_status",
                table: "debt_transactions",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "overdue_interest_carry",
                table: "debt_entries",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "ux_debt_reversal_source",
                table: "debt_transactions",
                column: "reversal_of_transaction_id",
                unique: true,
                filter: "reversal_of_transaction_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_debt_entries_interest_carry",
                table: "debt_entries",
                sql: "overdue_interest_carry BETWEEN -1 AND 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM debt_entries WHERE overdue_interest_carry <> 0)
                        OR EXISTS (SELECT 1 FROM debt_transactions
                                   WHERE previous_debt_status IS NOT NULL OR reversal_of_transaction_id IS NOT NULL)
                    THEN RAISE EXCEPTION 'Rollback would discard debt accrual or receipt history';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropIndex(
                name: "ux_debt_reversal_source",
                table: "debt_transactions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_debt_entries_interest_carry",
                table: "debt_entries");

            migrationBuilder.DropColumn(
                name: "previous_debt_status",
                table: "debt_transactions");

            migrationBuilder.DropColumn(
                name: "overdue_interest_carry",
                table: "debt_entries");
        }
    }
}
