using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SeasonalRuleItemPriority : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "priority",
                table: "inventory_seasonal_rule_items",
                type: "character varying(6)",
                maxLength: 6,
                nullable: false,
                defaultValue: "MEDIUM");

            migrationBuilder.AddCheckConstraint(
                name: "ck_inventory_seasonal_rule_items_priority",
                table: "inventory_seasonal_rule_items",
                sql: "priority IN ('LOW', 'MEDIUM', 'HIGH')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_inventory_seasonal_rule_items_priority",
                table: "inventory_seasonal_rule_items");

            migrationBuilder.DropColumn(
                name: "priority",
                table: "inventory_seasonal_rule_items");
        }
    }
}
