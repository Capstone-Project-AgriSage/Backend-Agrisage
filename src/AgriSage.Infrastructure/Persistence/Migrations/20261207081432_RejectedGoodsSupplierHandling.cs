using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RejectedGoodsSupplierHandling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "replacement_requested_quantity",
                table: "goods_receipt_items",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "returned_rejected_quantity",
                table: "goods_receipt_items",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddCheckConstraint(
                name: "ck_goods_receipt_items_replacement_requested_quantity",
                table: "goods_receipt_items",
                sql: "replacement_requested_quantity >= 0 AND replacement_requested_quantity <= returned_rejected_quantity");

            migrationBuilder.AddCheckConstraint(
                name: "ck_goods_receipt_items_returned_rejected_quantity",
                table: "goods_receipt_items",
                sql: "returned_rejected_quantity >= 0 AND returned_rejected_quantity <= rejected_quantity");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DO $$ BEGIN IF EXISTS (SELECT 1 FROM goods_receipt_items WHERE returned_rejected_quantity > 0 OR replacement_requested_quantity > 0) THEN RAISE EXCEPTION 'Cannot remove rejected goods handling history. Use a forward migration.'; END IF; END $$;");
            migrationBuilder.DropCheckConstraint(
                name: "ck_goods_receipt_items_replacement_requested_quantity",
                table: "goods_receipt_items");

            migrationBuilder.DropCheckConstraint(
                name: "ck_goods_receipt_items_returned_rejected_quantity",
                table: "goods_receipt_items");

            migrationBuilder.DropColumn(
                name: "replacement_requested_quantity",
                table: "goods_receipt_items");

            migrationBuilder.DropColumn(
                name: "returned_rejected_quantity",
                table: "goods_receipt_items");
        }
    }
}
