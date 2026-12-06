using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public sealed class SharedCropSeasonCalendarMigrationTests
{
    [Fact]
    public void Legacy_calendars_are_backfilled_before_the_constraint_without_changing_debt_dates()
    {
        var operations = new SharedCropSeasonCalendar().UpOperations.ToList();
        Assert.Equal(3, operations.OfType<AddColumnOperation>().Count());
        var backfill = Assert.Single(operations.OfType<SqlOperation>(), sql => sql.Sql.StartsWith("UPDATE"));
        Assert.Contains("starts_on = order_window_start, ends_on = harvest_end", backfill.Sql);
        var check = Assert.Single(operations.OfType<AddCheckConstraintOperation>());
        Assert.True(operations.IndexOf(backfill) < operations.IndexOf(check));
        Assert.Contains("starts_on <= harvest_start", check.Sql);
        Assert.Contains("ends_on >= harvest_end", check.Sql);
        Assert.DoesNotContain(operations, op => op is DropColumnOperation or DropTableOperation);
    }
}
