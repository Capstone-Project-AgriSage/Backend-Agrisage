using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public sealed class CreditInterestPolicyMigrationTests
{
    [Fact]
    public void Adds_only_the_two_rates_and_the_interest_free_months_with_the_approved_defaults()
    {
        var operations = new CreditInterestPolicy().UpOperations;
        Assert.All(operations, op => Assert.True(op is AddColumnOperation or AddCheckConstraintOperation));
        Assert.Equal(
        [
            ("credit_tiers", "interest_free_months", (object?)1),
            ("store_debt_policies", "monthly_interest_rate", 1m),
            ("store_debt_policies", "overdue_monthly_rate", 1.5m)
        ], operations.OfType<AddColumnOperation>().OrderBy(c => c.Name).Select(c => (c.Table, c.Name, c.DefaultValue)));
        Assert.Equal(["credit_tiers", "store_debt_policies"], operations.OfType<AddCheckConstraintOperation>().Select(c => c.Table).Order());
    }
}
