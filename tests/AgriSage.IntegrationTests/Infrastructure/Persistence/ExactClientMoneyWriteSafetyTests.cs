using AgriSage.Infrastructure.Persistence.Migrations;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public sealed class ExactClientMoneyWriteSafetyTests
{
    [CreditDbFact]
    public async Task Up_down_up_preserves_history_and_guards_new_money_without_rounding_cost()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        using var scope = fixture.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSage.Infrastructure.Persistence.AgriSageDbContext>();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261214153000_WholeDongWriteSafety", token);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE money_boundary_probe(id integer PRIMARY KEY, amount numeric(18,2), cost numeric(20,6), note text);
            CREATE TRIGGER whole_vnd_write BEFORE INSERT OR UPDATE ON money_boundary_probe
              FOR EACH ROW EXECUTE FUNCTION agrisage_validate_whole_vnd('amount');
            INSERT INTO money_boundary_probe VALUES (1,9999999999999999,16.666667,'legacy');
            """, token);
        await migrator.MigrateAsync(cancellationToken: token);
        await db.Database.ExecuteSqlRawAsync("UPDATE money_boundary_probe SET note='preserved' WHERE id=1", token);
        await db.Database.ExecuteSqlRawAsync("INSERT INTO money_boundary_probe VALUES(2,9007199254740991,0.000001,'safe')", token);
        foreach (var statement in new[] {
            "INSERT INTO money_boundary_probe VALUES(3,9007199254740992,0,'unsafe')",
            "INSERT INTO money_boundary_probe VALUES(3,-9007199254740992,0,'unsafe')",
            "UPDATE money_boundary_probe SET amount=9007199254740992 WHERE id=2",
            "UPDATE money_boundary_probe SET amount=1.5 WHERE id=2" })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(statement, token));
            Assert.Equal("23514", error.SqlState);
        }
        Assert.Equal(9999999999999999m, await db.Database.SqlQueryRaw<decimal>("SELECT amount AS \"Value\" FROM money_boundary_probe WHERE id=1").SingleAsync(token));
        Assert.Equal(16.666667m, await db.Database.SqlQueryRaw<decimal>("SELECT cost AS \"Value\" FROM money_boundary_probe WHERE id=1").SingleAsync(token));
        await migrator.MigrateAsync("20261214153000_WholeDongWriteSafety", token);
        await db.Database.ExecuteSqlRawAsync("INSERT INTO money_boundary_probe VALUES(3,9007199254740992,0,'down')", token);
        await migrator.MigrateAsync(cancellationToken: token);
        await db.Database.ExecuteSqlRawAsync("UPDATE money_boundary_probe SET note='reapplied' WHERE id=3", token);
        var rejected = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("UPDATE money_boundary_probe SET amount=9007199254740993 WHERE id=3", token));
        Assert.Equal("23514", rejected.SqlState);
    }
}
