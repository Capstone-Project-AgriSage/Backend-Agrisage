using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ManualDebtEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "incurred_on",
                table: "debt_entries",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_opening_debt",
                table: "debt_entries",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "proof_file_url",
                table: "debt_entries",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_debt_entries_incurred_date",
                table: "debt_entries",
                sql: "incurred_on IS NULL OR incurred_on <= due_date");

            migrationBuilder.AddCheckConstraint(
                name: "ck_debt_entries_manual_evidence",
                table: "debt_entries",
                sql: "NOT is_opening_debt OR (incurred_on IS NOT NULL AND proof_file_url IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_debt_entries_incurred_date",
                table: "debt_entries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_debt_entries_manual_evidence",
                table: "debt_entries");

            migrationBuilder.DropColumn(
                name: "incurred_on",
                table: "debt_entries");

            migrationBuilder.DropColumn(
                name: "is_opening_debt",
                table: "debt_entries");

            migrationBuilder.DropColumn(
                name: "proof_file_url",
                table: "debt_entries");
        }
    }
}
