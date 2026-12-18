using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GoodsReceiptQualityInspection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "quality_note",
                table: "goods_receipt_items",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "rejected_quantity",
                table: "goods_receipt_items",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddCheckConstraint(
                name: "ck_goods_receipt_items_rejected_quantity",
                table: "goods_receipt_items",
                sql: "rejected_quantity >= 0 AND rejected_quantity <= received_quantity");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DO $$ BEGIN IF EXISTS (SELECT 1 FROM goods_receipt_items WHERE rejected_quantity <> 0 OR quality_note IS NOT NULL) THEN RAISE EXCEPTION 'Cannot remove receipt quality data. Use a forward migration.'; END IF; END $$;");
            migrationBuilder.DropCheckConstraint(
                name: "ck_goods_receipt_items_rejected_quantity",
                table: "goods_receipt_items");

            migrationBuilder.DropColumn(
                name: "quality_note",
                table: "goods_receipt_items");

            migrationBuilder.DropColumn(
                name: "rejected_quantity",
                table: "goods_receipt_items");
        }
    }
}
