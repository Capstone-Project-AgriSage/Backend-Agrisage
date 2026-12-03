using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InventoryOperationsPhaseThree : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_goods_receipts_status",
                table: "goods_receipts");

            migrationBuilder.CreateSequence(
                name: "inventory_movement_number_seq");
            migrationBuilder.Sql("""
                SELECT setval('inventory_movement_number_seq',
                    COALESCE(MAX(substring(movement_number FROM '^SM-[0-9]+-([0-9]+)$')::bigint), 0) + 1, false)
                FROM stock_movements
                WHERE length(split_part(movement_number, '-', 2)) = 8
                    AND length(split_part(movement_number, '-', 3)) BETWEEN 1 AND 18;
                DROP INDEX ux_goods_receipts_invoice_delivery;
                CREATE UNIQUE INDEX ux_goods_receipts_invoice_delivery
                ON goods_receipts (store_id, supplier_id, lower(btrim(supplier_invoice_number)), lower(btrim(supplier_delivery_reference)))
                WHERE deleted_at IS NULL AND status NOT IN ('CANCELLED', 'REVERSED')
                    AND supplier_invoice_number IS NOT NULL AND supplier_delivery_reference IS NOT NULL;
                """);

            migrationBuilder.AddColumn<long>(
                name: "max_stock_level_base",
                table: "store_products",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "goods_receipt_item_id",
                table: "stock_movement_items",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_store_products_max_stock_level",
                table: "store_products",
                sql: "max_stock_level_base IS NULL OR (max_stock_level_base >= 0 AND (min_stock_level_base IS NULL OR max_stock_level_base >= min_stock_level_base))");

            migrationBuilder.CreateIndex(
                name: "ix_stock_movements_store_id_posted_at",
                table: "stock_movements",
                columns: new[] { "store_id", "posted_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_stock_movement_items_goods_receipt_item_id",
                table: "stock_movement_items",
                column: "goods_receipt_item_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_goods_receipts_status",
                table: "goods_receipts",
                sql: "status IN ('DRAFT', 'CONFIRMED', 'CANCELLED', 'REVERSED')");

            migrationBuilder.AddForeignKey(
                name: "fk_stock_movement_items_goods_receipt_item_id",
                table: "stock_movement_items",
                column: "goods_receipt_item_id",
                principalTable: "goods_receipt_items",
                principalColumn: "id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP INDEX ux_goods_receipts_invoice_delivery;
                CREATE UNIQUE INDEX ux_goods_receipts_invoice_delivery
                ON goods_receipts (store_id, supplier_id, lower(btrim(supplier_invoice_number)), lower(btrim(supplier_delivery_reference)))
                WHERE deleted_at IS NULL AND status <> 'CANCELLED'
                    AND supplier_invoice_number IS NOT NULL AND supplier_delivery_reference IS NOT NULL;
                """);
            migrationBuilder.DropForeignKey(
                name: "fk_stock_movement_items_goods_receipt_item_id",
                table: "stock_movement_items");

            migrationBuilder.DropCheckConstraint(
                name: "ck_store_products_max_stock_level",
                table: "store_products");

            migrationBuilder.DropIndex(
                name: "ix_stock_movements_store_id_posted_at",
                table: "stock_movements");

            migrationBuilder.DropIndex(
                name: "ix_stock_movement_items_goods_receipt_item_id",
                table: "stock_movement_items");

            migrationBuilder.DropCheckConstraint(
                name: "ck_goods_receipts_status",
                table: "goods_receipts");

            migrationBuilder.DropColumn(
                name: "max_stock_level_base",
                table: "store_products");

            migrationBuilder.DropColumn(
                name: "goods_receipt_item_id",
                table: "stock_movement_items");

            migrationBuilder.DropSequence(
                name: "inventory_movement_number_seq");

            migrationBuilder.AddCheckConstraint(
                name: "ck_goods_receipts_status",
                table: "goods_receipts",
                sql: "status IN ('DRAFT', 'CONFIRMED', 'CANCELLED')");
        }
    }
}
