using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public class StocktakeApprovalMigrationTests
{
    [Fact]
    public void Migration_converts_historical_approvals_before_restricting_status_values()
    {
        var operations = new StocktakeApprovalWorkflow().UpOperations;
        Assert.IsType<DropCheckConstraintOperation>(operations[0]);
        var column = Assert.IsType<AddColumnOperation>(operations[1]);
        Assert.Equal("recount_reason", column.Name);
        Assert.True(column.IsNullable);
        var sql = Assert.IsType<SqlOperation>(operations[2]);
        Assert.Contains("SET status = 'APPROVED' WHERE status = 'COMPLETED'", sql.Sql);
        var constraint = Assert.IsType<AddCheckConstraintOperation>(operations[3]);
        Assert.Contains("'PENDING_APPROVAL'", constraint.Sql);
        Assert.Contains("'RECOUNT_REQUIRED'", constraint.Sql);
        Assert.DoesNotContain("'COMPLETED'", constraint.Sql);
        Assert.DoesNotContain(operations, op => op is DropTableOperation or DropColumnOperation);
    }
}
