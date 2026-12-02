using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReplenishmentOrderTerms : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "minimum_order_quantity_base",
                table: "store_products",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "order_multiple_base",
                table: "store_products",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "preferred_supplier_id",
                table: "store_products",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "replenishment_method",
                table: "store_products",
                type: "character varying(12)",
                maxLength: 12,
                nullable: false,
                defaultValue: "MIN_MAX");

            // Existing products without a fixed target previously calculated it from sales history.
            migrationBuilder.Sql("UPDATE store_products SET replenishment_method = 'DEMAND_BASED' WHERE target_stock_level_base IS NULL;");

            migrationBuilder.CreateIndex(
                name: "ix_store_products_preferred_supplier_id",
                table: "store_products",
                column: "preferred_supplier_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_store_product_order_terms",
                table: "store_products",
                sql: "replenishment_method IN ('MIN_MAX', 'DEMAND_BASED') AND (minimum_order_quantity_base IS NULL OR minimum_order_quantity_base > 0) AND (order_multiple_base IS NULL OR order_multiple_base > 0)");

            migrationBuilder.AddForeignKey(
                name: "fk_store_products_preferred_supplier_id",
                table: "store_products",
                column: "preferred_supplier_id",
                principalTable: "suppliers",
                principalColumn: "id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_store_products_preferred_supplier_id",
                table: "store_products");

            migrationBuilder.DropIndex(
                name: "ix_store_products_preferred_supplier_id",
                table: "store_products");

            migrationBuilder.DropCheckConstraint(
                name: "ck_store_product_order_terms",
                table: "store_products");

            migrationBuilder.DropColumn(
                name: "minimum_order_quantity_base",
                table: "store_products");

            migrationBuilder.DropColumn(
                name: "order_multiple_base",
                table: "store_products");

            migrationBuilder.DropColumn(
                name: "preferred_supplier_id",
                table: "store_products");

            migrationBuilder.DropColumn(
                name: "replenishment_method",
                table: "store_products");
        }
    }
}
