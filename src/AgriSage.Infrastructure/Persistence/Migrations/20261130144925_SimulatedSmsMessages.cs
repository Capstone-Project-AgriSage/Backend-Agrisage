using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SimulatedSmsMessages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "simulated_sms_messages",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    destination = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    purpose = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    code = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    text = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_simulated_sms_messages", x => x.id);
                });

            migrationBuilder.InsertData(
                table: "permissions",
                columns: new[] { "id", "code", "is_active", "is_delegable", "module", "name" },
                values: new object[] { new Guid("521edc97-d1a8-4629-95fd-2f2d5a0f2efe"), "SYSTEM_MESSAGES.READ", true, false, "SYSTEM_MESSAGES", "Xem" });

            // Role default of the new permission (same shape as DebtFollowUps): ADMIN only, the codes it shows can confirm a
            // phone or reset a password. Existing role decisions are kept; re-running is harmless.
            migrationBuilder.Sql("""
                INSERT INTO role_permissions (id, role_id, permission_id, is_granted, created_at, updated_at)
                SELECT gen_random_uuid(), r.id, '521edc97-d1a8-4629-95fd-2f2d5a0f2efe'::uuid, TRUE, now(), now()
                FROM roles r
                WHERE r.code = 'ADMIN' AND r.deleted_at IS NULL
                ON CONFLICT (role_id, permission_id) DO NOTHING;
                """);

            migrationBuilder.CreateIndex(
                name: "ix_simulated_sms_messages_sent_at",
                table: "simulated_sms_messages",
                column: "sent_at",
                descending: new bool[0]);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "simulated_sms_messages");

            // role_permissions and store_member_permissions reference permissions with RESTRICT: remove their grants first.
            migrationBuilder.Sql("""
                DELETE FROM store_member_permissions WHERE permission_id = '521edc97-d1a8-4629-95fd-2f2d5a0f2efe'::uuid;
                DELETE FROM role_permissions WHERE permission_id = '521edc97-d1a8-4629-95fd-2f2d5a0f2efe'::uuid;
                """);

            migrationBuilder.DeleteData(
                table: "permissions",
                keyColumn: "id",
                keyValue: new Guid("521edc97-d1a8-4629-95fd-2f2d5a0f2efe"));
        }
    }
}
