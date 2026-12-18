using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public sealed class FinancialWriteIdempotencyMigrationTests
{
    [Fact]
    public void Adds_only_nullable_bank_code_replay_table_and_unique_indexes_without_rewriting_history()
    {
        var operations = new FinancialWriteIdempotency().UpOperations;
        var downGuard = Assert.IsType<SqlOperation>(new FinancialWriteIdempotency().DownOperations[0]);
        Assert.Contains("RAISE EXCEPTION", downGuard.Sql);
        Assert.All(operations, op => Assert.True(op is AddColumnOperation or CreateTableOperation or CreateIndexOperation));
        var column = Assert.Single(operations.OfType<AddColumnOperation>());
        Assert.Equal("payments", column.Table);
        Assert.Equal("bank_transaction_code", column.Name);
        Assert.True(column.IsNullable);
        var table = Assert.Single(operations.OfType<CreateTableOperation>());
        Assert.Equal("financial_write_operations", table.Name);
        Assert.All(table.ForeignKeys, fk => Assert.Equal(Microsoft.EntityFrameworkCore.Migrations.ReferentialAction.Restrict, fk.OnDelete));
        var unique = operations.OfType<CreateIndexOperation>().Where(i => i.IsUnique).ToArray();
        Assert.Equal(2, unique.Length);
        Assert.Contains(unique, i => i.Table == "financial_write_operations" && i.Columns.SequenceEqual(["store_id", "operation", "request_key"]));
        Assert.Contains(unique, i => i.Table == "payments" && i.Filter == "bank_transaction_code IS NOT NULL");
    }
}
