using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LotPackagingInventory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "packaging_kind",
                table: "inventory_reservation_items",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "UNVERIFIED");

            migrationBuilder.AddColumn<long>(
                name: "loose_base_quantity",
                table: "inventory_lot_balances",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "stock_packaging_conversion",
                table: "inventory_lot_balances",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "stock_packaging_id",
                table: "inventory_lot_balances",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "whole_package_count",
                table: "inventory_lot_balances",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "whole_reserved_base_quantity",
                table: "inventory_lot_balances",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.InsertData(
                table: "permissions",
                columns: new[] { "id", "code", "is_active", "is_delegable", "module", "name" },
                values: new object[,]
                {
                    { new Guid("7b04b3d6-62cc-4e60-a9e0-902612040001"), "INVENTORY.CONFIRM_PACKAGING", true, true, "INVENTORY", "Đối chiếu đóng gói" },
                    { new Guid("7b04b3d6-62cc-4e60-a9e0-902612040002"), "INVENTORY.OPEN_PACKAGES", true, true, "INVENTORY", "Mở bao nguyên" }
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_inventory_reservation_items_packaging_kind",
                table: "inventory_reservation_items",
                sql: "packaging_kind IN ('BASE', 'WHOLE', 'LOOSE', 'UNVERIFIED')");

            migrationBuilder.CreateIndex(
                name: "ix_inventory_lot_balances_stock_packaging_id",
                table: "inventory_lot_balances",
                column: "stock_packaging_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_inventory_lot_balances_packaging_counts",
                table: "inventory_lot_balances",
                sql: "(whole_package_count IS NULL AND loose_base_quantity IS NULL) OR (stock_packaging_id IS NOT NULL AND whole_package_count >= 0 AND loose_base_quantity >= 0 AND whole_package_count::numeric * stock_packaging_conversion + loose_base_quantity = quantity_on_hand)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_inventory_lot_balances_packaging_counts_together",
                table: "inventory_lot_balances",
                sql: "(whole_package_count IS NULL) = (loose_base_quantity IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_inventory_lot_balances_packaging_identity",
                table: "inventory_lot_balances",
                sql: "(stock_packaging_id IS NULL AND stock_packaging_conversion IS NULL) OR (stock_packaging_id IS NOT NULL AND stock_packaging_conversion IS NOT NULL AND stock_packaging_conversion > 1)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_inventory_lot_balances_packaging_reservation",
                table: "inventory_lot_balances",
                sql: "whole_reserved_base_quantity >= 0 AND whole_reserved_base_quantity <= quantity_reserved AND (whole_package_count IS NULL OR (whole_reserved_base_quantity <= whole_package_count::numeric * stock_packaging_conversion AND quantity_reserved - whole_reserved_base_quantity <= loose_base_quantity))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_inventory_lot_balances_whole_reservation_multiple",
                table: "inventory_lot_balances",
                sql: "whole_reserved_base_quantity = 0 OR (stock_packaging_conversion IS NOT NULL AND stock_packaging_conversion > 1 AND whole_reserved_base_quantity % stock_packaging_conversion = 0)");

            migrationBuilder.AddForeignKey(
                name: "fk_inventory_lot_balances_stock_packaging_id",
                table: "inventory_lot_balances",
                column: "stock_packaging_id",
                principalTable: "product_packagings",
                principalColumn: "id");
            migrationBuilder.Sql("""
                INSERT INTO role_permissions (id, role_id, permission_id, is_granted, created_at, updated_at)
                SELECT gen_random_uuid(), r.id, p.id, true, now(), now()
                FROM roles r CROSS JOIN permissions p
                WHERE p.code IN ('INVENTORY.CONFIRM_PACKAGING', 'INVENTORY.OPEN_PACKAGES')
                  AND (r.code IN ('ADMIN', 'STORE_OWNER') OR (r.code = 'SALES_STAFF' AND p.code = 'INVENTORY.OPEN_PACKAGES'))
                ON CONFLICT (role_id, permission_id) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            DO $$ BEGIN
                RAISE EXCEPTION USING ERRCODE = 'P0001', MESSAGE =
                    'Lot packaging downgrade is unsupported; preserve physical packaging and deploy a compatible forward fix.';
            END $$;
            """);
    }
}