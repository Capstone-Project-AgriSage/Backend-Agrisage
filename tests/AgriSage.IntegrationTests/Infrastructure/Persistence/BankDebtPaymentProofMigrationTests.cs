using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public class BankDebtPaymentProofMigrationTests
{
    [Fact]
    public void Proof_migration_only_adds_nullable_photo_url_and_preserves_legacy_receipts()
    {
        var column = Assert.IsType<AddColumnOperation>(Assert.Single(new BankDebtPaymentProof().UpOperations));
        Assert.Equal("payments", column.Table);
        Assert.Equal("proof_file_url", column.Name);
        Assert.Equal(1000, column.MaxLength);
        Assert.True(column.IsNullable);
        Assert.Null(column.DefaultValue);
        var down = Assert.IsType<DropColumnOperation>(Assert.Single(new BankDebtPaymentProof().DownOperations));
        Assert.Equal(column.Table, down.Table);
        Assert.Equal(column.Name, down.Name);
    }
}
