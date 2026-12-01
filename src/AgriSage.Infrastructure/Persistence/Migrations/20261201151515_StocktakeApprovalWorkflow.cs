using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StocktakeApprovalWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_stocktakes_status",
                table: "stocktakes");

            migrationBuilder.AddColumn<string>(
                name: "recount_reason",
                table: "stocktakes",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.Sql("UPDATE stocktakes SET status = 'APPROVED' WHERE status = 'COMPLETED';");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stocktakes_status",
                table: "stocktakes",
                sql: "status IN ('DRAFT', 'IN_PROGRESS', 'APPROVED', 'CANCELLED', 'PENDING_APPROVAL', 'RECOUNT_REQUIRED')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_stocktakes_status",
                table: "stocktakes");

            migrationBuilder.DropColumn(
                name: "recount_reason",
                table: "stocktakes");

            migrationBuilder.Sql("UPDATE stocktakes SET status = CASE WHEN status = 'APPROVED' THEN 'COMPLETED' ELSE 'IN_PROGRESS' END WHERE status IN ('APPROVED', 'PENDING_APPROVAL', 'RECOUNT_REQUIRED');");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stocktakes_status",
                table: "stocktakes",
                sql: "status IN ('DRAFT', 'IN_PROGRESS', 'COMPLETED', 'CANCELLED')");
        }
    }
}
