using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReturnPickupAttempts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sales_return_pickups",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sales_return_id = table.Column<Guid>(type: "uuid", nullable: false),
                    assigned_to_member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    scheduled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    picked_up_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    proof_image_url = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    failed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    failure_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_by = table.Column<Guid>(type: "uuid", nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sales_return_pickups", x => x.id);
                    table.CheckConstraint("ck_sales_return_pickups_cancelled", "status <> 'CANCELLED' OR (cancelled_at IS NOT NULL AND cancel_reason IS NOT NULL)");
                    table.CheckConstraint("ck_sales_return_pickups_failed", "status <> 'FAILED' OR (failed_at IS NOT NULL AND failure_reason IS NOT NULL)");
                    table.CheckConstraint("ck_sales_return_pickups_picked_up", "status <> 'PICKED_UP' OR (picked_up_at IS NOT NULL AND proof_image_url IS NOT NULL)");
                    table.CheckConstraint("ck_sales_return_pickups_status", "status IN ('ASSIGNED', 'PICKED_UP', 'FAILED', 'CANCELLED')");
                    table.ForeignKey(
                        name: "fk_sales_return_pickups_assigned_to_member_id",
                        column: x => x.assigned_to_member_id,
                        principalTable: "store_members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_sales_return_pickups_cancelled_by",
                        column: x => x.cancelled_by,
                        principalTable: "users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_sales_return_pickups_created_by",
                        column: x => x.created_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_sales_return_pickups_deleted_by",
                        column: x => x.deleted_by,
                        principalTable: "users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_sales_return_pickups_sales_return_id",
                        column: x => x.sales_return_id,
                        principalTable: "sales_returns",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_sales_return_pickups_store_id",
                        column: x => x.store_id,
                        principalTable: "stores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "permissions",
                columns: new[] { "id", "code", "is_active", "is_delegable", "module", "name" },
                values: new object[,]
                {
                    { new Guid("1dca42f1-84e5-4b64-94cb-b6d03b81f007"), "RETURN_PICKUPS.COMPLETE", true, true, "RETURN_PICKUPS", "Hoàn tất" },
                    { new Guid("adb13963-4188-44b8-a97d-42ec4e2a4d4e"), "RETURN_PICKUPS.READ", true, true, "RETURN_PICKUPS", "Xem" }
                });

            // Role defaults of the two new permissions (PermissionCatalog); a grant someone already changed is kept.
            migrationBuilder.Sql("""
                INSERT INTO role_permissions (id, role_id, permission_id, is_granted, created_at, updated_at)
                SELECT gen_random_uuid(), r.id, defaults.permission_id, TRUE, now(), now()
                FROM (VALUES
                    ('ADMIN', '1dca42f1-84e5-4b64-94cb-b6d03b81f007'::uuid),
                    ('STORE_OWNER', '1dca42f1-84e5-4b64-94cb-b6d03b81f007'::uuid),
                    ('SALES_STAFF', '1dca42f1-84e5-4b64-94cb-b6d03b81f007'::uuid),
                    ('DELIVERY_STAFF', '1dca42f1-84e5-4b64-94cb-b6d03b81f007'::uuid),
                    ('ADMIN', 'adb13963-4188-44b8-a97d-42ec4e2a4d4e'::uuid),
                    ('STORE_OWNER', 'adb13963-4188-44b8-a97d-42ec4e2a4d4e'::uuid),
                    ('SALES_STAFF', 'adb13963-4188-44b8-a97d-42ec4e2a4d4e'::uuid),
                    ('DELIVERY_STAFF', 'adb13963-4188-44b8-a97d-42ec4e2a4d4e'::uuid)
                ) AS defaults(role_code, permission_id)
                JOIN roles r ON r.code = defaults.role_code AND r.deleted_at IS NULL
                ON CONFLICT (role_id, permission_id) DO NOTHING;
                """);

            migrationBuilder.CreateIndex(
                name: "ix_sales_return_pickups_assigned_to_member_id_status",
                table: "sales_return_pickups",
                columns: new[] { "assigned_to_member_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_sales_return_pickups_sales_return_id",
                table: "sales_return_pickups",
                column: "sales_return_id");

            migrationBuilder.CreateIndex(
                name: "ix_sales_return_pickups_store_id",
                table: "sales_return_pickups",
                column: "store_id");

            migrationBuilder.CreateIndex(
                name: "ux_sales_return_pickups_open",
                table: "sales_return_pickups",
                column: "sales_return_id",
                unique: true,
                filter: "status IN ('ASSIGNED', 'PICKED_UP') AND deleted_at IS NULL");

            // A return assigned under ReturnCollection (one assignee column, no attempts) and still waiting for the
            // goods becomes one ASSIGNED attempt, so the staff member sees it and the receive rule can be met.
            migrationBuilder.Sql("""
                INSERT INTO sales_return_pickups (id, store_id, sales_return_id, assigned_to_member_id, status,
                    created_by, created_at, updated_at)
                SELECT gen_random_uuid(), r.store_id, r.id, r.pickup_assigned_store_member_id, 'ASSIGNED',
                    r.pickup_assigned_by, r.pickup_assigned_at, r.pickup_assigned_at
                FROM sales_returns r
                WHERE r.status = 'APPROVED' AND r.collection_method = 'STAFF_PICKUP'
                    AND r.pickup_assigned_store_member_id IS NOT NULL AND r.deleted_at IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sales_return_pickups");

            migrationBuilder.Sql("""
                DELETE FROM store_member_permissions WHERE permission_id IN ('1dca42f1-84e5-4b64-94cb-b6d03b81f007'::uuid, 'adb13963-4188-44b8-a97d-42ec4e2a4d4e'::uuid);
                DELETE FROM role_permissions WHERE permission_id IN ('1dca42f1-84e5-4b64-94cb-b6d03b81f007'::uuid, 'adb13963-4188-44b8-a97d-42ec4e2a4d4e'::uuid);
                """);

            migrationBuilder.DeleteData(
                table: "permissions",
                keyColumn: "id",
                keyValue: new Guid("1dca42f1-84e5-4b64-94cb-b6d03b81f007"));

            migrationBuilder.DeleteData(
                table: "permissions",
                keyColumn: "id",
                keyValue: new Guid("adb13963-4188-44b8-a97d-42ec4e2a4d4e"));
        }
    }
}
