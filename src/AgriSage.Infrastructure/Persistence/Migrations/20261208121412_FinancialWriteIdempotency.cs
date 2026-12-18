using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FinancialWriteIdempotency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "bank_transaction_code",
                table: "payments",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "financial_write_operations",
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
                    table.PrimaryKey("pk_financial_write_operations", x => x.id);
                    table.ForeignKey(
                        name: "fk_financial_write_operations_actor_id",
                        column: x => x.actor_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_financial_write_operations_store_id",
                        column: x => x.store_id,
                        principalTable: "stores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_payments_store_id_bank_transaction_code",
                table: "payments",
                columns: new[] { "store_id", "bank_transaction_code" },
                unique: true,
                filter: "bank_transaction_code IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_financial_write_operations_store_id_operation_request_key",
                table: "financial_write_operations",
                columns: new[] { "store_id", "operation", "request_key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // A rollback must not discard durable retry protection or bank transaction identities.
            migrationBuilder.Sql(@"
DO $$ BEGIN
    IF EXISTS (SELECT 1 FROM financial_write_operations)
       OR EXISTS (SELECT 1 FROM payments WHERE bank_transaction_code IS NOT NULL) THEN
        RAISE EXCEPTION 'Financial operation history exists; use a forward migration instead of dropping replay or bank transaction identities.';
    END IF;
END $$;");

            migrationBuilder.DropTable(
                name: "financial_write_operations");

            migrationBuilder.DropIndex(
                name: "ux_payments_store_id_bank_transaction_code",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "bank_transaction_code",
                table: "payments");
        }
    }
}
