using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CustomerCreditPreference : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "preference_until",
                table: "farmer_credit_profiles",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "preferred_monthly_rate",
                table: "farmer_credit_profiles",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "preferred_months",
                table: "farmer_credit_profiles",
                type: "integer",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_farmer_credit_profiles_preference",
                table: "farmer_credit_profiles",
                sql: "(preference_until IS NOT NULL) = (preferred_monthly_rate IS NOT NULL OR preferred_months IS NOT NULL) AND (preferred_monthly_rate IS NULL OR preferred_monthly_rate BETWEEN 0 AND 1.64) AND (preferred_months IS NULL OR preferred_months IN (2,3,6,9,12))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_farmer_credit_profiles_preference",
                table: "farmer_credit_profiles");

            migrationBuilder.DropColumn(
                name: "preference_until",
                table: "farmer_credit_profiles");

            migrationBuilder.DropColumn(
                name: "preferred_monthly_rate",
                table: "farmer_credit_profiles");

            migrationBuilder.DropColumn(
                name: "preferred_months",
                table: "farmer_credit_profiles");
        }
    }
}
