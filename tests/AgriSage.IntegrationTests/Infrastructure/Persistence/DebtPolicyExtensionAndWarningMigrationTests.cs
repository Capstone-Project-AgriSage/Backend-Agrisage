using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public sealed class DebtPolicyExtensionAndWarningMigrationTests
{
    [Fact]
    public void Adds_only_nullable_settings_and_bounds_without_changing_existing_policies()
    {
        var operations = new DebtPolicyExtensionAndWarning().UpOperations;
        Assert.All(operations, op => Assert.True(op is AddColumnOperation or AddCheckConstraintOperation));
        var columns = operations.OfType<AddColumnOperation>().ToArray();
        Assert.Equal(2, columns.Length);
        Assert.All(columns, c => { Assert.Equal("store_debt_policies", c.Table); Assert.True(c.IsNullable); Assert.Null(c.DefaultValue); });
        Assert.Equal(new[] { "credit_suspension_warning_days", "max_extension_days_per_rollover" }, columns.Select(c => c.Name).Order().ToArray());
        var checks = operations.OfType<AddCheckConstraintOperation>().ToArray();
        Assert.Equal(2, checks.Length);
        Assert.Contains(checks, c => c.Sql.Contains("BETWEEN 1 AND 365"));
        Assert.Contains(checks, c => c.Sql.Contains("BETWEEN 1 AND 1095"));
    }
}
