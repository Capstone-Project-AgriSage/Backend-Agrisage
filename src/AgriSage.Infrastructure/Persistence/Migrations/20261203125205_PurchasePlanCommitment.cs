using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PurchasePlanCommitment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_purchase_plans_status",
                table: "purchase_plans");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "committed_at",
                table: "purchase_plans",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "note",
                table: "purchase_plans",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "plan_number",
                table: "purchase_plans",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "estimated_unit_cost",
                table: "purchase_plan_lines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.Sql("""
                WITH numbered AS (
                    SELECT id, to_char(created_at AT TIME ZONE 'Asia/Ho_Chi_Minh', 'YYYYMMDD') AS day,
                        row_number() OVER (PARTITION BY store_id, (created_at AT TIME ZONE 'Asia/Ho_Chi_Minh')::date
                            ORDER BY created_at, id)::text AS sequence
                    FROM purchase_plans
                )
                UPDATE purchase_plans p
                SET plan_number = 'KH-' || n.day || '-' || lpad(n.sequence, greatest(4, length(n.sequence)), '0'),
                    committed_at = p.ordered_at
                FROM numbered n WHERE n.id = p.id;
                """);

            migrationBuilder.AlterColumn<string>(
                name: "plan_number", table: "purchase_plans", type: "character varying(50)", maxLength: 50, nullable: false,
                oldClrType: typeof(string), oldType: "character varying(50)", oldMaxLength: 50, oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_purchase_plans_store_id_plan_number",
                table: "purchase_plans",
                columns: new[] { "store_id", "plan_number" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_purchase_plans_status",
                table: "purchase_plans",
                sql: "status IN ('DRAFT', 'COMMITTED', 'ORDERED', 'PARTIALLY_RECEIVED', 'COMPLETED', 'CANCELLED')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_purchase_plan_lines_estimated_unit_cost",
                table: "purchase_plan_lines",
                sql: "estimated_unit_cost >= 0");

            migrationBuilder.Sql("""
                WITH added AS (
                    INSERT INTO role_permissions (id, role_id, permission_id, is_granted, created_at, updated_at)
                    SELECT md5('PurchasePlanCommitment:' || r.id::text || ':' || p.id::text)::uuid,
                        r.id, p.id, TRUE, now(), now()
                    FROM roles r CROSS JOIN permissions p
                    WHERE r.code = 'SALES_STAFF' AND r.deleted_at IS NULL AND p.code = 'REPLENISHMENT.READ'
                    ON CONFLICT (role_id, permission_id) DO NOTHING
                    RETURNING role_id
                )
                UPDATE roles SET version = version + 1, updated_at = now() WHERE id IN (SELECT role_id FROM added);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM purchase_plans WHERE status = 'COMMITTED' OR note IS NOT NULL)
                        OR EXISTS (SELECT 1 FROM purchase_plan_lines WHERE estimated_unit_cost IS NOT NULL) THEN
                        RAISE EXCEPTION 'The previous schema cannot preserve the current purchase plan data.';
                    END IF;
                END $$;
                WITH removed AS (
                    DELETE FROM role_permissions rp USING roles r, permissions p
                    WHERE rp.role_id = r.id AND rp.permission_id = p.id AND r.code = 'SALES_STAFF' AND p.code = 'REPLENISHMENT.READ'
                        AND rp.id = md5('PurchasePlanCommitment:' || r.id::text || ':' || p.id::text)::uuid
                    RETURNING rp.role_id
                )
                UPDATE roles SET version = version + 1, updated_at = now() WHERE id IN (SELECT role_id FROM removed);
                """);

            migrationBuilder.DropIndex(
                name: "ux_purchase_plans_store_id_plan_number",
                table: "purchase_plans");

            migrationBuilder.DropCheckConstraint(
                name: "ck_purchase_plans_status",
                table: "purchase_plans");

            migrationBuilder.DropCheckConstraint(
                name: "ck_purchase_plan_lines_estimated_unit_cost",
                table: "purchase_plan_lines");

            migrationBuilder.DropColumn(
                name: "committed_at",
                table: "purchase_plans");

            migrationBuilder.DropColumn(
                name: "note",
                table: "purchase_plans");

            migrationBuilder.DropColumn(
                name: "plan_number",
                table: "purchase_plans");

            migrationBuilder.DropColumn(
                name: "estimated_unit_cost",
                table: "purchase_plan_lines");

            migrationBuilder.AddCheckConstraint(
                name: "ck_purchase_plans_status",
                table: "purchase_plans",
                sql: "status IN ('DRAFT', 'ORDERED', 'PARTIALLY_RECEIVED', 'COMPLETED', 'CANCELLED')");
        }
    }
}
