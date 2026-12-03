using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StocktakeSetup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "assigned_to",
                table: "stocktakes",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "blind_counting",
                table: "stocktakes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "category_id",
                table: "stocktakes",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "include_empty_lots",
                table: "stocktakes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "reason",
                table: "stocktakes",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid[]>(
                name: "scope_product_ids",
                table: "stocktakes",
                type: "uuid[]",
                nullable: true);

            // Existing drafts did not keep their scope. Preserve their products instead of expanding to the whole store.
            migrationBuilder.Sql("""
                UPDATE stocktakes AS s
                SET scope_product_ids = ARRAY(
                        SELECT DISTINCT l.store_product_id
                        FROM stocktake_items i JOIN inventory_lots l ON l.id = i.inventory_lot_id
                        WHERE i.stocktake_id = s.id AND i.deleted_at IS NULL),
                    include_empty_lots = EXISTS (
                        SELECT 1 FROM stocktake_items i
                        WHERE i.stocktake_id = s.id AND i.deleted_at IS NULL AND i.system_quantity_snapshot = 0)
                WHERE s.status = 'DRAFT' AND s.deleted_at IS NULL;
                """);

            migrationBuilder.CreateIndex(
                name: "ix_stocktakes_category_id",
                table: "stocktakes",
                column: "category_id");

            migrationBuilder.AddForeignKey(
                name: "fk_stocktakes_assigned_to",
                table: "stocktakes",
                column: "assigned_to",
                principalTable: "users",
                principalColumn: "id");

            migrationBuilder.AddForeignKey(
                name: "fk_stocktakes_category_id",
                table: "stocktakes",
                column: "category_id",
                principalTable: "categories",
                principalColumn: "id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_stocktakes_assigned_to",
                table: "stocktakes");

            migrationBuilder.DropForeignKey(
                name: "fk_stocktakes_category_id",
                table: "stocktakes");

            migrationBuilder.DropIndex(
                name: "ix_stocktakes_category_id",
                table: "stocktakes");

            migrationBuilder.DropColumn(
                name: "assigned_to",
                table: "stocktakes");

            migrationBuilder.DropColumn(
                name: "blind_counting",
                table: "stocktakes");

            migrationBuilder.DropColumn(
                name: "category_id",
                table: "stocktakes");

            migrationBuilder.DropColumn(
                name: "include_empty_lots",
                table: "stocktakes");

            migrationBuilder.DropColumn(
                name: "reason",
                table: "stocktakes");

            migrationBuilder.DropColumn(
                name: "scope_product_ids",
                table: "stocktakes");
        }
    }
}
