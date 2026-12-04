using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PurchaseReceivingApproval : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_purchase_plans_status",
                table: "purchase_plans");

            migrationBuilder.DropCheckConstraint(
                name: "ck_purchase_plan_lines_quantities",
                table: "purchase_plan_lines");

            migrationBuilder.AddColumn<Guid>(
                name: "created_by",
                table: "goods_receipts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_purchase_plans_status",
                table: "purchase_plans",
                sql: "status IN ('DRAFT', 'COMMITTED', 'ORDERED', 'PARTIALLY_RECEIVED', 'COMPLETED', 'CANCELLED', 'PENDING_APPROVAL', 'REJECTED', 'CLOSED_SHORT')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_purchase_plan_lines_quantities",
                table: "purchase_plan_lines",
                sql: "purchase_quantity > 0 AND conversion_to_base > 0 AND ordered_base_quantity > 0 AND received_base_quantity >= 0");

            migrationBuilder.AddForeignKey(
                name: "fk_goods_receipts_created_by",
                table: "goods_receipts",
                column: "created_by",
                principalTable: "users",
                principalColumn: "id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM purchase_plans WHERE status IN ('PENDING_APPROVAL', 'REJECTED', 'CLOSED_SHORT'))
                        OR EXISTS (SELECT 1 FROM purchase_plan_lines WHERE received_base_quantity > ordered_base_quantity)
                        OR EXISTS (SELECT 1 FROM goods_receipts WHERE created_by IS NOT NULL) THEN
                        RAISE EXCEPTION 'Cannot remove purchase receiving approval after workflow data has been recorded.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropForeignKey(
                name: "fk_goods_receipts_created_by",
                table: "goods_receipts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_purchase_plans_status",
                table: "purchase_plans");

            migrationBuilder.DropCheckConstraint(
                name: "ck_purchase_plan_lines_quantities",
                table: "purchase_plan_lines");

            migrationBuilder.DropColumn(
                name: "created_by",
                table: "goods_receipts");

            migrationBuilder.AddCheckConstraint(
                name: "ck_purchase_plans_status",
                table: "purchase_plans",
                sql: "status IN ('DRAFT', 'COMMITTED', 'ORDERED', 'PARTIALLY_RECEIVED', 'COMPLETED', 'CANCELLED')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_purchase_plan_lines_quantities",
                table: "purchase_plan_lines",
                sql: "purchase_quantity > 0 AND conversion_to_base > 0 AND ordered_base_quantity > 0 AND received_base_quantity BETWEEN 0 AND ordered_base_quantity");
        }
    }
}
