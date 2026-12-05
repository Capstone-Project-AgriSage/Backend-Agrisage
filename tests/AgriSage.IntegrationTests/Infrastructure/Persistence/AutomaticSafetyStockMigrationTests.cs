using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public sealed class AutomaticSafetyStockMigrationTests
{
    [Fact]
    public void Automatic_safety_is_opt_in_and_preserves_existing_manual_settings()
    {
        var migration = new AutomaticSafetyStock();
        var column = Assert.IsType<AddColumnOperation>(Assert.Single(migration.UpOperations));
        Assert.Equal("store_products", column.Table);
        Assert.Equal("auto_safety_stock", column.Name);
        Assert.Equal(typeof(bool), column.ClrType);
        Assert.False(column.IsNullable);
        Assert.Equal(false, column.DefaultValue);
        var down = Assert.IsType<DropColumnOperation>(Assert.Single(migration.DownOperations));
        Assert.Equal(column.Name, down.Name);
    }
}
