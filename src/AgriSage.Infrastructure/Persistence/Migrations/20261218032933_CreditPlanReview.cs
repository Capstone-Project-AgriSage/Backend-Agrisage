using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CreditPlanReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "overdue_credit_block_days",
                table: "store_debt_policies",
                type: "integer",
                nullable: false,
                defaultValue: 7);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "overdue_credit_allowed_at",
                table: "orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "overdue_credit_allowed_by",
                table: "orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "overdue_credit_reason",
                table: "orders",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "interest_ends_on",
                table: "debt_entries",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "monthly_interest_rate",
                table: "credit_tiers",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "overdue_monthly_rate",
                table: "credit_tiers",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_store_debt_policies_overdue_credit_block_days",
                table: "store_debt_policies",
                sql: "overdue_credit_block_days BETWEEN 0 AND 365");

            migrationBuilder.AddCheckConstraint(
                name: "ck_orders_overdue_credit_allowed",
                table: "orders",
                sql: "(overdue_credit_allowed_at IS NULL AND overdue_credit_allowed_by IS NULL AND overdue_credit_reason IS NULL) OR (settlement_type = 'CREDIT' AND overdue_credit_allowed_at IS NOT NULL AND overdue_credit_allowed_by IS NOT NULL AND overdue_credit_reason IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_credit_tiers_interest_rates",
                table: "credit_tiers",
                sql: "(monthly_interest_rate IS NULL OR monthly_interest_rate BETWEEN 0 AND 1.64) AND (overdue_monthly_rate IS NULL OR overdue_monthly_rate BETWEEN 0 AND 1.64)");

            migrationBuilder.AddForeignKey(
                name: "fk_orders_overdue_credit_allowed_by",
                table: "orders",
                column: "overdue_credit_allowed_by",
                principalTable: "users",
                principalColumn: "id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_orders_overdue_credit_allowed_by",
                table: "orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_store_debt_policies_overdue_credit_block_days",
                table: "store_debt_policies");

            migrationBuilder.DropCheckConstraint(
                name: "ck_orders_overdue_credit_allowed",
                table: "orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_credit_tiers_interest_rates",
                table: "credit_tiers");

            migrationBuilder.DropColumn(
                name: "overdue_credit_block_days",
                table: "store_debt_policies");

            migrationBuilder.DropColumn(
                name: "overdue_credit_allowed_at",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "overdue_credit_allowed_by",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "overdue_credit_reason",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "interest_ends_on",
                table: "debt_entries");

            migrationBuilder.DropColumn(
                name: "monthly_interest_rate",
                table: "credit_tiers");

            migrationBuilder.DropColumn(
                name: "overdue_monthly_rate",
                table: "credit_tiers");
        }
    }
}
