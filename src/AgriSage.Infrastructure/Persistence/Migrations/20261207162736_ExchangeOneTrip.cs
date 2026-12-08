using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExchangeOneTrip : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_exchanges_completion",
                table: "sales_exchanges");

            migrationBuilder.AddColumn<Guid>(
                name: "door_decided_by",
                table: "sales_exchanges",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "door_failure_reason",
                table: "sales_exchanges",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "door_proof_url",
                table: "sales_exchanges",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "one_trip",
                table: "sales_exchanges",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "original_settlement",
                table: "sales_exchanges",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "payment_due_at",
                table: "sales_exchanges",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "payment_reminded_at",
                table: "sales_exchanges",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_exchanges_completion",
                table: "sales_exchanges",
                sql: "(status = 'COMPLETED' AND replacement_order_id IS NOT NULL AND completed_at IS NOT NULL AND settlement_reference IS NOT NULL AND difference IS NOT NULL) OR (status <> 'COMPLETED' AND (replacement_order_id IS NULL OR one_trip) AND completed_at IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_exchanges_door_refusal",
                table: "sales_exchanges",
                sql: "(door_failure_reason IS NULL AND door_proof_url IS NULL) OR (status = 'REJECTED' AND one_trip AND door_failure_reason IS NOT NULL AND door_proof_url IS NOT NULL AND door_decided_by IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_exchanges_one_trip_method",
                table: "sales_exchanges",
                sql: "NOT one_trip OR method = 'AT_HOME'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_exchanges_original_settlement",
                table: "sales_exchanges",
                sql: "original_settlement IN ('CREDIT', 'ONLINE', 'CASH')");

            migrationBuilder.AddForeignKey(
                name: "fk_sales_exchanges_door_decided_by",
                table: "sales_exchanges",
                column: "door_decided_by",
                principalTable: "users",
                principalColumn: "id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // One-trip exchanges keep their replacement order while not completed; the old CHECK cannot hold them, and
            // their door decisions would be lost. Refuse to downgrade once any exists.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM sales_exchanges WHERE one_trip OR original_settlement IS NOT NULL) THEN
                        RAISE EXCEPTION 'ExchangeOneTrip cannot be rolled back: exchanges recorded under the 2026-12-07 rules exist.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropForeignKey(
                name: "fk_sales_exchanges_door_decided_by",
                table: "sales_exchanges");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_exchanges_completion",
                table: "sales_exchanges");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_exchanges_door_refusal",
                table: "sales_exchanges");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_exchanges_one_trip_method",
                table: "sales_exchanges");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_exchanges_original_settlement",
                table: "sales_exchanges");

            migrationBuilder.DropColumn(
                name: "door_decided_by",
                table: "sales_exchanges");

            migrationBuilder.DropColumn(
                name: "door_failure_reason",
                table: "sales_exchanges");

            migrationBuilder.DropColumn(
                name: "door_proof_url",
                table: "sales_exchanges");

            migrationBuilder.DropColumn(
                name: "one_trip",
                table: "sales_exchanges");

            migrationBuilder.DropColumn(
                name: "original_settlement",
                table: "sales_exchanges");

            migrationBuilder.DropColumn(
                name: "payment_due_at",
                table: "sales_exchanges");

            migrationBuilder.DropColumn(
                name: "payment_reminded_at",
                table: "sales_exchanges");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_exchanges_completion",
                table: "sales_exchanges",
                sql: "(status = 'COMPLETED' AND replacement_order_id IS NOT NULL AND completed_at IS NOT NULL AND settlement_reference IS NOT NULL AND difference IS NOT NULL) OR (status <> 'COMPLETED' AND replacement_order_id IS NULL AND completed_at IS NULL)");
        }
    }
}
