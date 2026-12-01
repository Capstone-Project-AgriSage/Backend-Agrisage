using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AgriSage.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AgriSageDbContext))]
[Migration("20261201090000_ExchangeStaffDefaults")]
public sealed class ExchangeStaffDefaults : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        WITH added AS (
            INSERT INTO role_permissions (id, role_id, permission_id, is_granted, created_at, updated_at)
            SELECT md5('ExchangeStaffDefaults:' || r.id::text || ':' || p.id::text)::uuid,
                r.id, p.id, TRUE, now(), now()
            FROM roles r CROSS JOIN permissions p
            WHERE r.code = 'SALES_STAFF' AND r.deleted_at IS NULL
                AND p.code IN ('EXCHANGES.APPROVE', 'EXCHANGES.COMPLETE_INSPECTION', 'EXCHANGES.COMPLETE')
            ON CONFLICT (role_id, permission_id) DO NOTHING
            RETURNING role_id
        )
        UPDATE roles SET version = version + 1, updated_at = now()
        WHERE id IN (SELECT role_id FROM added);
        """);

    // Only remove the rows this migration inserted. Existing role grants and member overrides survive.
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        WITH removed AS (
            DELETE FROM role_permissions rp USING roles r, permissions p
            WHERE rp.role_id = r.id AND rp.permission_id = p.id AND r.code = 'SALES_STAFF'
                AND p.code IN ('EXCHANGES.APPROVE', 'EXCHANGES.COMPLETE_INSPECTION', 'EXCHANGES.COMPLETE')
                AND rp.id = md5('ExchangeStaffDefaults:' || r.id::text || ':' || p.id::text)::uuid
            RETURNING rp.role_id
        )
        UPDATE roles SET version = version + 1, updated_at = now()
        WHERE id IN (SELECT role_id FROM removed);
        """);
}
