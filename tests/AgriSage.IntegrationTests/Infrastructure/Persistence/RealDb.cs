using System.Runtime.CompilerServices;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Customers.Entities;
using AgriSage.Domain.Features.Identity.Entities;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Stores.Entities;
using AgriSage.Infrastructure.Persistence;
using AgriSage.Infrastructure.Persistence.Interceptors;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

// Opt-in tests against the real PostgreSQL development database (Supabase agrisage-dev): set AGRISAGE_DB_TESTS=1.
// Connection = the committed `Database` section + the secret Database:Password (User Secrets / Database__Password).
// Every test runs inside one transaction that is always rolled back, so the database is left unchanged.
// [Fact] that is skipped unless AGRISAGE_DB_TESTS=1 (xUnit v3 needs the Skip message with conditional skips).
public sealed class RealDbFactAttribute : FactAttribute
{
    public RealDbFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (!RealDb.Enabled)
        {
            Skip = RealDb.SkipReason;
        }
    }
}

internal static class RealDb
{
    // These tests switch off the store's ACTIVE walk-in price lists (inside their rolled-back transaction) to start from a
    // known state. That locks the same rows, so the classes that do it run one after the other (and use fewer of the
    // pooler's connections); without it they would wait for each other whenever agrisage-dev has an active list.
    public const string WalkInPriceListCollection = "RealDb walk-in price lists";

    public static bool Enabled => Environment.GetEnvironmentVariable("AGRISAGE_DB_TESTS") == "1";

    public static string SkipReason => "Real PostgreSQL tests; set AGRISAGE_DB_TESTS=1 (and Database:Password) to run.";

    public static string ConnectionString()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "AgriSage.sln")))
        {
            root = root.Parent;
        }

        var api = Path.Combine(root!.FullName, "src", "AgriSage.Api");
        var secrets = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "UserSecrets", "6846d3dd-c916-4f07-a77a-fc69a19797d2", "secrets.json");

        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(api, "appsettings.json"))
            .AddJsonFile(Path.Combine(api, "appsettings.Development.json"))
            .AddJsonFile(secrets, optional: true)
            .AddEnvironmentVariables()
            .Build();

        var value = configuration.GetSection(DatabaseOptions.SectionName).Get<DatabaseOptions>()!.BuildConnectionString()
            ?? throw new InvalidOperationException("No Database:Host configured.");
        if (Environment.GetEnvironmentVariable("AGRISAGE_DB_TEST_SCHEMA") is { Length: > 0 } schema)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(schema, "^agri_pack_[a-f0-9]{12}$"))
                throw new InvalidOperationException("The isolated packaging test schema name is invalid.");
            value = new NpgsqlConnectionStringBuilder(value) { SearchPath = schema }.ConnectionString;
        }
        return value;
    }

    public static async Task<PostgresException> ExpectViolationAsync(Func<Task> action)
    {
        var exception = await Assert.ThrowsAnyAsync<Exception>(action);

        return exception as PostgresException ?? Assert.IsType<PostgresException>(exception.InnerException);
    }

    public sealed class Session : IAsyncDisposable
    {
        private readonly NpgsqlConnection _connection;
        private readonly NpgsqlTransaction _transaction;

        private Session(NpgsqlConnection connection, NpgsqlTransaction transaction)
        {
            _connection = connection;
            _transaction = transaction;
        }

        public MutableUser CurrentUser { get; } = new();

        // When set, contexts take the acting user from it instead of CurrentUser (e.g. a real CurrentUserService).
        public ICurrentUserService? CurrentUserOverride { get; set; }

        public static async Task<Session> StartAsync()
        {
            var connection = new NpgsqlConnection(ConnectionString());
            await connection.OpenAsync();

            return new Session(connection, await connection.BeginTransactionAsync());
        }

        // Contexts share the connection and its transaction, so they see each other's uncommitted rows —
        // which lets one test simulate two concurrent writers.
        public AgriSageDbContext NewContext(params IInterceptor[] additionalInterceptors)
        {
            var clock = new Clock();
            var context = new AgriSageDbContext(new DbContextOptionsBuilder<AgriSageDbContext>()
                .UseNpgsql(_connection)
                .AddInterceptors(
                    new SoftDeleteInterceptor(CurrentUserOverride ?? CurrentUser, clock),
                    new AuditableEntityInterceptor(clock),
                    new ConcurrencyVersionInterceptor())
                .AddInterceptors(additionalInterceptors)
                .Options);

            context.Database.UseTransaction(_transaction);

            return context;
        }

        public async Task<(User User, Store Store, FarmerProfile Farmer)> SeedAsync(AgriSageDbContext context)
        {
            var role = await context.Roles.IgnoreQueryFilters().FirstOrDefaultAsync(r => r.Code == RoleCode.Farmer);
            var newRole = role is null ? new Role(RoleCode.Farmer, "Farmer") : null;
            var suffix = Guid.NewGuid().ToString("N")[..12];
            var user = new User((role ?? newRole!).Id, "Test User", "hash", $"{suffix}@example.test", null);
            var store = new Store($"T{suffix}", "Test store", "1 Test Street", "Test");
            var farmer = new FarmerProfile(user.Id);

            if (newRole is not null)
            {
                context.Add(newRole);
            }

            context.AddRange(user, store, farmer);
            await context.SaveChangesAsync();
            CurrentUser.UserId = user.Id;

            return (user, store, farmer);
        }

        // Stage prerequisites in this test's rollback transaction, never in a previous test or shared seed.
        public static async Task<Guid> EnsureActiveStoreAsync(AgriSageDbContext context, CancellationToken token)
        {
            var existing = await context.Stores.Where(s => s.Status == AgriSage.Domain.Features.Stores.Enums.StoreStatus.Active)
                .Select(s => (Guid?)s.Id).SingleOrDefaultAsync(token);
            if (existing is not null) return existing.Value;
            var store = new Store($"T{Guid.NewGuid():N}"[..30], "Permission test", "Test address", "Test province");
            context.Stores.Add(store);
            await context.SaveChangesAsync(token);
            return store.Id;
        }

        public async ValueTask DisposeAsync()
        {
            await _transaction.RollbackAsync();
            await _transaction.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    public sealed class MutableUser : ICurrentUserService
    {
        public Guid? UserId { get; set; }

        public string? Role { get; set; }

        public Guid? SessionId { get; set; }

        public bool IsAuthenticated => UserId is not null;
    }

    private sealed class Clock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    }
}
