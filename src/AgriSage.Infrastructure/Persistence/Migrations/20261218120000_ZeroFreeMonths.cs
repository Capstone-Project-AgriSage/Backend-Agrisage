using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AgriSage.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AgriSageDbContext))]
[Migration("20261218120000_ZeroFreeMonths")]
public sealed class ZeroFreeMonths : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => SetMinimum(migrationBuilder, 0);

    // PostgreSQL validates existing rows. Fail atomically rather than rewrite any zero-month tier.
    protected override void Down(MigrationBuilder migrationBuilder) => SetMinimum(migrationBuilder, 1);

    private static void SetMinimum(MigrationBuilder builder, int minimum)
    {
        const string name = "ck_credit_tiers_interest_free_months";
        builder.DropCheckConstraint(name, "credit_tiers");
        builder.AddCheckConstraint(name, "credit_tiers", $"interest_free_months BETWEEN {minimum} AND 3");
    }
}
