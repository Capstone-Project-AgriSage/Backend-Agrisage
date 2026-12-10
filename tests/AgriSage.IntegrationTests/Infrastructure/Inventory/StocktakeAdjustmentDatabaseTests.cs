using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Inventory;
using AgriSage.Application.Features.Stocktakes;
using AgriSage.Domain.Features.Identity.Entities;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Domain.Features.Stores.Entities;
using AgriSage.Domain.Features.Stores.Enums;
using AgriSage.Infrastructure.Persistence;
using AgriSage.IntegrationTests.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.IntegrationTests.Infrastructure.Inventory;

// All fixtures and writes are rolled back by the outer RealDb session. Each endpoint call gets a fresh
// context, matching request scopes so tracked entities cannot hide changes made between requests.
public class StocktakeAdjustmentDatabaseTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private sealed class MutableClock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        public void Advance(int minutes = 1) => UtcNow = UtcNow.AddMinutes(minutes);
    }

    private sealed record Env(RealDb.Session Session, Guid StoreId, Guid ProductId, Guid CounterId, Guid ManagerId,
        Guid[] LotIds, MutableClock Clock, string Tag)
    {
        public async Task<T> Stocktake<T>(Func<StocktakeService, Task<T>> call, bool manager = false)
        {
            Session.CurrentUser.UserId = manager ? ManagerId : CounterId;
            Session.CurrentUser.Role = manager ? "STORE_OWNER" : "SALES_STAFF";
            await using var db = Session.NewContext();
            var service = new StocktakeService(db, new RowLockService(db), Session.CurrentUser, Clock,
                new AuditTrail(db, Session.CurrentUser, Clock), new StocktakeQueries(db), new StockAdjustmentPosting(db, Clock));
            return await call(service);
        }

        public async Task Delete(Guid id)
        {
            await Stocktake(async service => { await service.DeleteAsync(id, Token); return true; });
        }

        public async Task<StockMovementResponse> Adjust(params StockAdjustmentLine[] lines)
        {
            Session.CurrentUser.UserId = ManagerId;
            Session.CurrentUser.Role = "STORE_OWNER";
            await using var db = Session.NewContext();
            var locks = new RowLockService(db);
            var service = new StockAdjustmentService(db, locks, Session.CurrentUser, new StockAdjustmentPosting(db, Clock),
                new InventoryService(db, Clock, locks), new AuditTrail(db, Session.CurrentUser, Clock));
            var pending = await service.CreateAsync(new("OTHER", "Rollback-only F4.2 test", lines), Token);
            await service.ApproveAsync(pending.Id, new(), Token);
            return await new InventoryService(db, Clock, locks).GetMovementAsync(pending.Id, Token);
        }

        public Task<StocktakeResponse> Create(bool empty = false) => Stocktake(s => s.CreateAsync(new([ProductId], empty, Tag), Token));
        public Task<StocktakeResponse> Start(Guid id) => Stocktake(s => s.StartAsync(id, Token));
        public Task<StocktakeResponse> Count(Guid id, params StocktakeCountRequest[] counts) => Stocktake(s => s.CountAsync(id, new(counts), Token));
        public async Task<StocktakeResponse> Complete(Guid id, bool manager = true)
        {
            if ((await Get(id)).Status == "IN_PROGRESS") await Stocktake(s => s.SubmitAsync(id, Token));
            return await Stocktake(s => s.CompleteAsync(id, Token), manager);
        }
        public Task<StocktakeResponse> Get(Guid id, StocktakeDetailRequest? request = null) => Stocktake(s => s.GetAsync(id, request ?? new(), Token));
    }

    private static async Task<Env> Prepare(RealDb.Session session, long reserved = 0)
    {
        await using var db = session.NewContext();
        var tag = Guid.NewGuid().ToString("N")[..10];
        var clock = new MutableClock();
        async Task<User> Actor(RoleCode code)
        {
            var role = await db.Roles.IgnoreQueryFilters().SingleOrDefaultAsync(r => r.Code == code, Token);
            if (role is null) { role = new Role(code, code.ToString()); db.Roles.Add(role); }
            var user = new User(role.Id, "Stocktake tester", "hash", $"{tag}-{code}@example.test", null);
            db.Users.Add(user);
            return user;
        }
        var counter = await Actor(RoleCode.SalesStaff);
        var manager = await Actor(RoleCode.StoreOwner);
        var store = await db.Stores.SingleOrDefaultAsync(s => s.Status == StoreStatus.Active, Token);
        if (store is null) { store = new Store($"S-{tag}", "Test store", "Test address", "Test"); db.Stores.Add(store); }
        var category = new Category($"C-{tag}", "Test category");
        var unit = new Unit($"U-{tag}", "Test unit");
        var product = new Product(category.Id, $"P-{tag}", "Stocktake test product");
        product.AddPackaging(unit.Id, 1, true, true, true, "ACTIVE");
        var sp = new StoreProduct(store.Id, product.Id);
        db.AddRange(category, unit, product, sp);
        var lots = new[] { new InventoryLot(sp.Id, "A"), new InventoryLot(sp.Id, "B"), new InventoryLot(sp.Id, "EMPTY") };
        lots[0].ReceiveStock(10, 100m);
        lots[1].ReceiveStock(10, 200m);
        if (reserved > 0) lots[0].Reserve(reserved, BusinessCalendar.Today(clock.UtcNow));
        db.InventoryLots.AddRange(lots);
        await db.SaveChangesAsync(Token);
        return new(session, store.Id, sp.Id, counter.Id, manager.Id, lots.Select(l => l.Id).ToArray(), clock, tag);
    }

    [RealDbFact]
    public async Task Adjustment_requests_wait_for_owner_reject_stale_counts_and_post_once()
    {
        await using var session = await RealDb.Session.StartAsync();
        var env = await Prepare(session);
        session.CurrentUser.UserId = env.ManagerId;
        session.CurrentUser.Role = "STORE_OWNER";
        async Task<T> Call<T>(Func<StockAdjustmentService, Task<T>> action)
        {
            await using var db = session.NewContext();
            var locks = new RowLockService(db);
            return await action(new StockAdjustmentService(db, locks, session.CurrentUser, new StockAdjustmentPosting(db, env.Clock),
                new InventoryService(db, env.Clock, locks), new AuditTrail(db, session.CurrentUser, env.Clock)));
        }
        async Task<long> OnHand()
        {
            await using var db = session.NewContext();
            return await db.InventoryLotBalances.Where(b => b.InventoryLotId == env.LotIds[0]).Select(b => b.QuantityOnHand).SingleAsync(Token);
        }
        await Assert.ThrowsAsync<ConflictException>(() => Call(s => s.CreateAsync(new("LOST", "Stale form", [new(env.LotIds[0], -1, ExpectedQuantity: 11)], Guid.NewGuid()), Token)));
        var pending = await Call(s => s.CreateAsync(new("LOST", "Counted shortage", [new(env.LotIds[0], -1)], Guid.NewGuid()), Token));
        Assert.Equal("DRAFT", pending.Status);
        Assert.Equal(10, await OnHand());
        session.CurrentUser.Role = "SALES_STAFF";
        await Assert.ThrowsAsync<ForbiddenException>(() => Call(s => s.ApproveAsync(pending.Id, new(), Token)));
        session.CurrentUser.Role = "STORE_OWNER";
        var approved = await Call(s => s.ApproveAsync(pending.Id, new("Checked count"), Token));
        Assert.Equal("APPROVED", approved.Status);
        Assert.Equal(9, await OnHand());
        await Call(s => s.ApproveAsync(pending.Id, new(), Token));
        Assert.Equal(9, await OnHand());
        var rejected = await Call(s => s.CreateAsync(new("OTHER", "Incorrect count", [new(env.LotIds[0], -1)], Guid.NewGuid()), Token));
        await Call(s => s.RejectAsync(rejected.Id, new("Please count again"), Token));
        Assert.Equal(9, await OnHand());
        await Assert.ThrowsAsync<ConflictException>(() => Call(s => s.ApproveAsync(rejected.Id, new(), Token)));
        var stale = await Call(s => s.CreateAsync(new("OTHER", "Old count", [new(env.LotIds[0], -1)], Guid.NewGuid()), Token));
        await using (var db = session.NewContext())
        {
            var lot = await db.InventoryLots.Include(l => l.Balance).SingleAsync(l => l.Id == env.LotIds[0], Token);
            lot.Reserve(1, BusinessCalendar.Today(env.Clock.UtcNow));
            await db.SaveChangesAsync(Token);
        }
        await Assert.ThrowsAsync<ConflictException>(() => Call(s => s.ApproveAsync(stale.Id, new(), Token)));
        Assert.Equal(9, await OnHand());
        var approvedPage = await Call(s => s.ListAsync(new() { InventoryLotId = env.LotIds[0], Search = pending.MovementNumber.ToLowerInvariant(), Status = "APPROVED", PageSize = 1 }, Token));
        Assert.Equal(1, approvedPage.TotalCount);
        Assert.Equal(new StockAdjustmentSummary(0, 1, 0), approvedPage.Summary);
        Assert.Equal(pending.Id, Assert.Single(approvedPage.Items).Id);
        var wrongStatus = await Call(s => s.ListAsync(new() { InventoryLotId = env.LotIds[0], Search = pending.MovementNumber, Status = "REJECTED" }, Token));
        Assert.Empty(wrongStatus.Items);
        Assert.Equal(new StockAdjustmentSummary(0, 0, 0), wrongStatus.Summary);
        var byRequester = await Call(s => s.ListAsync(new() { InventoryLotId = env.LotIds[0], Search = "stocktake tester", PageSize = 1 }, Token));
        Assert.Equal(3, byRequester.TotalCount);
        Assert.Single(byRequester.Items);
        Assert.Equal(new StockAdjustmentSummary(1, 1, 1), byRequester.Summary);
        var lotNumber = approved.Lines[0].LotNumber;
        var byLot = await Call(s => s.ListAsync(new() { InventoryLotId = env.LotIds[0], Search = lotNumber, Status = "PENDING_APPROVAL" }, Token));
        Assert.Equal(stale.Id, Assert.Single(byLot.Items).Id);
    }

    [RealDbFact]
    public async Task Counter_opening_plan_is_atomic_fefo_versioned_and_idempotent()
    {
        await using var session = await RealDb.Session.StartAsync();
        var env = await Prepare(session);
        session.CurrentUser.UserId = env.ManagerId; session.CurrentUser.Role = "STORE_OWNER";
        Guid productId, nearId, laterId;
        await using (var db = session.NewContext())
        {
            async Task<Unit> UnitFor(string code)
            {
                var unit = await db.Units.SingleOrDefaultAsync(u => u.Code == code, Token);
                if (unit is null) { unit = new Unit(code, code); db.Units.Add(unit); }
                return unit;
            }
            var kg = await UnitFor("KG"); var bag = await UnitFor("BAG");
            var category = new Category("OP-" + env.Tag, "Opening plan test");
            var product = new Product(category.Id, "OP-" + env.Tag, "Opening plan test");
            product.AddPackaging(kg.Id, 1, true, false, true, "ACTIVE");
            var pack = product.AddPackaging(bag.Id, 50, false, true, true, "ACTIVE");
            var sp = new StoreProduct(env.StoreId, product.Id); productId = sp.Id;
            var today = BusinessCalendar.Today(env.Clock.UtcNow);
            var near = new InventoryLot(sp.Id, "NEAR-" + env.Tag, expiryDate: today.AddDays(10));
            var later = new InventoryLot(sp.Id, "LATER-" + env.Tag, expiryDate: today.AddDays(90));
            nearId = near.Id; laterId = later.Id;
            var movement = new StockMovement(env.StoreId, "OP-" + env.Tag, StockMovementType.StockIn, env.Clock.UtcNow, env.ManagerId);
            movement.AddItem(near.Id, near.ReceiveStock(60, 8880)); near.ConfirmPackaging(pack.Id, 50, 1, 10);
            movement.AddItem(later.Id, later.ReceiveStock(100, 8880)); later.ConfirmPackaging(pack.Id, 50, 2, 0);
            movement.Post(env.ManagerId, env.Clock.UtcNow);
            db.AddRange(category, product, sp, near, later, movement); await db.SaveChangesAsync(Token);
        }
        async Task<T> Call<T>(Func<LotPackagingService, Task<T>> action)
        {
            await using var db = session.NewContext(); var locks = new RowLockService(db);
            return await action(new LotPackagingService(db, locks, session.CurrentUser, env.Clock,
                new AuditTrail(db, session.CurrentUser, env.Clock), new InventoryService(db, env.Clock, locks),
                new AgriSage.Application.Features.Permissions.PermissionEvaluator(db, session.CurrentUser)));
        }
        var plan = await Call(s => s.PreviewOpeningAsync(productId, 90, 0, Token));
        Assert.Equal(new[] { nearId, laterId }, plan.Lines.Select(l => l.LotId));
        Assert.All(plan.Lines, l => Assert.Equal(1, l.PackageCount));
        var request = new ExecuteLotOpeningPlan(productId, 90, 0, Guid.NewGuid(), "Counter sale", plan.Lines);
        var stale = request with { Lines = plan.Lines.Select(l => l with { Version = l.Version + 1 }).ToArray() };
        await Assert.ThrowsAsync<ConflictException>(() => Call(s => s.ExecuteOpeningAsync(stale, Token)));
        await Call(s => s.ExecuteOpeningAsync(request, Token));
        await Call(s => s.ExecuteOpeningAsync(request, Token));
        await using var verify = session.NewContext();
        var balances = await verify.InventoryLotBalances.Where(b => b.InventoryLotId == nearId || b.InventoryLotId == laterId).ToDictionaryAsync(b => b.InventoryLotId, Token);
        Assert.Equal(60, balances[nearId].LooseBaseQuantity); Assert.Equal(0, balances[nearId].WholePackageCount);
        Assert.Equal(50, balances[laterId].LooseBaseQuantity); Assert.Equal(1, balances[laterId].WholePackageCount);
        Assert.Equal(160, balances.Values.Sum(b => b.QuantityOnHand));
        Assert.Equal(160 * 8880, balances.Values.Sum(b => b.TotalCostValue));
        Assert.Equal(2, await verify.AuditLogs.CountAsync(a => a.Action == "LOT_PACKAGING_OPEN" && (a.EntityId == nearId || a.EntityId == laterId), Token));
    }

    [RealDbFact]
    public async Task Start_removes_a_preview_lot_that_became_empty_and_can_restore_it_while_counting()
    {
        await using var session = await RealDb.Session.StartAsync();
        var env = await Prepare(session);
        var draft = await env.Create();
        var preview = Assert.Single(draft.Items, i => i.InventoryLotId == env.LotIds[0]);
        env.Clock.Advance();
        await env.Adjust(new StockAdjustmentLine(env.LotIds[0], -10));
        env.Clock.Advance();

        var started = await env.Start(draft.Id);

        Assert.Equal("IN_PROGRESS", started.Status);
        Assert.Equal(env.LotIds[1], Assert.Single(started.Items).InventoryLotId);
        await using (var db = session.NewContext())
        {
            var removed = await db.StocktakeItems.IgnoreQueryFilters().SingleAsync(i => i.Id == preview.Id, Token);
            Assert.Equal(env.CounterId, removed.DeletedBy);
            Assert.Equal(started.StartedAt, removed.DeletedAt);
        }

        var restored = await env.Stocktake(s => s.AddLotAsync(draft.Id, new(env.LotIds[0]), Token));
        var restoredItem = Assert.Single(restored.Items, i => i.InventoryLotId == env.LotIds[0]);
        Assert.Equal(preview.Id, restoredItem.Id);
        Assert.Equal(0, restoredItem.SystemQuantitySnapshot);
        Assert.Equal(2, restored.Items.Count);
    }

    [RealDbFact]
    public async Task Blind_category_stocktake_refreshes_snapshot_and_requires_reasons_after_counting()
    {
        await using var session = await RealDb.Session.StartAsync();
        var env = await Prepare(session);
        await using var db = session.NewContext();
        var categoryId = await db.StoreProducts.Where(p => p.Id == env.ProductId)
            .Select(p => p.Product.CategoryId).SingleAsync(Token);
        var draft = await env.Stocktake(s => s.CreateAsync(new(CategoryId: categoryId,
            Reason: "Periodic", AssignedTo: env.CounterId, BlindCounting: true), Token));
        Assert.True(draft.CountsHidden);
        Assert.Equal("Periodic", draft.Reason);
        Assert.All(draft.Items, i => Assert.Equal(0, i.SystemQuantitySnapshot));
        env.Clock.Advance();
        await env.Adjust(new StockAdjustmentLine(env.LotIds[0], 2));
        env.Clock.Advance();
        var started = await env.Start(draft.Id);
        Assert.All(started.Items, i => Assert.Equal(started.StartedAt, i.SnapshotAt));
        Assert.All(started.Items, i => Assert.Null(i.DifferenceQuantity));
        await Assert.ThrowsAsync<ForbiddenException>(() => env.Stocktake(s => s.CountAsync(draft.Id,
            new([new StocktakeCountRequest(started.Items[0].Id, 0)]), Token), manager: true));
        var expanded = await env.Stocktake(s => s.AddLotAsync(draft.Id, new(env.LotIds[2]), Token));
        Assert.Equal(3, expanded.Totals.Lines);
        await Assert.ThrowsAsync<AgriSage.Domain.Common.Exceptions.DomainException>(() =>
            env.Stocktake(s => s.AddLotAsync(draft.Id, new(env.LotIds[2]), Token)));
        var reviewed = await env.Count(draft.Id, expanded.Items.Select(i =>
            new StocktakeCountRequest(i.Id, i.InventoryLotId == env.LotIds[1] ? 10 : 0)).ToArray());
        Assert.False(reviewed.CountsHidden);
        var difference = Assert.Single(reviewed.Items, i => i.InventoryLotId == env.LotIds[0]);
        Assert.Equal(12, difference.SystemQuantitySnapshot);
        Assert.Equal(0, difference.CountedQuantity);
        Assert.Equal($"U-{env.Tag}", difference.BaseUnit);
        await Assert.ThrowsAsync<BusinessRuleException>(() => env.Stocktake(s => s.SubmitAsync(draft.Id, Token)));
        await env.Count(draft.Id, new StocktakeCountRequest(difference.Id, 0, ReasonCode: "OTHER"));
        var submitted = await env.Stocktake(s => s.SubmitAsync(draft.Id, Token));
        Assert.Empty(submitted.Movements);
        Assert.Single((await env.Complete(draft.Id)).Movements);
    }

    [RealDbFact]
    public async Task Manual_adjustments_post_signed_movements_with_average_cost_and_cost_for_empty_lots()
    {
        await using var session = await RealDb.Session.StartAsync();
        var env = await Prepare(session);
        var added = await env.Adjust(new StockAdjustmentLine(env.LotIds[0], 5, 200m));
        Assert.Equal("ADJUSTMENT_IN", added.MovementType);
        Assert.Equal("POSTED", added.Status);
        Assert.Equal(15, Assert.Single(added.Items).QuantityOnHandAfter);
        Assert.Equal(2000m, added.Items[0].TotalCostValueAfter);
        env.Clock.Advance();
        var removed = await env.Adjust(new StockAdjustmentLine(env.LotIds[0], -4, 1m));
        Assert.Equal("ADJUSTMENT_OUT", removed.MovementType);
        Assert.Equal(-4, Assert.Single(removed.Items).QuantityDeltaBase);
        Assert.Equal(133.333333m, removed.Items[0].UnitCostSnapshot);
        Assert.Equal(1466.666668m, removed.Items[0].TotalCostValueAfter);
        var defaultCost = await env.Adjust(new StockAdjustmentLine(env.LotIds[1], 2));
        Assert.Equal(200m, Assert.Single(defaultCost.Items).UnitCostSnapshot);
        await Assert.ThrowsAsync<BusinessRuleException>(() => env.Adjust(new StockAdjustmentLine(env.LotIds[2], 2)));
        var empty = await env.Adjust(new StockAdjustmentLine(env.LotIds[2], 2, 12.345678m));
        Assert.Equal(24.691356m, Assert.Single(empty.Items).TotalCostValueAfter);
        var emptied = await env.Adjust(new StockAdjustmentLine(env.LotIds[0], -11));
        Assert.Equal(0, Assert.Single(emptied.Items).QuantityOnHandAfter);
        Assert.Equal(0, emptied.Items[0].TotalCostValueAfter);
        await using var db = session.NewContext();
        var audit = await db.AuditLogs.SingleAsync(a => a.EntityId == added.Id && a.Action == "INVENTORY_ADJUSTED", Token);
        Assert.Equal(env.ManagerId, audit.ActorUserId);
        Assert.Equal("Rollback-only F4.2 test", audit.Reason);
        Assert.Equal(10, AuditValues.Parse(audit.OldValues)!.Value.GetProperty("lots")[0].GetProperty("quantityOnHand").GetInt64());
        Assert.Equal(15, AuditValues.Parse(audit.NewValues)!.Value.GetProperty("lots")[0].GetProperty("quantityOnHand").GetInt64());
    }

    [RealDbFact]
    public async Task Manual_adjustments_prevalidate_all_lots_and_never_consume_reserved_stock()
    {
        await using var session = await RealDb.Session.StartAsync();
        var env = await Prepare(session, reserved: 8);
        await using var db = session.NewContext();
        var movementCount = await db.StockMovements.CountAsync(Token);
        var auditCount = await db.AuditLogs.CountAsync(Token);
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => env.Adjust(new StockAdjustmentLine(env.LotIds[1], -1), new StockAdjustmentLine(env.LotIds[0], -3)));
        Assert.Contains(env.LotIds[0].ToString(), error.Errors!.Keys);
        Assert.Equal(movementCount, await db.StockMovements.CountAsync(Token));
        Assert.Equal(auditCount, await db.AuditLogs.CountAsync(Token));
        Assert.Equal(10, await db.InventoryLotBalances.Where(b => b.InventoryLotId == env.LotIds[1]).Select(b => b.QuantityOnHand).SingleAsync(Token));
        await Assert.ThrowsAsync<NotFoundException>(() => env.Adjust(new StockAdjustmentLine(Guid.NewGuid(), 1, 100m)));
        var valid = await env.Adjust(new StockAdjustmentLine(env.LotIds[0], -2));
        Assert.Equal(8, Assert.Single(valid.Items).QuantityOnHandAfter);
    }

    [RealDbFact]
    public async Task Stocktake_lifecycle_creates_two_linked_movements_and_queries_filtered_items_and_lists()
    {
        await using var session = await RealDb.Session.StartAsync();
        var env = await Prepare(session);
        var draft = await env.Create();
        Assert.Equal("DRAFT", draft.Status);
        Assert.Equal(2, draft.Items.Count);
        Assert.StartsWith($"ST-{BusinessCalendar.Today(env.Clock.UtcNow):yyyyMMdd}-", draft.StocktakeNumber);
        Assert.All(draft.Items, i => Assert.Equal(env.Clock.UtcNow, i.SnapshotAt));
        await env.Start(draft.Id);
        env.Clock.Advance();
        var count = await env.Count(draft.Id, new StocktakeCountRequest(draft.Items[0].Id, 12, ReasonCode: "OTHER"));
        Assert.Equal(1, count.Totals.Counted);
        var uncounted = await env.Get(draft.Id, new(OnlyUncounted: true));
        Assert.Single(uncounted.Items);
        Assert.Equal(2, uncounted.Totals.Lines);
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => env.Complete(draft.Id));
        Assert.NotEmpty(error.Errors!);
        await env.Count(draft.Id, new StocktakeCountRequest(draft.Items[1].Id, 7, ReasonCode: "lost"));
        var differences = await env.Get(draft.Id, new(OnlyDifferences: true));
        Assert.Equal(2, differences.Items.Count);
        env.Clock.Advance();
        var complete = await env.Complete(draft.Id);
        Assert.Equal("APPROVED", complete.Status);
        Assert.Equal(env.ManagerId, complete.CompletedBy);
        Assert.Equal(2, complete.Movements.Count);
        Assert.Contains(complete.Movements, m => m.MovementType == "ADJUSTMENT_IN");
        Assert.Contains(complete.Movements, m => m.MovementType == "ADJUSTMENT_OUT");
        await using var db = session.NewContext();
        var movements = await db.StockMovements.Include(m => m.Items).Where(m => m.StocktakeId == draft.Id).OrderBy(m => m.MovementNumber).ToListAsync(Token);
        Assert.All(movements, m => Assert.Equal(StockMovementStatus.Posted, m.Status));
        Assert.Equal(2, movements.Sum(m => m.Items.Count));
        Assert.Equal(DocumentNumbers.SequenceOf(movements[0].MovementNumber, "SM", BusinessCalendar.Today(env.Clock.UtcNow)) + 1,
            DocumentNumbers.SequenceOf(movements[1].MovementNumber, "SM", BusinessCalendar.Today(env.Clock.UtcNow)));
        Assert.Equal(12, await db.InventoryLotBalances.Where(b => b.InventoryLotId == env.LotIds[0]).Select(b => b.QuantityOnHand).SingleAsync(Token));
        Assert.Equal(7, await db.InventoryLotBalances.Where(b => b.InventoryLotId == env.LotIds[1]).Select(b => b.QuantityOnHand).SingleAsync(Token));
        var list = await env.Stocktake(s => s.ListAsync(new()
        {
            Status = "approved",
            Search = env.Tag,
            PageSize = 1,
            FromDate = BusinessCalendar.Today(DateTimeOffset.UtcNow),
            ToDate = BusinessCalendar.Today(DateTimeOffset.UtcNow)
        }, Token));
        Assert.Equal(draft.Id, Assert.Single(list.Items).Id);
        Assert.Equal(1, list.TotalCount);
        await Assert.ThrowsAsync<BusinessRuleException>(() => env.Complete(draft.Id));
        await Assert.ThrowsAsync<BusinessRuleException>(() => env.Count(draft.Id, new StocktakeCountRequest(draft.Items[0].Id, 12)));
    }

    [RealDbFact]
    public async Task Stale_lines_detect_offsetting_movements_then_refresh_only_those_lines_and_require_recount()
    {
        await using var session = await RealDb.Session.StartAsync();
        var env = await Prepare(session);
        var draft = await env.Create();
        await env.Start(draft.Id);
        env.Clock.Advance();
        await env.Adjust(new StockAdjustmentLine(env.LotIds[0], -1));
        await env.Adjust(new StockAdjustmentLine(env.LotIds[0], 1));
        env.Clock.Advance();
        await env.Count(draft.Id, draft.Items.Select(i => new StocktakeCountRequest(i.Id, 10)).ToArray());
        var stale = await env.Get(draft.Id);
        Assert.True(Assert.Single(stale.Items, i => i.InventoryLotId == env.LotIds[0]).IsStale);
        Assert.False(Assert.Single(stale.Items, i => i.InventoryLotId == env.LotIds[1]).IsStale);
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => env.Complete(draft.Id));
        Assert.Contains(env.LotIds[0].ToString(), error.Errors!.Keys);
        // Refreshed at once, with no time margin to wait for (design §35.24).
        var refreshed = await env.Stocktake(s => s.RefreshStaleAsync(draft.Id, Token));
        var changed = Assert.Single(refreshed.Items, i => i.InventoryLotId == env.LotIds[0]);
        var unchanged = Assert.Single(refreshed.Items, i => i.InventoryLotId == env.LotIds[1]);
        Assert.Null(changed.CountedQuantity);
        Assert.Null(changed.CountedAt);
        Assert.Equal(env.Clock.UtcNow, changed.SnapshotAt);
        Assert.Equal(10, unchanged.CountedQuantity);
        Assert.Equal(draft.Items[1].SnapshotAt, unchanged.SnapshotAt);
        await Assert.ThrowsAsync<BusinessRuleException>(() => env.Complete(draft.Id));
        env.Clock.Advance();
        await env.Count(draft.Id, new StocktakeCountRequest(changed.Id, 10));
        env.Clock.Advance();
        var complete = await env.Complete(draft.Id);
        Assert.Equal("APPROVED", complete.Status);
        Assert.Empty(complete.Movements);
    }

    // Design §35.24: a movement posted before the snapshot is in it, so counting right after a sale or receipt is not
    // stale; a movement whose posted_at was taken before the snapshot but which committed after it is caught by the count.
    [RealDbFact]
    public async Task A_movement_just_before_the_snapshot_is_in_it_and_one_committed_after_it_is_caught()
    {
        await using var session = await RealDb.Session.StartAsync();
        var env = await Prepare(session);
        await env.Adjust(new StockAdjustmentLine(env.LotIds[0], -1));
        var draft = await env.Create();
        var lotA = Assert.Single(draft.Items, i => i.InventoryLotId == env.LotIds[0]);
        var lotB = Assert.Single(draft.Items, i => i.InventoryLotId == env.LotIds[1]);
        Assert.Equal(9, lotA.SystemQuantitySnapshot);
        await env.Start(draft.Id);

        // posted_at one minute before the snapshot, committed after it: the snapshot of lot B does not contain it.
        env.Clock.UtcNow = env.Clock.UtcNow.AddMinutes(-1);
        await env.Adjust(new StockAdjustmentLine(env.LotIds[1], -1));
        env.Clock.Advance(2);
        await env.Count(draft.Id, new StocktakeCountRequest(lotA.Id, 9), new StocktakeCountRequest(lotB.Id, 9, ReasonCode: "OTHER"));
        var counted = await env.Get(draft.Id);
        Assert.False(Assert.Single(counted.Items, i => i.Id == lotA.Id).IsStale);
        Assert.True(Assert.Single(counted.Items, i => i.Id == lotB.Id).IsStale);
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => env.Complete(draft.Id));
        Assert.Equal([env.LotIds[1].ToString()], error.Errors!.Keys);

        var refreshed = await env.Stocktake(s => s.RefreshStaleAsync(draft.Id, Token));
        Assert.Equal(9, Assert.Single(refreshed.Items, i => i.Id == lotB.Id).SystemQuantitySnapshot);
        env.Clock.Advance();
        await env.Count(draft.Id, new StocktakeCountRequest(lotB.Id, 9));
        var complete = await env.Complete(draft.Id);
        Assert.Equal("APPROVED", complete.Status);
        Assert.Empty(complete.Movements);
    }

    [RealDbFact]
    public async Task Movements_after_count_do_not_stale_the_line_and_difference_applies_to_current_stock()
    {
        await using var session = await RealDb.Session.StartAsync();
        var env = await Prepare(session);
        var draft = await env.Create();
        await env.Start(draft.Id);
        env.Clock.Advance();
        await env.Count(draft.Id, new StocktakeCountRequest(draft.Items[0].Id, 8, ReasonCode: "OTHER"), new StocktakeCountRequest(draft.Items[1].Id, 10));
        env.Clock.Advance();
        await env.Adjust(new StockAdjustmentLine(env.LotIds[0], -1));
        Assert.All((await env.Get(draft.Id)).Items, i => Assert.False(i.IsStale));
        env.Clock.Advance();
        var complete = await env.Complete(draft.Id);
        Assert.Equal("ADJUSTMENT_OUT", Assert.Single(complete.Movements).MovementType);
        await using var db = session.NewContext();
        Assert.Equal(7, await db.InventoryLotBalances.Where(b => b.InventoryLotId == env.LotIds[0]).Select(b => b.QuantityOnHand).SingleAsync(Token));
    }

    [RealDbFact]
    public async Task Second_stocktake_cannot_start_until_the_first_finishes_and_uses_the_new_balance()
    {
        await using var session = await RealDb.Session.StartAsync();
        var env = await Prepare(session);
        var lotId = env.LotIds[0];

        async Task<Guid> SubmitShortage()
        {
            var draft = await env.Create();
            await env.Start(draft.Id);
            await env.Count(draft.Id, draft.Items.Select(i => i.InventoryLotId == lotId
                ? new StocktakeCountRequest(i.Id, 8, ReasonCode: "LOST")
                : new StocktakeCountRequest(i.Id, i.SystemQuantitySnapshot)).ToArray());
            await env.Stocktake(s => s.SubmitAsync(draft.Id, Token));
            env.Clock.Advance();
            return draft.Id;
        }

        var first = await SubmitShortage();
        var second = await env.Create();
        await Assert.ThrowsAsync<BusinessRuleException>(() => env.Start(second.Id));
        Assert.Equal("APPROVED", (await env.Complete(first)).Status);

        var started = await env.Start(second.Id);
        Assert.Equal(8, Assert.Single(started.Items, i => i.InventoryLotId == lotId).SystemQuantitySnapshot);
        await env.Count(second.Id, started.Items.Select(i => new StocktakeCountRequest(i.Id, i.SystemQuantitySnapshot)).ToArray());
        await env.Stocktake(s => s.SubmitAsync(second.Id, Token));
        Assert.Empty((await env.Complete(second.Id)).Movements);
    }

    [RealDbFact]
    public async Task Empty_lots_need_entered_cost_and_owner_can_approve_own_counts()
    {
        await using var session = await RealDb.Session.StartAsync();
        var env = await Prepare(session);
        var draft = await env.Create(empty: true);
        Assert.Equal(3, draft.Items.Count);
        await env.Start(draft.Id);
        env.Clock.Advance();
        var empty = Assert.Single(draft.Items, i => i.InventoryLotId == env.LotIds[2]);
        await env.Count(draft.Id, draft.Items.Select(i => new StocktakeCountRequest(i.Id,
            i.InventoryLotId == env.LotIds[2] ? 3 : 10, ReasonCode: "OTHER")).ToArray());
        var missingCost = await Assert.ThrowsAsync<BusinessRuleException>(() => env.Complete(draft.Id));
        Assert.Contains(env.LotIds[2].ToString(), missingCost.Errors!.Keys);
        await env.Count(draft.Id, new StocktakeCountRequest(empty.Id, 3, 25m, "OTHER"));
        // An owner can approve their own count; staff still cannot approve.
        var edited = await env.Stocktake(s => s.CountAsync(draft.Id,
            new([new(empty.Id, 3, ReasonCode: "OTHER", Note: "Count double-checked")]), Token), manager: true);
        Assert.Equal(25m, Assert.Single(edited.Items, i => i.Id == empty.Id).UnitCostSnapshot);
        env.Clock.Advance();
        var complete = await env.Complete(draft.Id);
        Assert.Equal(75m, complete.Totals.DifferenceCostValue);
        await using var db = session.NewContext();
        Assert.Equal(75m, await db.InventoryLotBalances.Where(b => b.InventoryLotId == env.LotIds[2]).Select(b => b.TotalCostValue).SingleAsync(Token));
    }

    [RealDbFact]
    public async Task Approval_workflow_keeps_stock_unchanged_until_approved_and_preserves_recount_history()
    {
        await using var session = await RealDb.Session.StartAsync();
        var env = await Prepare(session);
        var draft = await env.Stocktake(s => s.CreateAsync(new([env.ProductId]), Token), manager: true);
        await env.Start(draft.Id);
        await env.Stocktake(s => s.CountAsync(draft.Id, new(draft.Items.Select(i => new StocktakeCountRequest(i.Id, 9, ReasonCode: "LOST")).ToArray()), Token), manager: true);
        var pending = await env.Stocktake(s => s.SubmitAsync(draft.Id, Token));
        Assert.Equal("PENDING_APPROVAL", pending.Status);
        Assert.Empty(pending.Movements);
        await using (var db = session.NewContext())
            Assert.All(await db.InventoryLotBalances.Where(b => env.LotIds.Take(2).Contains(b.InventoryLotId)).Select(b => b.QuantityOnHand).ToListAsync(Token), q => Assert.Equal(10, q));
        await Assert.ThrowsAsync<ForbiddenException>(() => env.Stocktake(s => s.CompleteAsync(draft.Id, Token)));
        await Assert.ThrowsAsync<BusinessRuleException>(() => env.Count(draft.Id, new StocktakeCountRequest(draft.Items[0].Id, 8, ReasonCode: "LOST")));
        await Assert.ThrowsAsync<ForbiddenException>(() => env.Stocktake(s => s.RequestRecountAsync(draft.Id, new("Check"), Token)));
        var recount = await env.Stocktake(s => s.RequestRecountAsync(draft.Id, new("Check shelf"), Token), manager: true);
        Assert.Equal("RECOUNT_REQUIRED", recount.Status);
        Assert.Equal("Check shelf", recount.RecountReason);
        Assert.All(recount.Items, i => Assert.Null(i.CountedQuantity));
        await Assert.ThrowsAsync<BusinessRuleException>(() => env.Stocktake(s => s.CompleteAsync(draft.Id, Token), manager: true));
        await env.Start(draft.Id);
        await env.Stocktake(s => s.CountAsync(draft.Id, new(draft.Items.Select(i => new StocktakeCountRequest(i.Id, 8, ReasonCode: "LOST")).ToArray()), Token), manager: true);
        await env.Stocktake(s => s.SubmitAsync(draft.Id, Token), manager: true);
        var approved = await env.Stocktake(s => s.CompleteAsync(draft.Id, Token), manager: true);
        Assert.Equal("APPROVED", approved.Status);
        Assert.Equal(env.ManagerId, approved.CompletedBy);
        await Assert.ThrowsAsync<BusinessRuleException>(() => env.Stocktake(s => s.CompleteAsync(draft.Id, Token), manager: true));
        await using (var db = session.NewContext())
        {
            Assert.All(await db.InventoryLotBalances.Where(b => env.LotIds.Take(2).Contains(b.InventoryLotId)).Select(b => b.QuantityOnHand).ToListAsync(Token), q => Assert.Equal(8, q));
            Assert.True(await db.AuditLogs.AnyAsync(a => a.EntityId == draft.Id && a.Action == "STOCKTAKE_RECOUNT_REQUIRED" && a.Reason == "Check shelf", Token));
        }
    }

    [RealDbFact]
    public async Task Stocktake_decrease_below_reserved_fails_without_posting_any_part_of_the_adjustments()
    {
        await using var session = await RealDb.Session.StartAsync();
        var env = await Prepare(session, reserved: 8);
        var draft = await env.Create();
        await env.Start(draft.Id);
        env.Clock.Advance();
        await env.Count(draft.Id, new StocktakeCountRequest(draft.Items[0].Id, 7, ReasonCode: "OTHER"), new StocktakeCountRequest(draft.Items[1].Id, 11, ReasonCode: "OTHER"));
        env.Clock.Advance();
        await Assert.ThrowsAsync<BusinessRuleException>(() => env.Complete(draft.Id));
        await using var db = session.NewContext();
        Assert.Empty(await db.StockMovements.Where(m => m.StocktakeId == draft.Id).ToListAsync(Token));
        // Complete() submits first, so a refused approval leaves the submitted count pending.
        Assert.Equal(StocktakeStatus.PendingApproval, await db.Stocktakes.Where(s => s.Id == draft.Id).Select(s => s.Status).SingleAsync(Token));
        Assert.All(await db.InventoryLotBalances.Where(b => env.LotIds.Take(2).Contains(b.InventoryLotId)).Select(b => b.QuantityOnHand).ToListAsync(Token), q => Assert.Equal(10, q));
    }

    [RealDbFact]
    public async Task Draft_delete_cancel_and_missing_reason_rules_preserve_history_and_do_not_change_stock()
    {
        await using var session = await RealDb.Session.StartAsync();
        var env = await Prepare(session);
        var deleted = await env.Create();
        await env.Delete(deleted.Id);
        await Assert.ThrowsAsync<NotFoundException>(() => env.Get(deleted.Id));
        await using var db = session.NewContext();
        Assert.NotNull(await db.Stocktakes.IgnoreQueryFilters().Where(s => s.Id == deleted.Id).Select(s => s.DeletedAt).SingleAsync(Token));
        var draft = await env.Create();
        Assert.NotEqual(deleted.StocktakeNumber, draft.StocktakeNumber);
        await env.Start(draft.Id);
        await Assert.ThrowsAsync<AgriSage.Domain.Common.Exceptions.DomainException>(() => env.Delete(draft.Id));
        env.Clock.Advance();
        await Assert.ThrowsAsync<BusinessRuleException>(() => env.Count(draft.Id, new StocktakeCountRequest(draft.Items[0].Id, 9)));
        Assert.All((await env.Get(draft.Id)).Items, i => Assert.Null(i.CountedQuantity));
        await Assert.ThrowsAsync<NotFoundException>(() => env.Count(draft.Id, new StocktakeCountRequest(Guid.NewGuid(), 10)));
        var cancelled = await env.Stocktake(s => s.CancelAsync(draft.Id, new("Test cancellation"), Token));
        Assert.Equal("CANCELLED", cancelled.Status);
        Assert.True(await db.AuditLogs.AnyAsync(a => a.EntityId == draft.Id && a.Action == "STOCKTAKE_CANCELLED" && a.Reason == "Test cancellation", Token));
        await Assert.ThrowsAsync<AgriSage.Domain.Common.Exceptions.DomainException>(() => env.Start(draft.Id));
        await Assert.ThrowsAsync<NotFoundException>(() => env.Stocktake(s => s.CreateAsync(new([Guid.NewGuid()]), Token)));
    }
}
