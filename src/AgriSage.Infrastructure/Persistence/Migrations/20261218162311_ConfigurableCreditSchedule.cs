using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ConfigurableCreditSchedule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "schedule_rules",
                table: "store_debt_policies",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "accepted_schedule",
                table: "orders",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "accepted_tier_id",
                table: "orders",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                  IF EXISTS (SELECT 1 FROM orders WHERE accepted_schedule IS NOT NULL OR accepted_tier_id IS NOT NULL)
                     OR EXISTS (SELECT 1 FROM store_debt_policies WHERE schedule_rules IS NOT NULL) THEN
                    RAISE EXCEPTION 'Credit schedule data exists. Restore a verified backup instead of dropping snapshots.';
                  END IF;
                END $$;
                """);
            migrationBuilder.DropColumn(
                name: "schedule_rules",
                table: "store_debt_policies");

            migrationBuilder.DropColumn(
                name: "accepted_schedule",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "accepted_tier_id",
                table: "orders");
        }
    }
}
