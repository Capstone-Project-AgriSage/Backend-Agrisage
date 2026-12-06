using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReturnInspectionCompensationPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_return_items_condition_status",
                table: "sales_return_items");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_return_items_condition_status",
                table: "sales_return_items",
                sql: "condition_status IN ('PENDING_INSPECTION', 'RESELLABLE', 'DAMAGED', 'EXPIRED', 'UNUSABLE', 'STORE_FAULT')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_return_items_condition_status",
                table: "sales_return_items");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_return_items_condition_status",
                table: "sales_return_items",
                sql: "condition_status IN ('PENDING_INSPECTION', 'RESELLABLE', 'DAMAGED', 'EXPIRED', 'UNUSABLE')");
        }
    }
}
