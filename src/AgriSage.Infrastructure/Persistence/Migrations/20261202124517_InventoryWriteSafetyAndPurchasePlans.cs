using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InventoryWriteSafetyAndPurchasePlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "purchase_plan_id",
                table: "goods_receipts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "supplier_delivery_reference",
                table: "goods_receipts",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "inventory_write_operations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    request_key = table.Column<Guid>(type: "uuid", nullable: false),
                    request_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    result_id = table.Column<Guid>(type: "uuid", nullable: false),
                    related_result_id = table.Column<Guid>(type: "uuid", nullable: true),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inventory_write_operations", x => x.id);
                    table.ForeignKey(
                        name: "fk_inventory_write_operations_actor_id",
                        column: x => x.actor_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_inventory_write_operations_store_id",
                        column: x => x.store_id,
                        principalTable: "stores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "purchase_plans",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supplier_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    expected_on = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    ordered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purchase_plans", x => x.id);
                    table.CheckConstraint("ck_purchase_plans_status", "status IN ('DRAFT', 'ORDERED', 'PARTIALLY_RECEIVED', 'COMPLETED', 'CANCELLED')");
                    table.ForeignKey(
                        name: "fk_purchase_plans_created_by",
                        column: x => x.created_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_purchase_plans_store_id",
                        column: x => x.store_id,
                        principalTable: "stores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_purchase_plans_supplier_id",
                        column: x => x.supplier_id,
                        principalTable: "suppliers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "purchase_plan_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    purchase_plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    store_product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_packaging_id = table.Column<Guid>(type: "uuid", nullable: false),
                    purchase_quantity = table.Column<long>(type: "bigint", nullable: false),
                    conversion_to_base = table.Column<long>(type: "bigint", nullable: false),
                    ordered_base_quantity = table.Column<long>(type: "bigint", nullable: false),
                    received_base_quantity = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purchase_plan_lines", x => x.id);
                    table.CheckConstraint("ck_purchase_plan_lines_quantities", "purchase_quantity > 0 AND conversion_to_base > 0 AND ordered_base_quantity > 0 AND received_base_quantity BETWEEN 0 AND ordered_base_quantity");
                    table.ForeignKey(
                        name: "fk_purchase_plan_lines_product_packaging_id",
                        column: x => x.product_packaging_id,
                        principalTable: "product_packagings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_purchase_plan_lines_purchase_plan_id",
                        column: x => x.purchase_plan_id,
                        principalTable: "purchase_plans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_purchase_plan_lines_store_product_id",
                        column: x => x.store_product_id,
                        principalTable: "store_products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_goods_receipts_purchase_plan_id",
                table: "goods_receipts",
                column: "purchase_plan_id");

            migrationBuilder.CreateIndex(
                name: "ux_inventory_write_operations_store_id_actor_id_operation_reque",
                table: "inventory_write_operations",
                columns: new[] { "store_id", "actor_id", "operation", "request_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_purchase_plan_lines_product_packaging_id",
                table: "purchase_plan_lines",
                column: "product_packaging_id");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_plan_lines_store_product_id",
                table: "purchase_plan_lines",
                column: "store_product_id");

            migrationBuilder.CreateIndex(
                name: "ux_purchase_plan_lines_purchase_plan_id_store_product_id",
                table: "purchase_plan_lines",
                columns: new[] { "purchase_plan_id", "store_product_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_purchase_plans_store_id_status_expected_on",
                table: "purchase_plans",
                columns: new[] { "store_id", "status", "expected_on" });

            migrationBuilder.CreateIndex(
                name: "ix_purchase_plans_supplier_id",
                table: "purchase_plans",
                column: "supplier_id");

            migrationBuilder.AddForeignKey(
                name: "fk_goods_receipts_purchase_plan_id",
                table: "goods_receipts",
                column: "purchase_plan_id",
                principalTable: "purchase_plans",
                principalColumn: "id");

            // Existing receipts have no delivery reference. They are checked under the store lock so legacy
            // duplicates can be reviewed without blocking this migration or changing posted documents.
            migrationBuilder.Sql("""
                CREATE UNIQUE INDEX ux_goods_receipts_invoice_delivery
                ON goods_receipts (store_id, supplier_id, lower(btrim(supplier_invoice_number)), lower(btrim(supplier_delivery_reference)))
                WHERE deleted_at IS NULL AND status <> 'CANCELLED'
                    AND supplier_invoice_number IS NOT NULL AND supplier_delivery_reference IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX ux_goods_receipts_invoice_delivery;");
            migrationBuilder.DropForeignKey(
                name: "fk_goods_receipts_purchase_plan_id",
                table: "goods_receipts");

            migrationBuilder.DropTable(
                name: "inventory_write_operations");

            migrationBuilder.DropTable(
                name: "purchase_plan_lines");

            migrationBuilder.DropTable(
                name: "purchase_plans");

            migrationBuilder.DropIndex(
                name: "ix_goods_receipts_purchase_plan_id",
                table: "goods_receipts");

            migrationBuilder.DropColumn(
                name: "purchase_plan_id",
                table: "goods_receipts");

            migrationBuilder.DropColumn(
                name: "supplier_delivery_reference",
                table: "goods_receipts");
        }
    }
}
