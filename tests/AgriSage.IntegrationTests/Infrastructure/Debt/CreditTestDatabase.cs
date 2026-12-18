using System.Runtime.CompilerServices;
using AgriSage.Application;
using AgriSage.Application.Common;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Credit;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Orders;
using AgriSage.Application.Features.Permissions;
using AgriSage.Application.Features.Pricing;
using AgriSage.Domain.Features.Credit.Entities;
using AgriSage.Domain.Features.Customers.Entities;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Identity.Entities;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Domain.Features.Stores.Entities;
using AgriSage.Infrastructure.Persistence;
using AgriSage.Infrastructure.Persistence.Interceptors;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Data.Common;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace AgriSage.IntegrationTests.Infrastructure.Debt;

// Explicit dedicated test DB only. Never falls back to the shared Supabase/user-secrets connection.
public sealed class CreditDbFactAttribute : FactAttribute
{
    public CreditDbFactAttribute([CallerFilePath] string? file = null, [CallerLineNumber] int line = -1) : base(file, line)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AGRISAGE_CREDIT_TEST_CONNECTION_STRING")))
            Skip = "Set AGRISAGE_CREDIT_TEST_CONNECTION_STRING to a dedicated PostgreSQL test database (CREATE SCHEMA permission required).";
    }
}

internal sealed class CreditTestDatabase : IAsyncDisposable
{
    private readonly string _adminConnection;
    private readonly string _schema = "credit_test_" + Guid.NewGuid().ToString("N");
    private ServiceProvider? _services;
    private CreditTestDatabase(string connection) => _adminConnection = connection;
    public sealed class UserContext : ICurrentUserService
    { public Guid? UserId { get; set; } public string? Role { get; set; } = "STORE_OWNER"; public bool IsAuthenticated => UserId != null; }
    public sealed class TestClock : IDateTimeProvider
    { public DateTimeOffset UtcNow { get; set; } = new(2026, 10, 4, 17, 30, 0, TimeSpan.Zero); }
    public UserContext User { get; } = new();
    public TestClock Clock { get; } = new();
    // Lets a test run code right after a SQL command of any scope of this database (for example to commit another transaction
    // between the two reads of one use case). Runs once: it disarms itself before the callback, which may use the database.
    public sealed class CommandHookInterceptor : DbCommandInterceptor
    {
        public Func<string, bool>? When { get; set; }
        public Func<Task>? Then { get; set; }
        private async Task FireAsync(DbCommand command)
        {
            var (when, then) = (When, Then);
            if (when is null || then is null || !when(command.CommandText)) return;
            When = null; Then = null;
            await then();
        }
        public override async ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default)
        { await FireAsync(command); return result; }
        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        { await FireAsync(command); return result; }
    }
    public CommandHookInterceptor CommandHook { get; } = new();
    public Guid StoreId { get; private set; }
    public Guid FarmerId { get; private set; }
    public Guid FarmerUserId { get; private set; }
    public Guid ProfileId { get; private set; }
    public Guid AccountId { get; private set; }
    public Guid TierId { get; private set; }
    public Guid StoreProductId { get; private set; }
    public Guid PackagingId { get; private set; }
    public Guid LotId { get; private set; }
    public IServiceScope Scope() => _services!.CreateScope();
    // Connection string of this test's isolated schema, for tests that host the API over the same data.
    public string ConnectionString { get; private set; } = "";

    public static async Task<CreditTestDatabase> StartAsync(CancellationToken token, string? migrationTarget = null)
    {
        var d = new CreditTestDatabase(Environment.GetEnvironmentVariable("AGRISAGE_CREDIT_TEST_CONNECTION_STRING")
            ?? throw new InvalidOperationException("Dedicated credit test database is required."));
        try { await d.InitializeAsync(token, migrationTarget); return d; }
        catch { await d.DisposeAsync(); throw; }
    }
    private async Task InitializeAsync(CancellationToken token, string? migrationTarget)
    {
        await using (var admin = new NpgsqlConnection(_adminConnection))
        {
            await admin.OpenAsync(token);
            // Schema is locally generated lowercase/hex, never user supplied.
            await using var cmd = new NpgsqlCommand($"CREATE SCHEMA \"{_schema}\"", admin);
            await cmd.ExecuteNonQueryAsync(token);
        }
        // One small pool per isolated schema reuses sockets across the many DbContext scopes in a test.
        // The pool is cleared before dropping that schema, so no connection can leak into another test.
        var connection = new NpgsqlConnectionStringBuilder(_adminConnection) { SearchPath = _schema, Pooling = true, MaxPoolSize = 8, MinPoolSize = 0 }.ConnectionString;
        ConnectionString = connection;
        var s = new ServiceCollection();
        s.AddApplication(); s.AddSingleton<ICurrentUserService>(User); s.AddSingleton<IDateTimeProvider>(Clock);
        s.AddSingleton<IDatabaseErrorClassifier, NpgsqlErrorClassifier>();
        // OrderPaymentCancellation (flow 2, F2.4) closes payOS links through the gateway; tests never reach payOS.
        s.AddSingleton<IPaymentGateway, AgriSage.IntegrationTests.Infrastructure.Payments.FakePaymentGateway>();
        // DebtFollowUpService takes the SMS sender since the staff-triggered debt SMS; these tests never send one.
        s.AddSingleton<ISmsTextSender, UnconfiguredSmsSender>();
        // CustomerService (customer list totals) takes the password hasher for creating accounts; reads never use it.
        s.AddSingleton<IPasswordHashService, AgriSage.Infrastructure.Authentication.PasswordHashService>();
        s.AddDbContext<AgriSageDbContext>(o => o.UseNpgsql(connection).AddInterceptors(new SoftDeleteInterceptor(User, Clock),
            new AuditableEntityInterceptor(Clock), new ConcurrencyVersionInterceptor(), CommandHook));
        s.AddScoped<IAgriSageDbContext>(p => p.GetRequiredService<AgriSageDbContext>());
        s.AddScoped<IRowLockService, RowLockService>();
        s.AddSingleton<IPaymentGateway, AgriSage.IntegrationTests.Infrastructure.Payments.FakePaymentGateway>();
        _services = s.BuildServiceProvider();
        using var scope = Scope(); var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        if (migrationTarget is null) await db.Database.MigrateAsync(token);
        else await db.GetService<IMigrator>().MigrateAsync(migrationTarget, token);
        // The seed below uses today's entities. On an older schema (migrationTarget) they may map columns a later
        // migration adds (e.g. inventory_lot_balances.loose_base_quantity): add those columns for the seed only, then drop
        // them, so the migrations the test runs afterwards create them as designed.
        var temporaryColumns = migrationTarget is null ? [] : await AddMissingColumnsAsync(db, token);
        var ownerRole = new Role(RoleCode.StoreOwner, "Owner"); var farmerRole = new Role(RoleCode.Farmer, "Farmer");
        var owner = new User(ownerRole.Id, "Owner", "hash", "owner@example.test", null);
        var farmerUser = new User(farmerRole.Id, "Farmer Test", "hash", "farmer@example.test", "0912345678");
        var farmer = new FarmerProfile(farmerUser.Id); var store = new Store("TEST", "Test", "Test", "Test");
        User.UserId = owner.Id; StoreId = store.Id; FarmerId = farmer.Id; FarmerUserId = farmerUser.Id;
        var tier = new CreditTier(store.Id, "STANDARD", "Standard", 20_000_000, 30);
        var profile = new FarmerCreditProfile(store.Id, farmer.Id, 20_000_000, owner.Id, Clock.UtcNow, tier.Id);
        var account = new DebtAccount(store.Id, farmer.Id);
        ProfileId = profile.Id; AccountId = account.Id; TierId = tier.Id;
        var category = new Category("CAT", "Category"); var unit = new Unit("BOTTLE", "Bottle");
        var product = new Product(category.Id, "SKU", "Product");
        var packaging = product.AddPackaging(unit.Id, 1, true, true, true, "ACTIVE", "Bottle");
        var storeProduct = new StoreProduct(store.Id, product.Id);
        var lot = new InventoryLot(storeProduct.Id, "LOT", null, new DateOnly(2027, 12, 31));
        lot.ReceiveStock(1000, 100_000);
        StoreProductId = storeProduct.Id; PackagingId = packaging.Id; LotId = lot.Id;
        db.AddRange(ownerRole, farmerRole, owner, farmerUser, farmer, store, tier, profile, account, category, unit, product, storeProduct, lot);
        // Since dynamic permissions (27594a9) the services ask IPermissionEvaluator, which needs the owner to be an active member
        // of the store and the Store Owner role defaults to exist in the database. Both are required: either one alone is refused.
        db.StoreMembers.Add(new StoreMember(store.Id, owner.Id));
        // A test may stop at an older migration (migrationTarget), whose permissions table lacks the codes added later
        // (e.g. INVENTORY.OPEN_PACKAGES): grant only the permissions that schema already has.
        var seeded = (await db.Permissions.AsNoTracking().Select(p => p.Id).ToListAsync(token)).ToHashSet();
        foreach (var permission in PermissionCatalog.Entries.Where(p => p.DefaultRoles.Contains("STORE_OWNER") && seeded.Contains(p.Id)))
            db.RolePermissions.Add(new RolePermission(ownerRole.Id, permission.Id, true));
        await db.SaveChangesAsync(token);
        var prices = scope.ServiceProvider.GetRequiredService<IPriceListService>();
        var list = await prices.CreateAsync(new("PRICE", "Price", Clock.UtcNow.AddDays(-1), IsWalkInDefault: true), token);
        await prices.UpsertItemsAsync(list.Id, new([new(StoreProductId, PackagingId, 1_000_000)]), token);
        await prices.ActivateAsync(list.Id, token);
        foreach (var (table, column) in temporaryColumns)
            await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"{table}\" DROP COLUMN \"{column}\"", token);
    }

    // Columns of today's model missing from the tables this (older) schema already has, added as nullable.
    // Table and column names come from the EF model, never from user input.
    private async Task<List<(string Table, string Column)>> AddMissingColumnsAsync(AgriSageDbContext db, CancellationToken token)
    {
        var existing = new HashSet<(string, string)>();
        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync(token);
        try
        {
            await using var query = connection.CreateCommand();
            query.CommandText = "SELECT table_name, column_name FROM information_schema.columns WHERE table_schema = @schema";
            var schema = query.CreateParameter();
            schema.ParameterName = "schema";
            schema.Value = _schema;
            query.Parameters.Add(schema);
            await using var reader = await query.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token)) existing.Add((reader.GetString(0), reader.GetString(1)));
        }
        finally { await db.Database.CloseConnectionAsync(); }

        var tables = existing.Select(c => c.Item1).ToHashSet();
        var added = new List<(string Table, string Column)>();
        foreach (var entity in db.Model.GetEntityTypes())
        {
            if (entity.GetTableName() is not { } table || !tables.Contains(table)) continue;
            var store = StoreObjectIdentifier.Table(table, entity.GetSchema());
            foreach (var property in entity.GetProperties())
            {
                if (property.GetColumnName(store) is not { } column || existing.Contains((table, column)) || added.Contains((table, column))) continue;
                await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"{table}\" ADD COLUMN \"{column}\" {property.GetColumnType()} NULL", token);
                added.Add((table, column));
            }
        }
        return added;
    }

    // Since 2026-12-18 new credit is refused only past the policy's overdue_credit_block_days (default 7). Tests of the
    // refusal itself set it with this; 0 = from the first overdue day, as before.
    public async Task SetOverdueCreditBlockDaysAsync(int days, CancellationToken token)
    {
        using var s = Scope();
        var service = s.ServiceProvider.GetRequiredService<IDebtPolicyService>();
        var p = await service.GetAsync(token);
        await service.UpdateAsync(new(p.DefaultGraceDays, p.ReminderOffsets, p.StaffRolloverLimit, p.OwnerReviewAfterRollovers,
            p.OnTimeSeasonsForLimitRaise, p.MaxCreditTermDays, p.MaxTotalExtensionDays, p.Version, "Test: overdue block days",
            p.MaxExtensionDaysPerRollover, p.CreditSuspensionWarningDays, OverdueCreditBlockDays: days), token);
    }

    public async Task<OrderResponse> OrderAsync(long quantity, CancellationToken token)
    {
        using var s = Scope();
        return await s.ServiceProvider.GetRequiredService<IOrderService>().CreateAsync(
            new("REGISTERED", "CREDIT", "PICKUP", [new(StoreProductId, PackagingId, quantity)], FarmerId), token);
    }
    // Since F3.13 a confirmed credit order joins the season open for orders that day. withoutSeason clears it, for the tests of
    // debt that belongs to no season (the credit-tier term), whatever seasons the store has.
    public async Task<OrderResponse> FulfillAsync(long quantity, CancellationToken token, bool withoutSeason = false)
    {
        var o = await OrderAsync(quantity, token);
        using (var s = Scope()) await s.ServiceProvider.GetRequiredService<IOrderConfirmationService>().ConfirmAsync(o.Id, token);
        if (withoutSeason)
        {
            using var clear = Scope();
            await clear.ServiceProvider.GetRequiredService<AgriSageDbContext>().Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE orders SET crop_season_id = NULL WHERE id = {o.Id}", token);
        }
        using var pickup = Scope();
        return await pickup.ServiceProvider.GetRequiredService<IOrderPickupService>().PickupAsync(o.Id,
            new([new(o.Items.Single().Id, [new(LotId, quantity)])]), token);
    }
    public async ValueTask DisposeAsync()
    {
        if (_services != null) await _services.DisposeAsync();
        if (!string.IsNullOrEmpty(ConnectionString))
        {
            await using var pooled = new NpgsqlConnection(ConnectionString);
            NpgsqlConnection.ClearPool(pooled);
        }
        await using var admin = new NpgsqlConnection(_adminConnection);
        await admin.OpenAsync();
        // Only the exact generated schema is dropped; production/public objects are outside this target.
        await using var cmd = new NpgsqlCommand($"DROP SCHEMA IF EXISTS \"{_schema}\" CASCADE", admin);
        await cmd.ExecuteNonQueryAsync();
    }
}
