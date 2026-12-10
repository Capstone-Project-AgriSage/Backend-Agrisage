using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StaffStockDisposalPermission : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "permissions",
                columns: new[] { "id", "code", "is_active", "is_delegable", "module", "name" },
                values: new object[] { new Guid("13c9f632-f4da-40de-9db9-98ef61211001"), "STOCK_DISPOSALS.CREATE", true, true, "INVENTORY", "Lập phiếu xuất hủy chờ duyệt" });
            migrationBuilder.Sql("""
                INSERT INTO role_permissions (id, role_id, permission_id, is_granted, created_at, updated_at)
                SELECT gen_random_uuid(), r.id, '13c9f632-f4da-40de-9db9-98ef61211001'::uuid, TRUE, now(), now()
                FROM roles r WHERE r.code IN ('ADMIN', 'STORE_OWNER', 'SALES_STAFF') AND r.deleted_at IS NULL
                ON CONFLICT (role_id, permission_id) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM store_member_permissions WHERE permission_id = '13c9f632-f4da-40de-9db9-98ef61211001'::uuid;
                DELETE FROM role_permissions WHERE permission_id = '13c9f632-f4da-40de-9db9-98ef61211001'::uuid;
                """);
            migrationBuilder.DeleteData(
                table: "permissions",
                keyColumn: "id",
                keyValue: new Guid("13c9f632-f4da-40de-9db9-98ef61211001"));
        }
    }
}
