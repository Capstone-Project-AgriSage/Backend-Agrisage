using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CreditTierRestrictions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "default_free_months",
                table: "store_debt_policies",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "allowed_installments",
                table: "credit_tiers",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "staff_extension_limit",
                table: "credit_tiers",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "use_store_free_months",
                table: "credit_tiers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddCheckConstraint(
                name: "ck_store_debt_policies_default_free_months",
                table: "store_debt_policies",
                sql: "default_free_months BETWEEN 0 AND 3");

            migrationBuilder.AddCheckConstraint(
                name: "ck_credit_tiers_staff_extension_limit",
                table: "credit_tiers",
                sql: "staff_extension_limit IS NULL OR staff_extension_limit >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_store_debt_policies_default_free_months",
                table: "store_debt_policies");

            migrationBuilder.DropCheckConstraint(
                name: "ck_credit_tiers_staff_extension_limit",
                table: "credit_tiers");

            migrationBuilder.DropColumn(
                name: "default_free_months",
                table: "store_debt_policies");

            migrationBuilder.DropColumn(
                name: "allowed_installments",
                table: "credit_tiers");

            migrationBuilder.DropColumn(
                name: "staff_extension_limit",
                table: "credit_tiers");

            migrationBuilder.DropColumn(
                name: "use_store_free_months",
                table: "credit_tiers");
        }
    }
}
