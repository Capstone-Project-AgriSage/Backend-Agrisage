using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SalesFulfillmentCod : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(name: "ck_orders_status", table: "orders");
            migrationBuilder.AddCheckConstraint(name: "ck_orders_status", table: "orders", sql: "status IN ('PENDING_CONFIRMATION', 'CONFIRMED', 'PREPARING', 'READY_FOR_FULFILLMENT', 'PARTIALLY_FULFILLED', 'COMPLETED', 'CANCELLED', 'PARTIALLY_CANCELLED', 'OUT_FOR_DELIVERY')");
            migrationBuilder.DropCheckConstraint(
                name: "ck_orders_customer_settlement",
                table: "orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_orders_settlement_type",
                table: "orders");

            migrationBuilder.DropIndex(
                name: "ux_debt_entries_fulfillment_source",
                table: "debt_entries");

            migrationBuilder.AddColumn<Guid>(
                name: "issue_stock_movement_id",
                table: "deliveries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "stock_returned_at",
                table: "deliveries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "cod_collections",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false),
                    delivery_id = table.Column<Guid>(type: "uuid", nullable: false),
                    delivery_attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    driver_member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    remitted_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false, defaultValue: 0m),
                    collected_by = table.Column<Guid>(type: "uuid", nullable: false),
                    collected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cod_collections", x => x.id);
                    table.CheckConstraint("ck_cod_collections_amount", "amount > 0 AND remitted_amount >= 0 AND remitted_amount <= amount");
                    table.ForeignKey(
                        name: "fk_cod_collections_collected_by",
                        column: x => x.collected_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cod_collections_deleted_by",
                        column: x => x.deleted_by,
                        principalTable: "users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_cod_collections_delivery_attempt_id",
                        column: x => x.delivery_attempt_id,
                        principalTable: "delivery_attempts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cod_collections_delivery_id",
                        column: x => x.delivery_id,
                        principalTable: "deliveries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cod_collections_driver_member_id",
                        column: x => x.driver_member_id,
                        principalTable: "store_members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cod_collections_payment_id",
                        column: x => x.payment_id,
                        principalTable: "payments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cod_collections_store_id",
                        column: x => x.store_id,
                        principalTable: "stores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "cod_remittances",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    collection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    received_by = table.Column<Guid>(type: "uuid", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cod_remittances", x => x.id);
                    table.CheckConstraint("ck_cod_remittances_amount", "amount > 0");
                    table.ForeignKey(
                        name: "fk_cod_remittances_collection_id",
                        column: x => x.collection_id,
                        principalTable: "cod_collections",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cod_remittances_deleted_by",
                        column: x => x.deleted_by,
                        principalTable: "users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_cod_remittances_received_by",
                        column: x => x.received_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_orders_cod_delivery_only",
                table: "orders",
                sql: "settlement_type <> 'COD' OR fulfillment_type = 'DELIVERY'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_orders_customer_settlement",
                table: "orders",
                sql: "(customer_type = 'REGISTERED' AND farmer_profile_id IS NOT NULL) OR (customer_type = 'WALK_IN' AND farmer_profile_id IS NULL AND settlement_type IN ('FULL_PAYMENT', 'COD'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_orders_settlement_type",
                table: "orders",
                sql: "settlement_type IN ('FULL_PAYMENT', 'CREDIT', 'COD')");

            migrationBuilder.CreateIndex(
                name: "ix_deliveries_issue_stock_movement_id",
                table: "deliveries",
                column: "issue_stock_movement_id");

            migrationBuilder.CreateIndex(
                name: "ux_debt_entries_delivery_attempt_id",
                table: "debt_entries",
                column: "delivery_attempt_id",
                unique: true,
                filter: "delivery_attempt_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_debt_entries_fulfillment_source",
                table: "debt_entries",
                column: "source_stock_movement_id",
                unique: true,
                filter: "source_stock_movement_id IS NOT NULL AND delivery_attempt_id IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_cod_collections_delivery_id",
                table: "cod_collections",
                column: "delivery_id");

            migrationBuilder.CreateIndex(
                name: "ix_cod_collections_driver_member_id",
                table: "cod_collections",
                column: "driver_member_id");

            migrationBuilder.CreateIndex(
                name: "ix_cod_collections_store_id_driver_member_id_collected_at",
                table: "cod_collections",
                columns: new[] { "store_id", "driver_member_id", "collected_at" });

            migrationBuilder.CreateIndex(
                name: "ux_cod_collections_delivery_attempt_id",
                table: "cod_collections",
                column: "delivery_attempt_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_cod_collections_payment_id",
                table: "cod_collections",
                column: "payment_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_cod_remittances_collection_id",
                table: "cod_remittances",
                column: "collection_id");

            migrationBuilder.AddForeignKey(
                name: "fk_deliveries_issue_stock_movement_id",
                table: "deliveries",
                column: "issue_stock_movement_id",
                principalTable: "stock_movements",
                principalColumn: "id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                IF EXISTS (SELECT 1 FROM orders WHERE settlement_type = 'COD')
                    OR EXISTS (SELECT 1 FROM deliveries WHERE issue_stock_movement_id IS NOT NULL)
                    OR EXISTS (SELECT 1 FROM cod_collections)
                THEN RAISE EXCEPTION 'Sales fulfillment history exists; use a forward migration instead of dropping ledgers.';
                END IF;
                END $$;
                """);
            migrationBuilder.DropForeignKey(
                name: "fk_deliveries_issue_stock_movement_id",
                table: "deliveries");

            migrationBuilder.DropCheckConstraint(name: "ck_orders_status", table: "orders");
            migrationBuilder.AddCheckConstraint(name: "ck_orders_status", table: "orders", sql: "status IN ('PENDING_CONFIRMATION', 'CONFIRMED', 'PREPARING', 'READY_FOR_FULFILLMENT', 'PARTIALLY_FULFILLED', 'COMPLETED', 'CANCELLED', 'PARTIALLY_CANCELLED')");
            migrationBuilder.DropTable(
                name: "cod_remittances");

            migrationBuilder.DropTable(
                name: "cod_collections");

            migrationBuilder.DropCheckConstraint(
                name: "ck_orders_cod_delivery_only",
                table: "orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_orders_customer_settlement",
                table: "orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_orders_settlement_type",
                table: "orders");

            migrationBuilder.DropIndex(
                name: "ix_deliveries_issue_stock_movement_id",
                table: "deliveries");

            migrationBuilder.DropIndex(
                name: "ux_debt_entries_delivery_attempt_id",
                table: "debt_entries");

            migrationBuilder.DropIndex(
                name: "ux_debt_entries_fulfillment_source",
                table: "debt_entries");

            migrationBuilder.DropColumn(
                name: "issue_stock_movement_id",
                table: "deliveries");

            migrationBuilder.DropColumn(
                name: "stock_returned_at",
                table: "deliveries");

            migrationBuilder.AddCheckConstraint(
                name: "ck_orders_customer_settlement",
                table: "orders",
                sql: "(customer_type = 'REGISTERED' AND farmer_profile_id IS NOT NULL) OR (customer_type = 'WALK_IN' AND farmer_profile_id IS NULL AND settlement_type = 'FULL_PAYMENT')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_orders_settlement_type",
                table: "orders",
                sql: "settlement_type IN ('FULL_PAYMENT', 'CREDIT')");

            migrationBuilder.CreateIndex(
                name: "ux_debt_entries_fulfillment_source",
                table: "debt_entries",
                column: "source_stock_movement_id",
                unique: true,
                filter: "source_stock_movement_id IS NOT NULL");
        }
    }
}
