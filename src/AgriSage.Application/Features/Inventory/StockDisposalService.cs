using System.Text.Json;
using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Permissions;
using AgriSage.Domain.Common;
using AgriSage.Domain.Features.Inventory;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Inventory;

// Owns both pending documents and the single atomic stock issue on manager confirmation.
public sealed class StockDisposalService(IAgriSageDbContext context, IRowLockService locks,
    ICurrentUserService user, IDateTimeProvider clock, AuditTrail audit, IPermissionEvaluator? permissions = null)
    : IStockDisposalService
{
    private const string Prefix = "DISPOSAL_";

    public async Task<StockDisposalView> CreateAsync(CreateStockDisposalRequest request, CancellationToken token)
    {
        var actor = await InventoryActors.RequireManagerAsync(user, permissions, "STOCK_DISPOSALS.CREATE", token);
        if (request.InventoryLotId == Guid.Empty || request.OperationKey == Guid.Empty || request.QuantityBase <= 0
            || !StockDisposalReasons.IsValid(request.ReasonCode) || request.Note?.Length > 1000)
            throw new BusinessRuleException("Thông tin phiếu xuất hủy không hợp lệ.");
        var store = await ActiveStore.GetIdAsync(context, token);
        await using var tx = await context.BeginTransactionAsync(token);
        await locks.LockStoreAsync(store, token);
        var replay = new InventoryWriteReplay<CreateStockDisposalRequest>(context, store, actor, "STOCK_DISPOSAL", request.OperationKey, request);
        if (await replay.FindAsync(token) is { } previous) return await ReadAsync(store, previous.ResultId, token);
        await locks.LockLotBalancesAsync([request.InventoryLotId], token);
        var lot = await LotAsync(store, request.InventoryLotId, token);
        EnsureQuantity(lot, request.QuantityBase);
        var packages = Packages(lot, request);
        var reason = request.ReasonCode.Trim().ToUpperInvariant();
        if (reason == "EXPIRED" && !(lot.ExpiryDate < BusinessCalendar.Today(clock.UtcNow)))
            throw new BusinessRuleException("Lô hàng chưa hết hạn sử dụng.");
        var pending = await (from m in Documents(store) join i in context.StockMovementItems on m.Id equals i.StockMovementId
            where m.Status == StockMovementStatus.Draft && i.InventoryLotId == lot.Id select m.Id).AnyAsync(token);
        if (pending) throw new ConflictException("Lô hàng đã có phiếu xuất hủy chờ xác nhận. Hãy xử lý phiếu đó trước.");
        var now = clock.UtcNow;
        var movement = new StockMovement(store, await DocumentNumbers.NextMovementNumberAsync(context, BusinessCalendar.Today(now), token),
            StockMovementType.AdjustmentOut, now, actor, reasonCode: Prefix + reason, reason: Texts.Clean(request.Note));
        var cost = lot.Balance.AverageUnitCost ?? 0;
        var value = request.QuantityBase == lot.Balance.QuantityOnHand ? lot.Balance.TotalCostValue
            : Math.Min(lot.Balance.TotalCostValue, CostRounding.RoundUnitCost(request.QuantityBase * cost));
        movement.AddPendingDisposal(lot.Id, request.QuantityBase, cost, value,
            packages is null ? null : JsonSerializer.Serialize(packages));
        context.StockMovements.Add(movement);
        replay.Record(movement.Id, now);
        audit.Record("STOCK_DISPOSAL_SUBMITTED", "STOCK_MOVEMENT", movement.Id, store,
            newValues: new { movement.MovementNumber, lotId = lot.Id, request.QuantityBase, packages, reason, value }, reason: request.Note);
        await context.SaveChangesAsync(token);
        var result = await ReadAsync(store, movement.Id, token);
        await tx.CommitAsync(token);
        return result;
    }

    public async Task<StockDisposalView> ConfirmAsync(Guid id, CancellationToken token)
    {
        var actor = InventoryActors.Require(user, manage: true);
        var store = await ActiveStore.GetIdAsync(context, token);
        await using var tx = await context.BeginTransactionAsync(token);
        await locks.LockStoreAsync(store, token);
        var movement = await Documents(store).Include(m => m.Items).SingleOrDefaultAsync(m => m.Id == id, token)
            ?? throw new NotFoundException("Stock disposal", id);
        if (movement.Status == StockMovementStatus.Posted) return await ReadAsync(store, id, token);
        if (movement.Status != StockMovementStatus.Draft) throw new ConflictException("Phiếu xuất hủy không còn chờ xác nhận.");
        var line = movement.Items.Single();
        await locks.LockLotBalancesAsync([line.InventoryLotId], token);
        var lot = await LotAsync(store, line.InventoryLotId, token);
        EnsureQuantity(lot, -line.QuantityDeltaBase);
        var before = new { lot.Balance.QuantityOnHand, lot.Balance.TotalCostValue };
        // Quantity and WAC are rechecked after the locks; no client value or old request snapshot is posted.
        var change = Issue(lot, -line.QuantityDeltaBase, Decode(line.Note));
        movement.ConfirmDisposal(actor, clock.UtcNow, change);
        audit.Record("STOCK_DISPOSAL_CONFIRMED", "STOCK_MOVEMENT", id, store, before,
            new { lot.Balance.QuantityOnHand, lot.Balance.TotalCostValue, value = change.TotalCost }, movement.Reason);
        await context.SaveChangesAsync(token);
        var result = await ReadAsync(store, id, token);
        await tx.CommitAsync(token);
        return result;
    }

    public async Task<StockDisposalView> CancelAsync(Guid id, CancellationToken token)
    {
        var actor = await InventoryActors.RequireManagerAsync(user, permissions, "STOCK_DISPOSALS.CREATE", token);
        var store = await ActiveStore.GetIdAsync(context, token);
        await using var tx = await context.BeginTransactionAsync(token);
        await locks.LockStoreAsync(store, token);
        var movement = await Documents(store).SingleOrDefaultAsync(m => m.Id == id, token)
            ?? throw new NotFoundException("Stock disposal", id);
        if (movement.CreatedBy != actor && user.Role is not ("ADMIN" or "STORE_OWNER")) throw new ForbiddenException();
        if (movement.Status == StockMovementStatus.Cancelled) return await ReadAsync(store, id, token);
        if (movement.Status != StockMovementStatus.Draft) throw new ConflictException("Chỉ hủy được phiếu đang chờ xác nhận.");
        movement.Cancel();
        audit.Record("STOCK_DISPOSAL_CANCELLED", "STOCK_MOVEMENT", id, store, reason: movement.Reason);
        await context.SaveChangesAsync(token);
        var result = await ReadAsync(store, id, token);
        await tx.CommitAsync(token);
        return result;
    }

    public async Task<StockDisposalView> GetAsync(Guid id, CancellationToken token) =>
        await ReadAsync(await ActiveStore.GetIdAsync(context, token), id, token);

    public async Task<PagedResult<StockDisposalView>> ListAsync(StockDisposalListRequest request, CancellationToken token)
    {
        var store = await ActiveStore.GetIdAsync(context, token);
        var query = Rows(store);
        if (!string.IsNullOrWhiteSpace(request.Search)) {
            var term = request.Search.Trim().ToLowerInvariant();
            query = query.Where(r => r.Movement.MovementNumber.ToLower().Contains(term)
                || (r.Lot.StoreProduct.StoreSku ?? r.Lot.StoreProduct.Product.Sku).ToLower().Contains(term)
                || r.Lot.StoreProduct.Product.Name.ToLower().Contains(term)
                || (r.Lot.LotNumber != null && r.Lot.LotNumber.ToLower().Contains(term)));
        }
        if (!string.IsNullOrWhiteSpace(request.Status)) {
            var status = request.Status == "PENDING_CONFIRMATION" ? StockMovementStatus.Draft
                : request.Status == "COMPLETED" ? StockMovementStatus.Posted : StockMovementStatus.Cancelled;
            query = query.Where(r => r.Movement.Status == status);
        }
        var count = await query.LongCountAsync(token);
        var items = await Project(query.OrderByDescending(r => r.Movement.OccurredAt).ThenByDescending(r => r.Movement.Id)
            .Skip(request.Skip).Take(request.PageSize)).ToArrayAsync(token);
        return new(items.Select(ToView).ToArray(), request.Page, request.PageSize, count);
    }

    private IQueryable<StockMovement> Documents(Guid store) => context.StockMovements.Where(m => m.StoreId == store
        && m.MovementType == StockMovementType.AdjustmentOut && m.ReasonCode != null && m.ReasonCode.StartsWith(Prefix));
    private async Task<InventoryLot> LotAsync(Guid store, Guid id, CancellationToken token) =>
        await context.InventoryLots.Include(l => l.Balance).SingleOrDefaultAsync(l => l.Id == id && l.StoreProduct.StoreId == store, token)
            ?? throw new NotFoundException("Inventory lot", id);
    private static void EnsureQuantity(InventoryLot lot, long quantity)
    {
        if (quantity <= 0 || quantity > lot.Balance.AvailableQuantity)
            throw new ConflictException("Số lượng xuất hủy vượt tồn chưa giữ cho đơn. Hãy kiểm tra lại số dư lô hàng.");
    }
    private async Task<StockDisposalView> ReadAsync(Guid store, Guid id, CancellationToken token) =>
        ToView(await Project(Rows(store).Where(r => r.Movement.Id == id)).SingleOrDefaultAsync(token) ?? throw new NotFoundException("Stock disposal", id));

    private static DisposalPackages? Packages(InventoryLot lot, CreateStockDisposalRequest request)
    {
        if (request.WholePackageCount is null && request.LooseBaseQuantity is null) return null;
        var balance = lot.Balance;
        if (!balance.PackagingConfirmed || request.WholePackageCount is not (>= 0) || request.LooseBaseQuantity is not (>= 0)
            || (decimal)request.WholePackageCount * balance.StockPackagingConversion + request.LooseBaseQuantity != request.QuantityBase)
            throw new BusinessRuleException("Số bao nguyên và hàng lẻ phải khớp tổng số lượng xuất hủy của lô đã đối chiếu.");
        if (!lot.CanIssueCounted(request.WholePackageCount.Value, request.LooseBaseQuantity.Value))
            throw new ConflictException("Lô không còn đủ bao nguyên hoặc hàng lẻ chưa giữ cho đơn. Hãy kiểm tra lại số dư lô hàng.");
        return new(request.WholePackageCount.Value, request.LooseBaseQuantity.Value, balance.StockPackagingConversion!.Value);
    }

    // A lot never counted has no counts to follow. A request without packages takes loose stock first, then opens packages.
    private static LotBalanceChange Issue(InventoryLot lot, long quantity, DisposalPackages? packages)
    {
        if (packages is null || !lot.Balance.PackagingConfirmed) return lot.IssueUnreserved(quantity, InventoryPackagingKind.Loose);
        if (packages.Conversion != lot.Balance.StockPackagingConversion || !lot.CanIssueCounted(packages.Whole, packages.Loose))
            throw new ConflictException("Số bao nguyên hoặc hàng lẻ của lô đã thay đổi. Hãy hủy phiếu và lập lại sau khi đối chiếu.");
        return lot.IssueCounted(packages.Whole, packages.Loose);
    }

    private static DisposalPackages? Decode(string? metadata) =>
        metadata is null ? null : JsonSerializer.Deserialize<DisposalPackages>(metadata);

    private static StockDisposalView ToView(DisposalProjection row) => Decode(row.Metadata) is { } packages
        ? row.View with { WholePackageCount = packages.Whole, LooseBaseQuantity = packages.Loose, PackageUnit = row.PackageUnit }
        : row.View;

    private sealed record DisposalProjection(StockDisposalView View, string? Metadata, string? PackageUnit);
    private sealed class DisposalRow
    {
        public StockMovement Movement { get; init; } = null!;
        public StockMovementItem Item { get; init; } = null!;
        public InventoryLot Lot { get; init; } = null!;
    }
    private IQueryable<DisposalRow> Rows(Guid store) =>
        from m in Documents(store).AsNoTracking()
        join i in context.StockMovementItems.AsNoTracking() on m.Id equals i.StockMovementId
        join l in context.InventoryLots.AsNoTracking() on i.InventoryLotId equals l.Id
        select new DisposalRow { Movement = m, Item = i, Lot = l };
    private IQueryable<DisposalProjection> Project(IQueryable<DisposalRow> rows) =>
        from r in rows
        let m = r.Movement
        let i = r.Item
        let l = r.Lot
        select new DisposalProjection(new StockDisposalView(m.Id, m.MovementNumber,
            m.Status == StockMovementStatus.Draft ? "PENDING_CONFIRMATION" : m.Status == StockMovementStatus.Posted ? "COMPLETED" : "CANCELLED",
            l.Id, l.StoreProductId, l.StoreProduct.StoreSku ?? l.StoreProduct.Product.Sku, l.StoreProduct.Product.Name, l.LotNumber,
            l.StoreProduct.Product.Packagings.Where(p => p.IsBaseUnit).Select(p => p.Unit.Code).FirstOrDefault() ?? "",
            l.ExpiryDate, -i.QuantityDeltaBase, l.Balance.QuantityOnHand, l.Balance.QuantityReserved,
            i.TotalCostSnapshot, m.ReasonCode!.Substring(9), m.Reason, m.CreatedBy,
            context.Users.IgnoreQueryFilters().Where(u => u.Id == m.CreatedBy).Select(u => u.FullName).FirstOrDefault() ?? "",
            m.OccurredAt, m.PostedBy,
            context.Users.IgnoreQueryFilters().Where(u => u.Id == m.PostedBy).Select(u => u.FullName).FirstOrDefault(), m.PostedAt, null, null, null), i.Note,
            l.StoreProduct.Product.Packagings.Where(p => p.Id == l.Balance.StockPackagingId).Select(p => p.Unit.Code).FirstOrDefault());
}
