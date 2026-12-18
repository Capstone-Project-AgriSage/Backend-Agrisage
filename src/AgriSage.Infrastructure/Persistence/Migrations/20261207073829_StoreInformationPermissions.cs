using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StoreInformationPermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "permissions",
                columns: new[] { "id", "code", "is_active", "is_delegable", "module", "name" },
                values: new object[,]
                {
                    { new Guid("16e8d5aa-c3d9-4e62-9944-d8c4d6b8f81b"), "STORE.UPDATE", true, false, "STORE", "Sửa thông tin cửa hàng" },
                    { new Guid("61c8349f-9fa9-4472-9bb8-b5b96aa849b6"), "STORE.READ", true, true, "STORE", "Xem thông tin cửa hàng" }
                });

            // Role defaults of the new permissions (same shape as CropSeasonDebtPermissions): ADMIN and STORE_OWNER get both,
            // SALES_STAFF only reads. Existing role/member decisions are kept; re-running is harmless.
            migrationBuilder.Sql("""
                INSERT INTO role_permissions (id, role_id, permission_id, is_granted, created_at, updated_at)
                SELECT gen_random_uuid(), r.id, defaults.permission_id, TRUE, now(), now()
                FROM (VALUES
                    ('ADMIN', '61c8349f-9fa9-4472-9bb8-b5b96aa849b6'::uuid),
                    ('STORE_OWNER', '61c8349f-9fa9-4472-9bb8-b5b96aa849b6'::uuid),
                    ('SALES_STAFF', '61c8349f-9fa9-4472-9bb8-b5b96aa849b6'::uuid),
                    ('ADMIN', '16e8d5aa-c3d9-4e62-9944-d8c4d6b8f81b'::uuid),
                    ('STORE_OWNER', '16e8d5aa-c3d9-4e62-9944-d8c4d6b8f81b'::uuid)
                ) AS defaults(role_code, permission_id)
                JOIN roles r ON r.code = defaults.role_code AND r.deleted_at IS NULL
                ON CONFLICT (role_id, permission_id) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // role_permissions and store_member_permissions reference permissions with RESTRICT: remove their grants first.
            migrationBuilder.Sql("""
                DELETE FROM store_member_permissions WHERE permission_id IN (
                    '61c8349f-9fa9-4472-9bb8-b5b96aa849b6'::uuid, '16e8d5aa-c3d9-4e62-9944-d8c4d6b8f81b'::uuid);
                DELETE FROM role_permissions WHERE permission_id IN (
                    '61c8349f-9fa9-4472-9bb8-b5b96aa849b6'::uuid, '16e8d5aa-c3d9-4e62-9944-d8c4d6b8f81b'::uuid);
                """);

            migrationBuilder.DeleteData(
                table: "permissions",
                keyColumn: "id",
                keyValue: new Guid("16e8d5aa-c3d9-4e62-9944-d8c4d6b8f81b"));

            migrationBuilder.DeleteData(
                table: "permissions",
                keyColumn: "id",
                keyValue: new Guid("61c8349f-9fa9-4472-9bb8-b5b96aa849b6"));
        }
    }
}
