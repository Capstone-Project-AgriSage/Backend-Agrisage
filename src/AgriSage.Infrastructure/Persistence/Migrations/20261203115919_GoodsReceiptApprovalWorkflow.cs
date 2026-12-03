using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GoodsReceiptApprovalWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_goods_receipts_status",
                table: "goods_receipts");

            migrationBuilder.AddColumn<string>(
                name: "rejection_reason",
                table: "goods_receipts",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_goods_receipts_status",
                table: "goods_receipts",
                sql: "status IN ('DRAFT', 'CONFIRMED', 'CANCELLED', 'REVERSED', 'PENDING_APPROVAL', 'REJECTED')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM goods_receipts
                        WHERE status IN ('PENDING_APPROVAL', 'REJECTED') OR rejection_reason IS NOT NULL) THEN
                        RAISE EXCEPTION 'Cannot remove the goods receipt approval workflow while it contains review data.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_goods_receipts_status",
                table: "goods_receipts");

            migrationBuilder.DropColumn(
                name: "rejection_reason",
                table: "goods_receipts");

            migrationBuilder.AddCheckConstraint(
                name: "ck_goods_receipts_status",
                table: "goods_receipts",
                sql: "status IN ('DRAFT', 'CONFIRMED', 'CANCELLED', 'REVERSED')");
        }
    }
}
