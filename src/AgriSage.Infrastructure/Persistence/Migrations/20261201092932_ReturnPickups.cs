using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReturnPickups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "pickup_address_id",
                table: "sales_returns",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "receive_method",
                table: "sales_returns",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "CUSTOMER_DROP_OFF");

            migrationBuilder.CreateTable(
                name: "sales_return_pickups",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sales_return_id = table.Column<Guid>(type: "uuid", nullable: false),
                    assigned_to_member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    contact_name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    contact_phone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    address_line = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ward = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    district = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    province = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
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
                    table.CheckConstraint("ck_sales_return_pickups_cancelled", "status <> 'CANCELLED' OR cancelled_at IS NOT NULL");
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
                    { new Guid("adb13963-4188-44b8-a97d-42ec4e2a4d4e"), "RETURN_PICKUPS.READ", true, true, "RETURN_PICKUPS", "Xem" },
                    { new Guid("db98a55b-0d14-4f80-b27c-0bb1ff3b9087"), "RETURN_PICKUPS.ASSIGN", true, true, "RETURN_PICKUPS", "Giao việc lấy hàng" }
                });

            // Role defaults of the new permissions (same shape as DebtFollowUps): ASSIGN for the store team, READ and COMPLETE
            // also for DELIVERY_STAFF (who see only their own pickups). Existing role decisions are kept; re-running is harmless.
            migrationBuilder.Sql("""
                INSERT INTO role_permissions (id, role_id, permission_id, is_granted, created_at, updated_at)
                SELECT gen_random_uuid(), r.id, defaults.permission_id, TRUE, now(), now()
                FROM (VALUES
                    ('ADMIN', 'db98a55b-0d14-4f80-b27c-0bb1ff3b9087'::uuid),
                    ('STORE_OWNER', 'db98a55b-0d14-4f80-b27c-0bb1ff3b9087'::uuid),
                    ('SALES_STAFF', 'db98a55b-0d14-4f80-b27c-0bb1ff3b9087'::uuid),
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
                name: "ix_sales_returns_pickup_address_id",
                table: "sales_returns",
                column: "pickup_address_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_returns_receive_method",
                table: "sales_returns",
                sql: "receive_method IN ('CUSTOMER_DROP_OFF', 'STORE_PICKUP')");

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

            migrationBuilder.AddForeignKey(
                name: "fk_sales_returns_pickup_address_id",
                table: "sales_returns",
                column: "pickup_address_id",
                principalTable: "user_addresses",
                principalColumn: "id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_sales_returns_pickup_address_id",
                table: "sales_returns");

            migrationBuilder.DropTable(
                name: "sales_return_pickups");

            migrationBuilder.DropIndex(
                name: "ix_sales_returns_pickup_address_id",
                table: "sales_returns");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_returns_receive_method",
                table: "sales_returns");

            // role_permissions and store_member_permissions reference permissions with RESTRICT: remove their grants first.
            migrationBuilder.Sql("""
                DELETE FROM store_member_permissions WHERE permission_id IN ('db98a55b-0d14-4f80-b27c-0bb1ff3b9087'::uuid, '1dca42f1-84e5-4b64-94cb-b6d03b81f007'::uuid, 'adb13963-4188-44b8-a97d-42ec4e2a4d4e'::uuid);
                DELETE FROM role_permissions WHERE permission_id IN ('db98a55b-0d14-4f80-b27c-0bb1ff3b9087'::uuid, '1dca42f1-84e5-4b64-94cb-b6d03b81f007'::uuid, 'adb13963-4188-44b8-a97d-42ec4e2a4d4e'::uuid);
                """);

            migrationBuilder.DeleteData(
                table: "permissions",
                keyColumn: "id",
                keyValue: new Guid("1dca42f1-84e5-4b64-94cb-b6d03b81f007"));

            migrationBuilder.DeleteData(
                table: "permissions",
                keyColumn: "id",
                keyValue: new Guid("adb13963-4188-44b8-a97d-42ec4e2a4d4e"));

            migrationBuilder.DeleteData(
                table: "permissions",
                keyColumn: "id",
                keyValue: new Guid("db98a55b-0d14-4f80-b27c-0bb1ff3b9087"));

            migrationBuilder.DropColumn(
                name: "pickup_address_id",
                table: "sales_returns");

            migrationBuilder.DropColumn(
                name: "receive_method",
                table: "sales_returns");
        }
    }
}
