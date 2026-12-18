using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CreditInterestPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "monthly_interest_rate",
                table: "store_debt_policies",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                defaultValue: 1m);

            migrationBuilder.AddColumn<decimal>(
                name: "overdue_monthly_rate",
                table: "store_debt_policies",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                defaultValue: 1.5m);

            migrationBuilder.AddColumn<int>(
                name: "interest_free_months",
                table: "credit_tiers",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddCheckConstraint(
                name: "ck_store_debt_policies_interest_rates",
                table: "store_debt_policies",
                sql: "monthly_interest_rate BETWEEN 0 AND 1.64 AND overdue_monthly_rate BETWEEN 0 AND 1.64");

            migrationBuilder.AddCheckConstraint(
                name: "ck_credit_tiers_interest_free_months",
                table: "credit_tiers",
                sql: "interest_free_months BETWEEN 1 AND 3");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_store_debt_policies_interest_rates",
                table: "store_debt_policies");

            migrationBuilder.DropCheckConstraint(
                name: "ck_credit_tiers_interest_free_months",
                table: "credit_tiers");

            migrationBuilder.DropColumn(
                name: "monthly_interest_rate",
                table: "store_debt_policies");

            migrationBuilder.DropColumn(
                name: "overdue_monthly_rate",
                table: "store_debt_policies");

            migrationBuilder.DropColumn(
                name: "interest_free_months",
                table: "credit_tiers");
        }
    }
}
