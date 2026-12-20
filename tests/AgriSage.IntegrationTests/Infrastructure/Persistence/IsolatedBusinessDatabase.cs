using AgriSage.Domain.Features.Identity.Entities;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Stores.Entities;
using AgriSage.Infrastructure.Persistence;
using AgriSage.Infrastructure.Persistence.Seed;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

// Commit/race tests own a schema and bootstrap accounts. No test depends on demo users or
// changes the reference-only schema used by the rollback/seed tests in the same regression.
public sealed class IsolatedBusinessDatabase : IAsyncDisposable
{
    private readonly string schema = "business_test_" + Guid.NewGuid().ToString("N");
    private string adminConnection = "";
    public string ConnectionString { get; private set; } = "";

    public async Task InitializeAsync(CancellationToken token)
    {
        var settings = new NpgsqlConnectionStringBuilder(RealDb.ConnectionString());
        if (settings.Host is not ("127.0.0.1" or "localhost" or "::1"))
            throw new InvalidOperationException("Committed business fixtures require loopback PostgreSQL.");
        settings.SearchPath = "public";
        adminConnection = settings.ConnectionString;
        await using var connection = new NpgsqlConnection(adminConnection);
        await connection.OpenAsync(token);
        await using var command = new NpgsqlCommand($"CREATE SCHEMA \"{schema}\"", connection);
        await command.ExecuteNonQueryAsync(token);
        ConnectionString = new NpgsqlConnectionStringBuilder(adminConnection) { SearchPath = schema, MaxPoolSize = 8 }.ConnectionString;
        try
        {
            await using var db = new AgriSageDbContext(new DbContextOptionsBuilder<AgriSageDbContext>().UseNpgsql(ConnectionString).Options);
            await db.Database.MigrateAsync(token);
            await new DatabaseSeeder(db, Options.Create(new SeedStoreOptions
            { Code = "TEST", Name = "Isolated test store", AddressLine = "Test address", Province = "Test province" })).SeedAsync(token);
            var store = await db.Stores.SingleAsync(token);
            var roles = await db.Roles.ToDictionaryAsync(r => r.Code, token);
            foreach (var role in new[] { RoleCode.Admin, RoleCode.StoreOwner, RoleCode.SalesStaff })
            {
                var user = new User(roles[role].Id, $"Test {role}", "test-hash", $"{role}@example.test", null);
                db.Users.Add(user);
                if (role != RoleCode.Admin) db.StoreMembers.Add(new StoreMember(store.Id, user.Id));
            }
            await db.SaveChangesAsync(token);
        }
        catch { await DisposeAsync(); throw; }
    }

    public async ValueTask DisposeAsync()
    {
        if (ConnectionString.Length == 0) return;
        await using var pool = new NpgsqlConnection(ConnectionString);
        NpgsqlConnection.ClearPool(pool);
        await using var connection = new NpgsqlConnection(adminConnection);
        await connection.OpenAsync();
        // Only this locally generated schema is removed, even on cancellation/failure.
        await using var command = new NpgsqlCommand($"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE", connection);
        await command.ExecuteNonQueryAsync();
        ConnectionString = "";
    }
}
