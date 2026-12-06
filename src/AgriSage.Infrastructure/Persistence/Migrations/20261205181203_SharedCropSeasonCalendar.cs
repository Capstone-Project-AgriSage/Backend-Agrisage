using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SharedCropSeasonCalendar : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "ends_on",
                table: "crop_seasons",
                type: "date",
                nullable: false,
                defaultValue: new DateOnly(1, 1, 1));

            migrationBuilder.AddColumn<string>(
                name: "region",
                table: "crop_seasons",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "starts_on",
                table: "crop_seasons",
                type: "date",
                nullable: false,
                defaultValue: new DateOnly(1, 1, 1));

            // Preserve existing debt windows and harvests; the new calendar initially spans both.
            migrationBuilder.Sql("UPDATE crop_seasons SET starts_on = order_window_start, ends_on = harvest_end;");
            migrationBuilder.Sql("ALTER TABLE crop_seasons ALTER COLUMN starts_on DROP DEFAULT, ALTER COLUMN ends_on DROP DEFAULT;");

            migrationBuilder.AddCheckConstraint(
                name: "ck_crop_seasons_calendar",
                table: "crop_seasons",
                sql: "starts_on <= harvest_start AND ends_on >= harvest_end AND ends_on >= starts_on");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_crop_seasons_calendar",
                table: "crop_seasons");

            migrationBuilder.DropColumn(
                name: "ends_on",
                table: "crop_seasons");

            migrationBuilder.DropColumn(
                name: "region",
                table: "crop_seasons");

            migrationBuilder.DropColumn(
                name: "starts_on",
                table: "crop_seasons");
        }
    }
}
