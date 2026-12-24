using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Inventory;
using AgriSage.Application.Features.Products;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Stores.Enums;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Stocktakes;

public sealed class StocktakeService(IAgriSageDbContext context, IRowLockService locks, ICurrentUserService currentUser,
    IDateTimeProvider clock, AuditTrail audit, StocktakeQueries queries, StockAdjustmentPosting posting, AgriSage.Application.Features.Permissions.IPermissionEvaluator? permissions = null) : IStocktakeService
{
    public Task<PagedResult<StocktakeListItem>> ListAsync(StocktakeListRequest request, CancellationToken token) => queries.ListAsync(request, token);
    public Task<StocktakeResponse> GetAsync(Guid id, StocktakeDetailRequest request, CancellationToken token) => queries.GetAsync(id, request, token);

    public async Task<StocktakeResponse> CreateAsync(CreateStocktakeRequest request, CancellationToken token)
    {
        var actor = InventoryActors.Require(currentUser);
        var storeId = await ActiveStore.GetIdAsync(context, token);
        await using var transaction = await context.BeginTransactionAsync(token);
        var assigned = request.AssignedTo ?? actor;
        if (assigned != actor && (currentUser.Role is not ("ADMIN" or "STORE_OWNER") ||
            !await context.StoreMembers.AnyAsync(m => m.StoreId == storeId && m.UserId == assigned &&
                m.Status == StoreMemberStatus.Active && m.User.Status == UserStatus.Active &&
                (m.User.Role.Code == RoleCode.SalesStaff || m.User.Role.Code == RoleCode.StoreOwner), token)))
            throw new ForbiddenException("You cannot assign the stocktake to this user.");

        if ((request.CategoryId is not null && request.StoreProductIds is not null) || request.StoreProductIds is { Count: 0 })
            throw new BusinessRuleException("Choose a category or a non-empty list of products.");

        if (request.StoreProductIds is { Count: > 0 } products)
        {
            var found = await context.StoreProducts.Where(sp => sp.StoreId == storeId && products.Contains(sp.Id)).Select(sp => sp.Id).ToListAsync(token);
            foreach (var missing in products.Except(found))
            {
                throw new NotFoundException("Store product", missing);
            }
        }

        var stocktake = new Stocktake(storeId,
            await DocumentNumbers.NextAsync(context.Stocktakes.IgnoreQueryFilters().Where(s => s.StoreId == storeId)
                .Select(s => s.StocktakeNumber), DocumentNumbers.Stocktake, BusinessCalendar.Today(clock.UtcNow), token), actor, Texts.Clean(request.Note));
        stocktake.Configure(request.StoreProductIds?.ToArray(), request.CategoryId, request.AssignedTo, Texts.Clean(request.Reason),
            request.IncludeEmptyLots, request.BlindCounting);
        await SnapshotScopeAsync(stocktake, actor, false, token);
        context.Stocktakes.Add(stocktake);
        audit.Record("STOCKTAKE_CREATED", "STOCKTAKE", stocktake.Id, storeId, newValues: new
        {
            stocktake.Reason, stocktake.AssignedTo, stocktake.CategoryId, stocktake.ScopeProductIds,
            stocktake.BlindCounting, stocktake.IncludeEmptyLots
        });
        await context.SaveChangesAsync(token);
        var response = await queries.GetAsync(stocktake.Id, new(), token);
        await transaction.CommitAsync(token);
        return response;
    }

    private async Task SnapshotScopeAsync(Stocktake stocktake, Guid actor, bool starting, CancellationToken token)
    {
        var scopedLots = context.InventoryLots.AsNoTracking().Where(l => l.StoreProduct.StoreId == stocktake.StoreId);
        if (stocktake.Status == StocktakeStatus.RecountRequired)
        {
            var existing = stocktake.Items.Select(i => i.InventoryLotId).ToArray();
            scopedLots = scopedLots.Where(l => existing.Contains(l.Id));
        }
        else if (stocktake.ScopeProductIds is { } products)
            scopedLots = scopedLots.Where(l => products.Contains(l.StoreProductId));
        else if (stocktake.CategoryId is { } category)
        {
            var categories = await context.Categories.AsNoTracking().Select(c => new { c.Id, c.ParentId }).ToListAsync(token);
            if (!categories.Any(c => c.Id == category))
                throw new NotFoundException("Category", category);
            var ids = CatalogRules.SubtreeIds(category, categories.Select(c => (c.Id, c.ParentId))).ToArray();
            scopedLots = scopedLots.Where(l => ids.Contains(l.StoreProduct.Product.CategoryId));
        }
        var lotIds = await scopedLots.Select(l => l.Id).ToArrayAsync(token);
        // Lock, then the snapshot time and movement count, then the balances (database design §35.24): a movement that
        // commits between the count and the balance read only causes one extra recount, never a missed one.
        if (starting)
            await locks.LockLotBalancesAsync(lotIds, token);
        else
            await locks.ShareLockLotBalancesAsync(lotIds, token);
        var snapshotAt = clock.UtcNow;
        var movementCounts = await queries.SnapshotMovementCountsAsync(lotIds, snapshotAt, token);
        var snapshots = await scopedLots.Where(l => lotIds.Contains(l.Id)).Select(l => new
        {
            l.Id,
            l.Balance.QuantityOnHand,
            l.Balance.TotalCostValue
        }).ToListAsync(token);
        var included = snapshots.Where(l => stocktake.Status == StocktakeStatus.RecountRequired ||
            stocktake.IncludeEmptyLots || l.QuantityOnHand > 0).OrderBy(l => l.Id).ToArray();
        if (starting)
            await EnsureNoOverlapAsync(stocktake.Id, included.Select(l => l.Id).ToArray(), token);
        var existingItems = stocktake.Items.ToDictionary(i => i.InventoryLotId);
        var includedIds = included.Select(l => l.Id).ToHashSet();
        if (stocktake.Status == StocktakeStatus.RecountRequired && existingItems.Keys.Any(id => !includedIds.Contains(id)))
            throw new BusinessRuleException("A stocktake lot is no longer available for counting.");
        foreach (var item in existingItems.Values.Where(i => !includedIds.Contains(i.InventoryLotId)))
            stocktake.RemovePreviewItem(item.Id, actor, snapshotAt);
        foreach (var lot in included)
        {
            var cost = lot.QuantityOnHand > 0 ? AgriSage.Domain.Common.CostRounding.RoundUnitCost(lot.TotalCostValue / lot.QuantityOnHand) : (decimal?)null;
            var movements = movementCounts.GetValueOrDefault(lot.Id);
            if (existingItems.TryGetValue(lot.Id, out var item))
                stocktake.ResetSnapshotBeforeStart(item.Id, lot.QuantityOnHand, snapshotAt, movements, cost);
            else
                stocktake.AddItem(lot.Id, lot.QuantityOnHand, snapshotAt, movements, cost);
        }
    }

    private async Task EnsureNoOverlapAsync(Guid id, Guid[] lotIds, CancellationToken token)
    {
        if (await context.Stocktakes.AnyAsync(s => s.Id != id &&
            (s.Status == StocktakeStatus.InProgress || s.Status == StocktakeStatus.PendingApproval || s.Status == StocktakeStatus.RecountRequired) &&
            s.Items.Any(i => lotIds.Contains(i.InventoryLotId)), token))
            throw new BusinessRuleException("Có lô đang thuộc một phiếu kiểm kê khác chưa hoàn thành.");
    }

    public Task<StocktakeResponse> StartAsync(Guid id, CancellationToken token) => MutateAsync(id, false, async (s, actor) =>
    {
        EnsureAssigned(s, actor, allowManager: true);
        s.EnsureCanStart();
        await SnapshotScopeAsync(s, actor, true, token);
        s.Start(actor, clock.UtcNow);
        audit.Record("STOCKTAKE_STARTED", "STOCKTAKE", s.Id, s.StoreId, newValues: new { s.StartedBy, s.StartedAt });
    }, token);

    public Task<StocktakeResponse> AddLotAsync(Guid id, AddStocktakeLotRequest request, CancellationToken token) =>
        MutateAsync(id, false, async (s, actor) =>
        {
            EnsureAssigned(s, actor);
            RequireCounting(s);
            if (request.DiscoveredLot is { } input)
            {
                var product = await context.StoreProducts.AsNoTracking().Include(p => p.Product)
                    .SingleOrDefaultAsync(p => p.Id == input.StoreProductId && p.StoreId == s.StoreId && p.IsActive, token)
                    ?? throw new NotFoundException("Store product", input.StoreProductId);
                var number = Texts.Clean(input.LotNumber);
                if (!product.Product.RequiresLotTracking || number is null || number.Length > 100 ||
                    (product.Product.RequiresExpiryDate && input.ExpiryDate is null) ||
                    input.ManufacturingDate > BusinessCalendar.Today(clock.UtcNow) || input.ManufacturingDate > input.ExpiryDate)
                    throw new BusinessRuleException("Enter valid lot details for an active, lot-tracked product.");
                var normalized = number.ToLowerInvariant();
                if (await context.InventoryLots.AnyAsync(l => l.StoreProductId == input.StoreProductId && l.LotNumber != null &&
                    l.LotNumber.ToLower() == normalized && l.ExpiryDate == input.ExpiryDate, token))
                    throw new ConflictException("This lot already exists. Add the existing lot instead.");
                var discovered = new InventoryLot(input.StoreProductId, number, input.ManufacturingDate, input.ExpiryDate);
                discovered.ChangeStatus(InventoryLotStatus.Quarantined);
                context.InventoryLots.Add(discovered);
                s.AddDiscoveredLot(discovered.Id, 0, clock.UtcNow, 0, null);
                audit.Record("STOCKTAKE_LOT_DISCOVERED", "STOCKTAKE", id, s.StoreId, newValues: new { inventoryLotId = discovered.Id, input });
                return;
            }
            if (request.IncludeMissing)
            {
                var ids = await MissingLotsAsync(s, token);
                await locks.LockLotBalancesAsync(ids, token);
                await EnsureNoOverlapAsync(id, ids, token);
                var now = clock.UtcNow;
                var counters = await queries.SnapshotMovementCountsAsync(ids, now, token);
                var oldItems = await context.StocktakeItems.IgnoreQueryFilters().Where(i => i.StocktakeId == id &&
                    ids.Contains(i.InventoryLotId) && i.DeletedAt != null).ToDictionaryAsync(i => i.InventoryLotId, token);
                var newLots = await context.InventoryLots.AsNoTracking().Include(l => l.Balance).Where(l => ids.Contains(l.Id)).ToListAsync(token);
                foreach (var newLot in newLots)
                {
                    var balance = newLot.Balance;
                    if (oldItems.TryGetValue(newLot.Id, out var old))
                        s.RestorePreviewItem(old, balance.QuantityOnHand, now, counters.GetValueOrDefault(newLot.Id), balance.AverageUnitCost);
                    else
                        s.AddDiscoveredLot(newLot.Id, balance.QuantityOnHand, now, counters.GetValueOrDefault(newLot.Id), balance.AverageUnitCost);
                }
                if (ids.Length > 0)
                    audit.Record("STOCKTAKE_LOTS_REFRESHED", "STOCKTAKE", id, s.StoreId, newValues: ids);
                return;
            }
            var lotId = request.InventoryLotId;
            await locks.LockLotBalancesAsync([lotId], token);
            await EnsureNoOverlapAsync(id, [lotId], token);
            var lot = await context.InventoryLots.AsNoTracking().Include(l => l.Balance)
                .SingleOrDefaultAsync(l => l.Id == lotId && l.StoreProduct.StoreId == s.StoreId, token)
                ?? throw new NotFoundException("Inventory lot", lotId);
            var at = clock.UtcNow;
            var movementCounts = await queries.SnapshotMovementCountsAsync([lotId], at, token);
            var removedPreview = await context.StocktakeItems.IgnoreQueryFilters()
                .SingleOrDefaultAsync(i => i.StocktakeId == id && i.InventoryLotId == lotId && i.DeletedAt != null, token);
            if (removedPreview is not null)
                s.RestorePreviewItem(removedPreview, lot.Balance.QuantityOnHand, at, movementCounts.GetValueOrDefault(lotId), lot.Balance.AverageUnitCost);
            else
                s.AddDiscoveredLot(lotId, lot.Balance.QuantityOnHand, at, movementCounts.GetValueOrDefault(lotId), lot.Balance.AverageUnitCost);
            audit.Record("STOCKTAKE_LOT_ADDED", "STOCKTAKE", id, s.StoreId, newValues: new { inventoryLotId = lotId });
        }, token, lockStore: true);

    public Task<StocktakeResponse> CountAsync(Guid id, StocktakeCountsRequest request, CancellationToken token) =>
        MutateAsync(id, false, async (s, actor) =>
        {
            EnsureAssigned(s, actor);
            RequireCounting(s);
            var blind = s.BlindCounting && s.Items.Any(i => !i.IsCounted);
            await locks.ShareLockLotBalancesAsync(s.Items.Where(i => request.Counts.Any(c => c.ItemId == i.Id))
                .Select(i => i.InventoryLotId).ToArray(), token);
            foreach (var count in request.Counts)
            {
                var item = s.Items.SingleOrDefault(i => i.Id == count.ItemId)
                    ?? throw new NotFoundException("Stocktake item", count.ItemId);
                if (s.BlindCounting && item.IsCounted && count.CountedQuantity != item.CountedQuantity)
                    throw new BusinessRuleException("Số đếm đã lưu của lô này đang được khóa.");
                if (!blind && count.CountedQuantity != item.SystemQuantitySnapshot && !StockAdjustmentReasons.IsStocktake(count.ReasonCode))
                {
                    throw new BusinessRuleException("A reason code is required for every stocktake difference.",
                        new Dictionary<string, string[]> { [item.InventoryLotId.ToString()] = ["A reason code is required."] });
                }
            }
            var now = clock.UtcNow;
            foreach (var count in request.Counts)
            {
                s.RecordCount(count.ItemId, count.CountedQuantity, actor, now,
                    Texts.Clean(count.ReasonCode)?.ToUpperInvariant(), Texts.Clean(count.Note), count.UnitCost);
            }
            audit.Record("STOCKTAKE_COUNTS_RECORDED", "STOCKTAKE", s.Id, s.StoreId, newValues: request.Counts);
        }, token);

    public Task<StocktakeResponse> RefreshStaleAsync(Guid id, CancellationToken token) => MutateAsync(id, false, async (s, actor) =>
    {
        EnsureAssigned(s, actor);
        RequireCounting(s);
        await locks.ShareLockLotBalancesAsync(s.Items.Select(i => i.InventoryLotId).ToArray(), token);
        var stale = (await queries.StaleItemIdsAsync(id, token)).ToHashSet();
        var items = s.Items.Where(i => stale.Contains(i.Id)).ToList();
        var ids = items.Select(i => i.InventoryLotId).ToArray();
        var snapshotAt = clock.UtcNow;
        var movementCounts = await queries.SnapshotMovementCountsAsync(ids, snapshotAt, token);
        var lots = await context.InventoryLots.AsNoTracking().Include(l => l.Balance)
            .Where(l => ids.Contains(l.Id) && l.StoreProduct.StoreId == s.StoreId).ToDictionaryAsync(l => l.Id, token);
        foreach (var item in items)
        {
            if (!lots.TryGetValue(item.InventoryLotId, out var lot))
            {
                throw new BusinessRuleException($"Lot {item.InventoryLotId} is no longer available for counting.");
            }
            s.RefreshItem(item.Id, lot.Balance.QuantityOnHand, snapshotAt, movementCounts.GetValueOrDefault(item.InventoryLotId),
                lot.Balance.AverageUnitCost);
        }
        audit.Record("STOCKTAKE_SNAPSHOTS_REFRESHED", "STOCKTAKE", id, s.StoreId, newValues: ids);
    }, token);

    public Task<StocktakeResponse> SubmitAsync(Guid id, CancellationToken token) => MutateAsync(id, false, async (s, actor) =>
    {
        EnsureAssigned(s, actor);
        RequireCounting(s);
        await locks.ShareLockLotBalancesAsync(s.Items.Select(i => i.InventoryLotId).ToArray(), token);
        await ValidateCountsAsync(s, token);
        s.Submit();
        audit.Record("STOCKTAKE_SUBMITTED", "STOCKTAKE", s.Id, s.StoreId,
            new { status = "IN_PROGRESS" }, new { status = "PENDING_APPROVAL", submittedBy = actor });
    }, token, lockStore: true);

    public Task<StocktakeResponse> RequestRecountAsync(Guid id, CancelStocktakeRequest request, CancellationToken token) =>
        MutateAsync(id, true, async (s, _) =>
        {
            var before = new { status = EnumText.Format(s.Status), counts = s.Items.Select(i => new
                { i.InventoryLotId, i.CountedQuantity, i.CountedBy, i.CountedAt, i.ReasonCode, i.Note }).ToArray() };
            s.RequireRecount(Texts.Clean(request.Reason));
            var ids = s.Items.Select(i => i.InventoryLotId).ToArray();
            await locks.ShareLockLotBalancesAsync(ids, token);
            var at = clock.UtcNow;
            var movements = await queries.SnapshotMovementCountsAsync(ids, at, token);
            var lots = await context.InventoryLots.AsNoTracking().Include(l => l.Balance)
                .Where(l => ids.Contains(l.Id) && l.StoreProduct.StoreId == s.StoreId).ToDictionaryAsync(l => l.Id, token);
            foreach (var item in s.Items)
            {
                if (!lots.TryGetValue(item.InventoryLotId, out var lot))
                    throw new BusinessRuleException("A stocktake lot is no longer available for counting.");
                s.ResetForRecount(item.Id, lot.Balance.QuantityOnHand, at, movements.GetValueOrDefault(lot.Id), lot.Balance.AverageUnitCost);
            }
            audit.Record("STOCKTAKE_RECOUNT_REQUIRED", "STOCKTAKE", s.Id, s.StoreId, before,
                new { status = "RECOUNT_REQUIRED" }, Texts.Clean(request.Reason));
        }, token);

    private async Task ValidateCountsAsync(Stocktake s, CancellationToken token)
    {
        if ((await MissingLotsAsync(s, token)).Length > 0)
            throw new BusinessRuleException("Có lô phát sinh trong phạm vi. Hãy thêm các lô phát sinh và kiểm đếm trước khi duyệt.");
        var stale = (await queries.StaleItemIdsAsync(s.Id, token)).ToHashSet();
        var errors = new Dictionary<string, string[]>();
        foreach (var item in s.Items)
        {
            if (!item.IsCounted)
                errors[item.InventoryLotId.ToString()] = ["This lot has not been counted."];
            else if (stale.Contains(item.Id))
                errors[item.InventoryLotId.ToString()] = ["The snapshot is stale. Refresh and recount this lot."];
            else if (item.DifferenceQuantity > 0 && item.UnitCostSnapshot is null)
                errors[item.InventoryLotId.ToString()] = ["Enter a unit cost for this positive difference."];
            else if (item.DifferenceQuantity != 0 && !StockAdjustmentReasons.IsStocktake(item.ReasonCode))
                errors[item.InventoryLotId.ToString()] = ["A reason code is required for this difference."];
        }
        if (errors.Count > 0)
        {
            throw new BusinessRuleException("The stocktake cannot be completed; correct the listed lots.", errors);
        }
    }

    private async Task<Guid[]> MissingLotsAsync(Stocktake s, CancellationToken token)
    {
        var existing = s.Items.Select(i => i.InventoryLotId).ToArray();
        var lots = context.InventoryLots.AsNoTracking().Where(l =>
            l.StoreProduct.StoreId == s.StoreId && l.Balance.QuantityOnHand > 0 && !existing.Contains(l.Id));
        if (s.ScopeProductIds is { } products)
            lots = lots.Where(l => products.Contains(l.StoreProductId));
        else if (s.CategoryId is { } category)
        {
            var categories = await context.Categories.AsNoTracking().Select(c => new { c.Id, c.ParentId }).ToListAsync(token);
            var ids = CatalogRules.SubtreeIds(category, categories.Select(c => (c.Id, c.ParentId))).ToArray();
            lots = lots.Where(l => ids.Contains(l.StoreProduct.Product.CategoryId));
        }
        return await lots.Select(l => l.Id).ToArrayAsync(token);
    }

    public Task<StocktakeResponse> CompleteAsync(Guid id, CancellationToken token) => MutateAsync(id, true, async (s, actor) =>
    {
        if (s.Status != StocktakeStatus.PendingApproval)
            throw new BusinessRuleException("Only a PENDING_APPROVAL stocktake can be approved.");
        var ids = s.Items.Select(i => i.InventoryLotId).ToArray();
        await locks.LockLotBalancesAsync(ids, token);
        await ValidateCountsAsync(s, token);
        var selfApproved = s.Items.Any(i => i.CountedBy == actor);
        if (selfApproved && currentUser.Role is not ("ADMIN" or "STORE_OWNER"))
        {
            throw new BusinessRuleException("The person approving the stocktake must be different from every person who counted it.");
        }

        var lots = await context.InventoryLots.Include(l => l.Balance)
            .Where(l => ids.Contains(l.Id) && l.StoreProduct.StoreId == s.StoreId).ToDictionaryAsync(l => l.Id, token);
        foreach (var missing in ids.Except(lots.Keys))
        {
            throw new BusinessRuleException($"Lot {missing} is no longer available for adjustment.");
        }
        // Loose: a shortage leaves the loose stock first and opens packages for the rest, so a counted lot stays counted.
        var lines = s.Items.Select(i => new StockAdjustmentPosting.Line(lots[i.InventoryLotId], i.DifferenceQuantity!.Value,
            i.UnitCostSnapshot, i.Note, InventoryPackagingKind.Loose)).ToList();
        await posting.PostAsync(s.StoreId, actor, lines, "STOCKTAKE_DIFFERENCE", s.Note, s.Id, token);
        var before = new { s.StocktakeNumber, status = EnumText.Format(s.Status),
            quantities = s.Items.OrderBy(i => i.Id).Select(i => new { i.InventoryLotId,
                quantityOnHand = i.SystemQuantitySnapshot }).ToArray() };
        s.Complete(actor, clock.UtcNow);
        audit.Record("STOCKTAKE_COMPLETED", "STOCKTAKE", s.Id, s.StoreId, before,
            new { s.StocktakeNumber, status = EnumText.Format(s.Status), selfApproved,
                approvedBy = actor, approvedAt = s.CompletedAt,
                quantities = s.Items.OrderBy(i => i.Id).Select(i => new { i.InventoryLotId,
                    quantityOnHand = i.CountedQuantity, i.DifferenceQuantity, i.ReasonCode, i.Note, i.CountedBy, i.CountedAt }).ToArray() }, s.Note);
    }, token, lockStore: true);

    public Task<StocktakeResponse> CancelAsync(Guid id, CancelStocktakeRequest request, CancellationToken token) =>
        MutateAsync(id, false, (s, actor) =>
        {
            EnsureAssigned(s, actor, allowManager: true);
            s.Cancel();
            audit.Record("STOCKTAKE_CANCELLED", "STOCKTAKE", s.Id, s.StoreId, reason: Texts.Clean(request.Reason));
            return Task.CompletedTask;
        }, token);

    public async Task DeleteAsync(Guid id, CancellationToken token)
    {
        var actor = InventoryActors.Require(currentUser);
        var storeId = await ActiveStore.GetIdAsync(context, token);
        await using var transaction = await context.BeginTransactionAsync(token);
        await locks.LockStocktakeAsync(id, token);
        var s = await LoadAsync(id, storeId, token);
        EnsureAssigned(s, actor, allowManager: true);
        s.MarkDeleted(actor, clock.UtcNow);
        audit.Record("STOCKTAKE_DELETED", "STOCKTAKE", id, storeId);
        await context.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    private async Task<StocktakeResponse> MutateAsync(Guid id, bool manage, Func<Stocktake, Guid, Task> change,
        CancellationToken token, bool lockStore = false)
    {
        var actor = manage ? await InventoryActors.RequireManagerAsync(currentUser, permissions, "STOCKTAKES.COMPLETE", token) : InventoryActors.Require(currentUser);
        if (manage && currentUser.Role is not ("ADMIN" or "STORE_OWNER"))
            throw new ForbiddenException("Only the store owner or admin may approve or request a recount.");
        var storeId = await ActiveStore.GetIdAsync(context, token);
        await using var transaction = await context.BeginTransactionAsync(token);
        if (lockStore)
            await locks.LockStoreAsync(storeId, token);
        await locks.LockStocktakeAsync(id, token);
        var stocktake = await LoadAsync(id, storeId, token);
        await change(stocktake, actor);
        await context.SaveChangesAsync(token);
        var response = await queries.GetAsync(id, new(), token);
        await transaction.CommitAsync(token);
        return response;
    }

    private async Task<Stocktake> LoadAsync(Guid id, Guid storeId, CancellationToken token) =>
        await context.Stocktakes.Include(s => s.Items).SingleOrDefaultAsync(s => s.Id == id && s.StoreId == storeId, token)
        ?? throw new NotFoundException("Stocktake", id);

    private static void RequireCounting(Stocktake stocktake)
    {
        if (stocktake.Status != StocktakeStatus.InProgress)
        {
            throw new BusinessRuleException("Only an IN_PROGRESS stocktake can be counted, refreshed or completed.");
        }
    }

    private void EnsureAssigned(Stocktake stocktake, Guid actor, bool allowManager = false)
    {
        if (stocktake.AssignedTo is { } assignee && assignee != actor &&
            !(allowManager && currentUser.Role is ("ADMIN" or "STORE_OWNER")))
            throw new ForbiddenException("This stocktake is assigned to another user.");
    }
}
