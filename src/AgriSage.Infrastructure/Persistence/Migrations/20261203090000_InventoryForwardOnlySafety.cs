using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AgriSage.Infrastructure.Persistence.Migrations;

// A rollback to the preceding inventory schema cannot represent reversed receipts and can discard
// posted ledger references. Refuse automatic downgrades before any earlier Down is executed.
[DbContext(typeof(AgriSageDbContext))]
[Migration("20261203090000_InventoryForwardOnlySafety")]
public sealed class InventoryForwardOnlySafety : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) { }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $$ BEGIN
            RAISE EXCEPTION USING ERRCODE = 'P0001', MESSAGE =
                'Inventory downgrade is unsupported; restore a verified pre-upgrade backup or deploy a compatible forward fix.';
        END $$;
        """);
}
