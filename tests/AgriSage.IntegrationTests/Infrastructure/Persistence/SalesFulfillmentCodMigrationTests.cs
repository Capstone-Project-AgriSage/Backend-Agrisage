using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public sealed class SalesFulfillmentCodMigrationTests
{
    [Fact]
    public void Target_model_retains_debt_extension_and_selected_payment_tables()
    {
        var tables = new SalesFulfillmentCod().TargetModel.GetEntityTypes()
            .Select(entity => entity.GetTableName()).ToHashSet();
        Assert.Contains("debt_extension_requests", tables);
        Assert.Contains("payment_debt_selections", tables);
        Assert.Contains("cod_collections", tables);
        Assert.Contains("cod_remittances", tables);
    }

    [Fact]
    public void Preserves_history_expands_cod_and_scopes_debt_idempotency_by_attempt()
    {
        var migration = new SalesFulfillmentCod();
        var operations = migration.UpOperations;
        Assert.DoesNotContain(operations, o => o is DropTableOperation or DropColumnOperation or SqlOperation);
        Assert.All(operations.OfType<AddColumnOperation>(), c => Assert.True(c.IsNullable));
        Assert.Equal(new[] { "cod_collections", "cod_remittances" }, operations.OfType<CreateTableOperation>().Select(t => t.Name));
        Assert.Contains(operations.OfType<CreateIndexOperation>(), i => i.IsUnique && i.Table == "debt_entries" && i.Filter == "delivery_attempt_id IS NOT NULL");
        Assert.Contains("RAISE EXCEPTION", Assert.IsType<SqlOperation>(migration.DownOperations[0]).Sql);
    }
}
