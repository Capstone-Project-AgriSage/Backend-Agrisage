using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Features.Inventory;
using AgriSage.Application.Features.Orders;
using AgriSage.Application.Features.Permissions;
using AgriSage.Application.Features.Payments;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Stores.Enums;
using AgriSage.Infrastructure.Persistence;
using AgriSage.Infrastructure.Persistence.Interceptors;
using AgriSage.Infrastructure.Services;
using AgriSage.IntegrationTests.Infrastructure.Persistence;
using AgriSage.IntegrationTests.Infrastructure.Payments;
using AgriSage.Tests.TestDoubles;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using AgriSage.Application.Features.Debt;
using System.Runtime.CompilerServices;
using AgriSage.Application.Features.GoodsReceipts;
using AgriSage.Domain.Features.GoodsReceipts.Entities;
using AgriSage.Domain.Features.GoodsReceipts.Enums;
using AgriSage.Domain.Features.Suppliers.Entities;

namespace AgriSage.IntegrationTests.Infrastructure.Inventory;

// Commits and parallel connections are confined to a disposable rehearsal schema, never public.
public sealed class PackagingDbFactAttribute : FactAttribute
{
    public PackagingDbFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (!RealDb.Enabled)
            Skip = "Requires AGRISAGE_DB_TESTS=1 and loopback PostgreSQL; the fixture creates its own schema.";
    }
}

public sealed class PackagingDatabaseFixture : IAsyncLifetime
{
    public IsolatedBusinessDatabase Database { get; } = new();
    public async ValueTask InitializeAsync()
    {
        if (RealDb.Enabled)
            await Database.InitializeAsync(TestContext.Current.CancellationToken);
    }
    public ValueTask DisposeAsync() => Database.DisposeAsync();
}

public class LotPackagingDatabaseTests(PackagingDatabaseFixture fixture) : IClassFixture<PackagingDatabaseFixture>
{
    private CancellationToken Token => TestContext.Current.CancellationToken;
    private readonly DateTimeProvider Clock = new();
    private DateOnly Today => BusinessCalendar.Today(Clock.UtcNow);
    private sealed record Fixture(RealDb.MutableUser Actor, Guid Store, Guid Product, Guid Bag, Guid Kg, Guid Lot, string Sku);
    private AgriSageDbContext Db(RealDb.MutableUser actor, params IInterceptor[] extra) =>
        new(new DbContextOptionsBuilder<AgriSageDbContext>().UseNpgsql(fixture.Database.ConnectionString)
            .AddInterceptors(new AuditableEntityInterceptor(Clock), new ConcurrencyVersionInterceptor())
            .AddInterceptors(extra).Options);

    private async Task<Fixture> Prepare(long whole = 20, long loose = 0, bool confirmed = true, decimal cost = 12500m)
    {
        var actor = new RealDb.MutableUser { Role = "STORE_OWNER" };
        await using var db = Db(actor);
        actor.UserId = await db.Users.Where(u => u.Role.Code == RoleCode.StoreOwner).Select(u => u.Id).FirstAsync(Token);
        var store = await db.Stores.Where(s => s.Status == StoreStatus.Active).Select(s => s.Id).SingleAsync(Token);
        var units = await db.Units.Where(u => u.Code == "KG" || u.Code == "BAG").ToDictionaryAsync(u => u.Code, Token);
        var tag = Guid.NewGuid().ToString("N")[..12];
        var cat = new Category("PC-" + tag, "Packaging test");
        var p = new Product(cat.Id, "PS-" + tag, "Packaging test product");
        var kg = p.AddPackaging(units["KG"].Id, 1, true, false, true, "ACTIVE");
        var bag = p.AddPackaging(units["BAG"].Id, 50, false, true, true, "ACTIVE");
        var sp = new StoreProduct(store, p.Id, minStockLevelBase: 100);
        var lot = new InventoryLot(sp.Id, "PL-" + tag, expiryDate: Today.AddDays(90));
        var change = lot.ReceiveStock(checked(whole * 50 + loose), cost);
        if (confirmed) lot.ConfirmPackaging(bag.Id, 50, whole, loose);
        var movement = new StockMovement(store, "PM-" + tag, StockMovementType.StockIn, Clock.UtcNow, actor.UserId.Value);
        movement.AddItem(lot.Id, change); movement.Post(actor.UserId.Value, Clock.UtcNow);
        db.AddRange(cat, p, sp, lot, movement); await db.SaveChangesAsync(Token);
        return new(actor, store, sp.Id, bag.Id, kg.Id, lot.Id, p.Sku);
    }

    private InventoryService Inventory(AgriSageDbContext db) => new(db, Clock, new RowLockService(db));
    private LotPackagingService Packaging(AgriSageDbContext db, Fixture f) => new(db, new RowLockService(db), f.Actor,
        Clock, new AuditTrail(db, f.Actor, Clock), Inventory(db), new PermissionEvaluator(db, f.Actor));
    private OrderConfirmer Confirmer(AgriSageDbContext db, Fixture f) => new(db, new RowLockService(db),
        new StubOrderSettlementGuard(), f.Actor, Clock, new AuditTrail(db, f.Actor, Clock));
    private async Task<Order> Order(AgriSageDbContext db, Fixture f, bool bag, long quantity)
    {
        var sp = await db.StoreProducts.SingleAsync(p => p.Id == f.Product, Token);
        var packaging = await db.ProductPackagings.SingleAsync(p => p.Id == (bag ? f.Bag : f.Kg), Token);
        var order = new Order(f.Store, "PO-" + Guid.NewGuid().ToString("N"), OrderSource.Counter, CustomerType.WalkIn,
            f.Actor.UserId!.Value, "Packaging test", SettlementType.FullPayment, FulfillmentType.Pickup);
        order.AddItem(sp, packaging, f.Sku, "Packaging test", bag ? "Bag" : "Kg", quantity, bag ? 750000 : 15000);
        db.Orders.Add(order); await db.SaveChangesAsync(Token); return order;
    }
    private async Task<InventoryLotResponse> Read(Fixture f)
    { await using var db = Db(f.Actor); return await Inventory(db).GetLotAsync(f.Lot, Token); }

    private async Task<Guid> ReceiveBags(Fixture f, string number, long count)
    {
        await using var db = Db(f.Actor);
        var supplier = new Supplier(f.Store, "Packaging receipt test", "PR-" + Guid.NewGuid().ToString("N")[..12]);
        var sp = await db.StoreProducts.SingleAsync(p => p.Id == f.Product, Token);
        var bag = await db.ProductPackagings.SingleAsync(p => p.Id == f.Bag, Token);
        var receipt = new GoodsReceipt(f.Store, supplier.Id, "PR-" + Guid.NewGuid().ToString("N"), Clock.UtcNow,
            f.Actor.UserId!.Value, GoodsReceiptSourceType.Manual);
        receipt.AddItem(sp, bag, count, 625000, number, expiryDate: Today.AddDays(90));
        receipt.SubmitForApproval(); db.AddRange(supplier, receipt); await db.SaveChangesAsync(Token);
        var confirmer = new GoodsReceiptConfirmer(db, new RowLockService(db), f.Actor, Clock, new NpgsqlErrorClassifier(),
            new AuditTrail(db, f.Actor, Clock));
        await confirmer.ConfirmAsync(receipt.Id, Token);
        var service = new GoodsReceiptService(db, new RowLockService(db), f.Actor, Clock, new NpgsqlErrorClassifier(), confirmer);
        var response = await service.GetAsync(receipt.Id, Token);
        Assert.Equal("KG", Assert.Single(response.Items).BaseUnit);
        Assert.Equal("BAG", Assert.Single(response.Items).UnitCode);
        return receipt.Items.Single().InventoryLotId!.Value;
    }

    [PackagingDbFact]
    public async Task Receive_whole_bags_store_whole_open_explicitly_and_sell_kg_from_the_same_balance()
    {
        var f = await Prepare();
        f = f with { Lot = await ReceiveBags(f, "NEW-" + Guid.NewGuid().ToString("N"), 20) };
        var received = await Read(f);
        Assert.True(received.Packaging!.Confirmed); Assert.Equal(20, received.Packaging.WholePackageCount);
        Assert.Equal(0, received.Packaging.LooseBaseQuantity); Assert.Equal(1000, received.QuantityOnHand);
        Assert.Equal(625000m, received.Packaging.CostPerPackage); Assert.Equal(12500m, received.Packaging.CostPerBaseUnit);
        await using(var db = Db(f.Actor)) await Packaging(db, f).OpenAsync(f.Lot,
            new(1, received.Packaging.Version, Guid.NewGuid(), "Open one bag for kg sale"), Token);
        await using(var db = Db(f.Actor)) {
            var order = await Order(db, f, false, 7);
            await using(var tx = await db.BeginTransactionAsync(Token)) {
                await Confirmer(db, f).ConfirmCoreAsync(order, [new(order.Items.Single().Id, f.Lot, 7)], Token);
                await db.SaveChangesAsync(Token); await tx.CommitAsync(Token);
            }
            var locks = new RowLockService(db); var audit = new AuditTrail(db, f.Actor, Clock);
            var posting = new FulfillmentPostingService(db, locks, new NoFinancialPosting(),
                new OrderPaymentCancellation(db, locks, new FakePaymentGateway(), Clock, audit));
            await using var postingTx = await db.BeginTransactionAsync(Token);
            await posting.PostAsync(order, [new(order.Items.Single().Id, f.Lot, 7)], FulfillmentSource.Pickup,
                null, null, f.Actor.UserId!.Value, Clock.UtcNow, Token);
            await db.SaveChangesAsync(Token); await postingTx.CommitAsync(Token);
        }
        var sold = await Read(f);
        Assert.Equal(19, sold.Packaging!.WholePackageCount); Assert.Equal(43, sold.Packaging.LooseBaseQuantity);
        Assert.Equal(993, sold.QuantityOnHand); Assert.Equal(993 * 12500m, sold.TotalCostValue);
        await using var check = Db(f.Actor);
        Assert.Equal(993, await check.StockMovementItems.Where(i => i.InventoryLotId == f.Lot).SumAsync(i => i.QuantityDeltaBase, Token));
    }

    [PackagingDbFact]
    public async Task New_bag_receipts_preserve_known_counts_but_do_not_infer_unknown_legacy_remainder()
    {
        foreach (var confirmed in new[] { true, false }) {
            var f = await Prepare(20, 59, confirmed);
            string number;
            await using(var db = Db(f.Actor)) number = (await db.InventoryLots.SingleAsync(l => l.Id == f.Lot, Token)).LotNumber!;
            Assert.Equal(f.Lot, await ReceiveBags(f, number, 2));
            var after = await Read(f);
            Assert.Equal(1159, after.QuantityOnHand); Assert.Equal(confirmed, after.Packaging!.Confirmed);
            Assert.Equal(confirmed ? 22L : null, after.Packaging.WholePackageCount);
            Assert.Equal(confirmed ? 59L : null, after.Packaging.LooseBaseQuantity);
        }
    }

    [PackagingDbFact]
    public async Task Quantity_display_separates_physical_reserved_unreserved_and_sellable_buckets()
    {
        var f = await Prepare(70, 59);
        await using(var db = Db(f.Actor)) {
            var order = await Order(db, f, true, 2);
            var sp = await db.StoreProducts.SingleAsync(p => p.Id == f.Product, Token);
            var kg = await db.ProductPackagings.SingleAsync(p => p.Id == f.Kg, Token);
            order.AddItem(sp, kg, f.Sku, "Quantity display", "Kg", 7, 15000);
            await db.SaveChangesAsync(Token);
            await using(var tx = await db.BeginTransactionAsync(Token)) {
                await Confirmer(db, f).ConfirmCoreAsync(order, null, Token);
                await db.SaveChangesAsync(Token); await tx.CommitAsync(Token);
            }
            var existing = await db.InventoryLots.SingleAsync(l => l.Id == f.Lot, Token);
            existing.ChangeStatus(InventoryLotStatus.Blocked);
            var eligible = new InventoryLot(f.Product, "QD-" + Guid.NewGuid().ToString("N"), expiryDate: Today.AddDays(120));
            var change = eligible.ReceiveStock(105, 12500); eligible.ConfirmPackaging(f.Bag, 50, 2, 5);
            var movement = new StockMovement(f.Store, "QD-" + Guid.NewGuid().ToString("N"), StockMovementType.StockIn, Clock.UtcNow, f.Actor.UserId!.Value);
            movement.AddItem(eligible.Id, change); movement.Post(f.Actor.UserId.Value, Clock.UtcNow);
            db.AddRange(eligible, movement); await db.SaveChangesAsync(Token);
        }
        await using var check = Db(f.Actor);
        var summary = Assert.Single((await Inventory(check).GetStockSummaryAsync(new() { Search = f.Sku }, Token)).Items);
        Assert.Equal(3664, summary.OnHandBaseQuantity); Assert.Equal(107, summary.ReservedBaseQuantity);
        Assert.Equal(3557, summary.AvailableBaseQuantity); Assert.Equal(105, summary.SellableAvailableBaseQuantity);
        var packaging = summary.Packaging!;
        Assert.True(packaging.Confirmed); Assert.Equal(72, packaging.WholePackageCount); Assert.Equal(64, packaging.LooseBaseQuantity);
        Assert.Equal(2, packaging.ReservedWholePackageCount); Assert.Equal(7, packaging.ReservedLooseBaseQuantity);
        Assert.Equal(70, packaging.UnreservedWholePackageCount); Assert.Equal(57, packaging.UnreservedLooseBaseQuantity);
        Assert.Equal(2, packaging.AvailableWholePackageCount); Assert.Equal(5, packaging.AvailableLooseBaseQuantity);
        var alerts = await Inventory(check).GetAlertsAsync(new() { Search = f.Sku, Type = "EXPIRING", WithinDays = 180 }, Token);
        Assert.NotEmpty(alerts.Items); Assert.All(alerts.Items, a => Assert.Equal("KG", a.BaseUnit));
    }

    [PackagingDbFact]
    public async Task Legacy_cost_and_total_are_preserved_but_unverified_packaging_cannot_be_sold()
    {
        var f = await Prepare(confirmed: false, cost: .31m);
        var lot = await Read(f);
        Assert.False(lot.Packaging!.Confirmed);
        Assert.Null(lot.Packaging.WholePackageCount); Assert.Null(lot.Packaging.LooseBaseQuantity);
        Assert.Equal(1000, lot.QuantityOnHand); Assert.Equal(310m, lot.TotalCostValue);
        Assert.Equal(.31m, lot.Packaging.CostPerBaseUnit); Assert.Equal(15.5m, lot.Packaging.CostPerPackage);
        Assert.Equal(0, lot.SellableQuantity);
        await using var db = Db(f.Actor);
        var order = await Order(db, f, true, 1);
        await using var tx = await db.BeginTransactionAsync(Token);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Confirmer(db, f).ConfirmCoreAsync(order, null, Token));
        await tx.RollbackAsync(Token);
        Assert.Equal(0, (await Read(f)).QuantityReserved);
    }

    [PackagingDbFact]
    public async Task Physical_70_bags_and_59_loose_kg_stay_that_way_instead_of_becoming_71_bags()
    {
        var f = await Prepare(70, 59);
        var lot = await Read(f);
        Assert.Equal(3559, lot.QuantityOnHand);
        Assert.Equal(70, lot.Packaging!.WholePackageCount); Assert.Equal(59, lot.Packaging.LooseBaseQuantity);
        Assert.Equal(625000m, lot.Packaging.CostPerPackage); Assert.Equal(12500m, lot.Packaging.CostPerBaseUnit);
        await using var db = Db(f.Actor);
        var summary = Assert.Single((await Inventory(db).GetStockSummaryAsync(new() { Search = f.Sku }, Token)).Items);
        Assert.Equal(70, summary.Packaging!.WholePackageCount);
        Assert.Equal(59, summary.Packaging.LooseBaseQuantity);
        Assert.Equal(3559, summary.SellableAvailableBaseQuantity);
    }

    [PackagingDbFact]
    public async Task Opening_is_explicit_idempotent_and_changes_neither_total_nor_WAC()
    {
        var f = await Prepare(); var before = await Read(f);
        var request = new OpenLotPackagesRequest(1, before.Packaging!.Version, Guid.NewGuid(), "Mở bao bán kg");
        await using(var db = Db(f.Actor)) await Packaging(db, f).OpenAsync(f.Lot, request, Token);
        await using(var db = Db(f.Actor)) await Packaging(db, f).OpenAsync(f.Lot, request, Token);
        var after = await Read(f);
        Assert.Equal(19, after.Packaging!.WholePackageCount); Assert.Equal(50, after.Packaging.LooseBaseQuantity);
        Assert.Equal(before.QuantityOnHand, after.QuantityOnHand); Assert.Equal(before.TotalCostValue, after.TotalCostValue);
        Assert.Equal(before.AverageUnitCost, after.AverageUnitCost);
        Assert.Equal(before.Packaging.Version + 1, after.Packaging.Version);
        await using var check = Db(f.Actor);
        Assert.Equal(1, await check.InventoryWriteOperations.CountAsync(o => o.RequestKey == request.OperationKey, Token));
        await Assert.ThrowsAsync<ConflictException>(() => Packaging(check, f).OpenAsync(f.Lot, request with { PackageCount = 2 }, Token));
    }

    [PackagingDbFact]
    public async Task Loose_sale_opens_available_bags_without_changing_cost_and_whole_sale_cannot_consume_loose_stock()
    {
        foreach (var bag in new[] { true, false })
        {
            var f = await Prepare(bag ? 0 : 20, bag ? 1000 : 0);
            await using var db = Db(f.Actor); var order = await Order(db, f, bag, 1);
            await using var tx = await db.BeginTransactionAsync(Token);
            if (bag)
                await Assert.ThrowsAsync<BusinessRuleException>(() => Confirmer(db, f).ConfirmCoreAsync(order, null, Token));
            else
            {
                // Current policy, also covered by InventoryLotTests: a loose reservation opens an available bag.
                var reservation = await Confirmer(db, f).ConfirmCoreAsync(order, null, Token);
                Assert.Equal(1, Assert.Single(reservation.Items).RemainingQuantity);
                var lot = await db.InventoryLots.Include(l => l.Balance).SingleAsync(l => l.Id == f.Lot, Token);
                Assert.Equal(19, lot.Balance.WholePackageCount);
                Assert.Equal(50, lot.Balance.LooseBaseQuantity);
                Assert.Equal(1000 * 12500m, lot.Balance.TotalCostValue);
            }
            await tx.RollbackAsync(Token);
            Assert.Equal(0, (await Read(f)).QuantityReserved);
        }
    }

    [PackagingDbFact]
    public async Task Reservations_protect_whole_bags_and_cannot_be_opened_or_reclassified()
    {
        var f = await Prepare(1, 50);
        await using(var db = Db(f.Actor)) {
            var order = await Order(db, f, true, 1); await using var tx = await db.BeginTransactionAsync(Token);
            var reservation = await Confirmer(db, f).ConfirmCoreAsync(order, null, Token);
            Assert.Equal(InventoryPackagingKind.Whole, Assert.Single(reservation.Items).PackagingKind);
            await db.SaveChangesAsync(Token); await tx.CommitAsync(Token);
        }
        var current = await Read(f);
        Assert.Equal(0, current.Packaging!.AvailableWholePackageCount);
        Assert.Equal(50, current.Packaging.AvailableLooseBaseQuantity);
        await using(var db = Db(f.Actor)) await Assert.ThrowsAsync<DomainException>(() => Packaging(db, f).OpenAsync(f.Lot,
            new(1, current.Packaging.Version, Guid.NewGuid(), "Cannot open reserved bag"), Token));
        await using(var db = Db(f.Actor)) await Assert.ThrowsAsync<DomainException>(() => Packaging(db, f).ConfirmAsync(f.Lot,
            new(f.Bag, 1, 50, current.Packaging.Version, Guid.NewGuid(), "Cannot reclassify reservation"), Token));
        await using(var db = Db(f.Actor)) {
            var reservation = await db.InventoryReservations.Include(r => r.Items).SingleAsync(r => r.Items.Any(i => i.InventoryLotId == f.Lot), Token);
            var line = Assert.Single(reservation.Items);
            var lot = await db.InventoryLots.Include(l => l.Balance).SingleAsync(l => l.Id == f.Lot, Token);
            lot.ReleaseReservation(line.RemainingQuantity, line.PackagingKind);
            reservation.Cancel(f.Actor.UserId!.Value, Clock.UtcNow); await db.SaveChangesAsync(Token);
        }
        Assert.Equal(1, (await Read(f)).Packaging!.AvailableWholePackageCount);
    }

    [PackagingDbFact]
    public async Task FEFO_uses_eligible_loose_lots_and_never_takes_a_fraction_of_a_whole_package()
    {
        var f = await Prepare(1, 0);
        await using var db = Db(f.Actor);
        var early = await db.InventoryLots.Include(l => l.Balance).SingleAsync(l => l.Id == f.Lot, Token);
        var late = new InventoryLot(f.Product, "Loose-" + Guid.NewGuid().ToString("N"), expiryDate: Today.AddDays(120));
        late.ReceiveStock(59, 12500); late.ConfirmPackaging(f.Bag, 50, 0, 59); db.InventoryLots.Add(late); await db.SaveChangesAsync(Token);
        var loose = Assert.Single(await FefoProposals.ProposeAsync(db, Today, [new(Guid.NewGuid(), f.Product, 55, f.Kg, 1)], Token));
        Assert.Equal(late.Id, Assert.Single(loose.Lots).InventoryLotId);
        Assert.Equal(0, loose.ShortageBaseQuantity);
        var bag = Assert.Single(await FefoProposals.ProposeAsync(db, Today, [new(Guid.NewGuid(), f.Product, 100, f.Bag, 50)], Token));
        Assert.Equal(50, bag.ShortageBaseQuantity); Assert.Equal(50, Assert.Single(bag.Lots).SuggestedBaseQuantity);
        late.ChangeStatus(InventoryLotStatus.Blocked); await db.SaveChangesAsync(Token);
        var blocked = Assert.Single(await FefoProposals.ProposeAsync(db, Today, [new(Guid.NewGuid(), f.Product, 1, f.Kg, 1)], Token));
        // The blocked loose lot is excluded; the eligible early bag can supply one loose base unit by opening.
        Assert.Equal(0, blocked.ShortageBaseQuantity);
        Assert.Equal(early.Id, Assert.Single(blocked.Lots).InventoryLotId);
        Assert.Equal(1, Assert.Single(blocked.Lots).SuggestedBaseQuantity);
        Assert.Equal(1, early.Balance.WholePackageCount); // a proposal itself never mutates physical stock
    }

    [PackagingDbFact]
    public async Task Expired_and_quarantined_stock_cannot_be_opened_or_selected_for_sale()
    {
        var f = await Prepare(0, 1);
        await using var db = Db(f.Actor);
        var original = await db.InventoryLots.SingleAsync(l => l.Id == f.Lot, Token);
        original.ChangeStatus(InventoryLotStatus.Quarantined);
        var expired = new InventoryLot(f.Product, "Expired-" + Guid.NewGuid().ToString("N"), expiryDate: Today.AddDays(-1));
        expired.ReceiveStock(50, 12500); expired.ConfirmPackaging(f.Bag, 50, 1, 0);
        db.InventoryLots.Add(expired); await db.SaveChangesAsync(Token);
        var proposal = Assert.Single(await FefoProposals.ProposeAsync(db, Today, [new(Guid.NewGuid(), f.Product, 50, f.Bag, 50)], Token));
        Assert.Empty(proposal.Lots); Assert.Equal(50, proposal.ShortageBaseQuantity);
        await Assert.ThrowsAsync<DomainException>(() => Packaging(db, f).OpenAsync(expired.Id,
            new(1, expired.Balance.Version, Guid.NewGuid(), "Must reject expired bags"), Token));
        Assert.Equal(1, expired.Balance.WholePackageCount); Assert.Equal(0, expired.Balance.LooseBaseQuantity);
    }

    [PackagingDbFact]
    public async Task Two_orders_racing_for_the_last_whole_bag_cannot_both_reserve_it()
    {
        var f = await Prepare(1, 50);
        Guid one, two;
        await using(var db = Db(f.Actor)) { one = (await Order(db, f, true, 1)).Id; two = (await Order(db, f, true, 1)).Id; }
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var ready = 0;
        async Task<bool> Attempt(Guid id) {
            await using var db = Db(f.Actor);
            if (Interlocked.Increment(ref ready) == 2) gate.SetResult(); await gate.Task;
            var audit = new AuditTrail(db, f.Actor, Clock);
            var service = new OrderConfirmationService(db, new RowLockService(db), Confirmer(db, f), new OrderQueries(db), Clock, new NpgsqlErrorClassifier(), audit);
            try { await service.ConfirmAsync(id, Token); return true; } catch (BusinessRuleException) { return false; }
        }
        var results = await Task.WhenAll(Attempt(one), Attempt(two));
        Assert.Single(results, ok => ok);
        var lot = await Read(f);
        Assert.Equal(100, lot.QuantityOnHand); Assert.Equal(50, lot.QuantityReserved);
        Assert.Equal(50, lot.Packaging!.WholeReservedBaseQuantity); Assert.Equal(50, lot.Packaging.AvailableLooseBaseQuantity);
    }

    [PackagingDbFact]
    public async Task Package_only_updates_use_optimistic_concurrency_and_stale_UI_versions_are_rejected()
    {
        var f = await Prepare();
        await using var first = Db(f.Actor); await using var second = Db(f.Actor);
        var a = await first.InventoryLots.Include(l => l.Balance).SingleAsync(l => l.Id == f.Lot, Token);
        var b = await second.InventoryLots.Include(l => l.Balance).SingleAsync(l => l.Id == f.Lot, Token);
        var stale = b.Balance.Version;
        a.OpenPackages(1, Today); await first.SaveChangesAsync(Token);
        b.OpenPackages(2, Today); await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync(Token));
        await using var db = Db(f.Actor);
        await Assert.ThrowsAsync<ConflictException>(() => Packaging(db, f).OpenAsync(f.Lot, new(1, stale, Guid.NewGuid(), "Stale version"), Token));
        Assert.Equal(19, (await Read(f)).Packaging!.WholePackageCount);
    }

    private sealed class FailAfterSave : SaveChangesInterceptor
    {
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData data, int result, CancellationToken token = default) =>
            throw new InvalidOperationException("Injected failure after SQL SaveChanges");
    }
    [PackagingDbFact]
    public async Task Failed_commit_path_rolls_back_packaging_audit_and_idempotency_marker_together()
    {
        var f = await Prepare(); var before = await Read(f); var key = Guid.NewGuid();
        await using(var db = Db(f.Actor, new FailAfterSave()))
            await Assert.ThrowsAsync<InvalidOperationException>(() => Packaging(db, f).OpenAsync(f.Lot,
                new(1, before.Packaging!.Version, key, "Rollback test"), Token));
        var after = await Read(f);
        Assert.Equal(before.Packaging, after.Packaging); Assert.Equal(before.TotalCostValue, after.TotalCostValue);
        await using var check = Db(f.Actor);
        Assert.False(await check.InventoryWriteOperations.AnyAsync(o => o.RequestKey == key, Token));
    }

    [PackagingDbFact]
    public async Task Unclassified_inflow_invalidates_packaging_instead_of_guessing_the_returned_shape()
    {
        var f = await Prepare();
        await using(var db = Db(f.Actor)) {
            var locks = new RowLockService(db);
            var service = new StockAdjustmentService(db, locks, f.Actor, new StockAdjustmentPosting(db, Clock), Inventory(db), new AuditTrail(db, f.Actor, Clock));
            var pending = await service.CreateAsync(new("MANUAL_CORRECTION", "Unclassified inflow", [new(f.Lot, 5, 12500)], Guid.NewGuid()), Token);
            await service.ApproveAsync(pending.Id, new(), Token);
        }
        var after = await Read(f);
        Assert.False(after.Packaging!.Confirmed); Assert.Null(after.Packaging.WholePackageCount);
        Assert.Equal(1005, after.QuantityOnHand); Assert.Equal(0, after.SellableQuantity);
    }

    [PackagingDbFact]
    public async Task Classification_is_a_physical_confirmation_not_a_quotient_and_rejects_inconsistent_totals()
    {
        var f = await Prepare(confirmed: false); var before = await Read(f);
        await using(var db = Db(f.Actor)) await Assert.ThrowsAsync<DomainException>(() => Packaging(db, f).ConfirmAsync(f.Lot,
            new(f.Bag, 20, 1, before.Packaging!.Version, Guid.NewGuid(), "Wrong count"), Token));
        await using(var db = Db(f.Actor)) await Packaging(db, f).ConfirmAsync(f.Lot,
            new(f.Bag, 18, 100, before.Packaging!.Version, Guid.NewGuid(), "Counted 18 sealed bags and 100 kg loose"), Token);
        var after = await Read(f);
        Assert.Equal(18, after.Packaging!.WholePackageCount); Assert.Equal(100, after.Packaging.LooseBaseQuantity);
        Assert.Equal(before.QuantityOnHand, after.QuantityOnHand); Assert.Equal(before.TotalCostValue, after.TotalCostValue);
    }

    private sealed class NoFinancialPosting : IFulfillmentFinancialPosting
    {
        public Task PostAsync(FulfillmentPostingContext context, CancellationToken token) => Task.CompletedTask;
    }
    [PackagingDbFact]
    public async Task Mixed_whole_and_loose_sale_consumes_the_right_buckets_and_posts_one_shared_cost_ledger()
    {
        var f = await Prepare(20, 100);
        await using var db = Db(f.Actor);
        var order = await Order(db, f, true, 1);
        var sp = await db.StoreProducts.SingleAsync(p => p.Id == f.Product, Token);
        var kg = await db.ProductPackagings.SingleAsync(p => p.Id == f.Kg, Token);
        order.AddItem(sp, kg, f.Sku, "Packaging test", "Kg", 20, 15000); await db.SaveChangesAsync(Token);
        await using var tx = await db.BeginTransactionAsync(Token);
        var reservation = await Confirmer(db, f).ConfirmCoreAsync(order, null, Token);
        var locks = new RowLockService(db); var audit = new AuditTrail(db, f.Actor, Clock);
        var posting = new FulfillmentPostingService(db, locks, new NoFinancialPosting(),
            new OrderPaymentCancellation(db, locks, new FakePaymentGateway(), Clock, audit));
        var result = await posting.PostAsync(order, order.Items.Select(i => new FulfillmentLine(i.Id, f.Lot, i.BaseQuantity)).ToArray(),
            FulfillmentSource.Pickup, null, null, f.Actor.UserId!.Value, Clock.UtcNow, Token);
        await db.SaveChangesAsync(Token); await tx.CommitAsync(Token);
        var after = await Read(f);
        Assert.Equal(1030, after.QuantityOnHand); Assert.Equal(0, after.QuantityReserved);
        Assert.Equal(19, after.Packaging!.WholePackageCount); Assert.Equal(80, after.Packaging.LooseBaseQuantity);
        Assert.Equal(0, after.Packaging.WholeReservedBaseQuantity);
        Assert.Equal(12875000m, after.TotalCostValue);
        Assert.Equal(70, reservation.Items.Sum(i => i.BaseQuantityConsumed));
        Assert.Equal(-70, result.Movement.Items.Sum(i => i.QuantityDeltaBase));
        Assert.Equal(875000m, result.Movement.Items.Sum(i => i.TotalCostSnapshot));
    }

    [PackagingDbFact]
    public async Task Database_constraints_reject_packaging_counts_that_do_not_match_the_shared_total()
    {
        var f = await Prepare();
        await using var db = Db(f.Actor); await using var tx = await db.Database.BeginTransactionAsync(Token);
        var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE inventory_lot_balances SET whole_package_count = 21 WHERE inventory_lot_id = {f.Lot}", Token));
        Assert.Equal("23514", error.SqlState); await tx.RollbackAsync(Token);
        Assert.Equal(20, (await Read(f)).Packaging!.WholePackageCount);
    }

    [PackagingDbFact]
    public async Task Sales_staff_can_explicitly_open_bags_but_need_delegation_to_confirm_old_packaging()
    {
        var f = await Prepare();
        await using(var db = Db(f.Actor)) {
            var staff = await db.Users.Where(u => u.Role.Code == RoleCode.SalesStaff && u.Status == AgriSage.Domain.Features.Identity.Enums.UserStatus.Active
                && u.Role.IsActive && db.StoreMembers.Any(m => m.UserId == u.Id && m.StoreId == f.Store && m.Status == StoreMemberStatus.Active))
                .Select(u => u.Id).FirstAsync(Token);
            f = f with { Actor = new RealDb.MutableUser { UserId = staff, Role = "SALES_STAFF" } };
        }
        var before = await Read(f);
        await using(var check = Db(f.Actor)) {
            var actual = await new PermissionEvaluator(check, f.Actor).CurrentAsync(Token);
            var grants = await (from rp in check.RolePermissions join r in check.Roles on rp.RoleId equals r.Id
                join p in check.Permissions on rp.PermissionId equals p.Id where p.Code == "INVENTORY.OPEN_PACKAGES"
                select new { r.Code, rp.IsGranted }).ToListAsync(Token);
            Assert.True(actual.Permissions.Contains("INVENTORY.OPEN_PACKAGES"), System.Text.Json.JsonSerializer.Serialize(grants));
        }
        await using(var db = Db(f.Actor)) await Assert.ThrowsAsync<ForbiddenException>(() => Packaging(db, f).ConfirmAsync(f.Lot,
            new(f.Bag, 20, 0, before.Packaging!.Version, Guid.NewGuid(), "Not delegated"), Token));
        await using(var db = Db(f.Actor)) await Packaging(db, f).OpenAsync(f.Lot,
            new(1, before.Packaging!.Version, Guid.NewGuid(), "Staff confirms opening"), Token);
        Assert.Equal(19, (await Read(f)).Packaging!.WholePackageCount);
    }
}
