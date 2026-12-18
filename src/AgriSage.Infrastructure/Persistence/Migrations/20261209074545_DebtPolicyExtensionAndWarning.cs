using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DebtPolicyExtensionAndWarning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "credit_suspension_warning_days",
                table: "store_debt_policies",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "max_extension_days_per_rollover",
                table: "store_debt_policies",
                type: "integer",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_store_debt_policies_credit_suspension_warning_days",
                table: "store_debt_policies",
                sql: "credit_suspension_warning_days IS NULL OR credit_suspension_warning_days BETWEEN 1 AND 365");

            migrationBuilder.AddCheckConstraint(
                name: "ck_store_debt_policies_max_extension_days_per_rollover",
                table: "store_debt_policies",
                sql: "max_extension_days_per_rollover IS NULL OR max_extension_days_per_rollover BETWEEN 1 AND 1095");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_store_debt_policies_credit_suspension_warning_days",
                table: "store_debt_policies");

            migrationBuilder.DropCheckConstraint(
                name: "ck_store_debt_policies_max_extension_days_per_rollover",
                table: "store_debt_policies");

            migrationBuilder.DropColumn(
                name: "credit_suspension_warning_days",
                table: "store_debt_policies");

            migrationBuilder.DropColumn(
                name: "max_extension_days_per_rollover",
                table: "store_debt_policies");
        }
    }
}
