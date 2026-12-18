using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DebtExtensionRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "debt_extension_requests",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false),
                    debt_entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    farmer_profile_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason_code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decision_note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_debt_extension_requests", x => x.id);
                    table.ForeignKey(
                        name: "fk_debt_extension_requests_debt_entry_id",
                        column: x => x.debt_entry_id,
                        principalTable: "debt_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_debt_extension_requests_decided_by",
                        column: x => x.decided_by,
                        principalTable: "users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_debt_extension_requests_farmer_profile_id",
                        column: x => x.farmer_profile_id,
                        principalTable: "farmer_profiles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_debt_extension_requests_requested_by",
                        column: x => x.requested_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_debt_extension_requests_store_id",
                        column: x => x.store_id,
                        principalTable: "stores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_debt_extension_requests_debt_entry_id",
                table: "debt_extension_requests",
                column: "debt_entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_debt_extension_requests_farmer_profile_id_requested_at",
                table: "debt_extension_requests",
                columns: new[] { "farmer_profile_id", "requested_at" });

            migrationBuilder.CreateIndex(
                name: "ix_debt_extension_requests_store_id_status_requested_at",
                table: "debt_extension_requests",
                columns: new[] { "store_id", "status", "requested_at" });

            migrationBuilder.CreateIndex(
                name: "ux_debt_extension_requests_debt_entry_id",
                table: "debt_extension_requests",
                column: "debt_entry_id",
                unique: true,
                filter: "status = 'PENDING'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "debt_extension_requests");
        }
    }
}
