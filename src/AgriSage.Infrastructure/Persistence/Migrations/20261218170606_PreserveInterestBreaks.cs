using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PreserveInterestBreaks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly[]>(
                name: "exempt_month_starts",
                table: "debt_entries",
                type: "date[]",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT FROM debt_entries WHERE cardinality(exempt_month_starts) > 0) THEN
                        RAISE EXCEPTION 'Restore the compatible snapshot to preserve interest breaks';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropColumn(
                name: "exempt_month_starts",
                table: "debt_entries");
        }
    }
}
