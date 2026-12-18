using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StaffDiscountLimit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "staff_max_discount_percent",
                table: "stores",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                defaultValue: 5m);

            migrationBuilder.AddCheckConstraint(
                name: "ck_stores_staff_max_discount_percent",
                table: "stores",
                sql: "staff_max_discount_percent BETWEEN 0 AND 100");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_stores_staff_max_discount_percent",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "staff_max_discount_percent",
                table: "stores");
        }
    }
}
