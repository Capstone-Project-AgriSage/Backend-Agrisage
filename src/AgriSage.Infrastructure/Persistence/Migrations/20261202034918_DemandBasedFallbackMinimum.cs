using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DemandBasedFallbackMinimum : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "fallback_min_stock_level_base",
                table: "store_products",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_store_product_fallback_min_stock",
                table: "store_products",
                sql: "fallback_min_stock_level_base IS NULL OR fallback_min_stock_level_base >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_store_product_fallback_min_stock",
                table: "store_products");

            migrationBuilder.DropColumn(
                name: "fallback_min_stock_level_base",
                table: "store_products");
        }
    }
}
