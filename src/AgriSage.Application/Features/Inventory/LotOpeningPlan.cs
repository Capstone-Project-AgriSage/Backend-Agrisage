using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Inventory;

public sealed record LotOpeningLine(Guid LotId, string? LotNumber, DateOnly? ExpiryDate, long PackageCount, long Version);
public sealed record LotOpeningPlan(Guid StoreProductId, long QuantityBase, long WholeQuantityBase, string BaseUnit,
    string PackageUnit, long Conversion, long AvailableLoose, long Shortage, IReadOnlyList<LotOpeningLine> Lines);
public sealed record ExecuteLotOpeningPlan(Guid StoreProductId, long QuantityBase, long WholeQuantityBase,
    Guid OperationKey, string Reason, IReadOnlyList<LotOpeningLine> Lines);

public sealed partial class LotPackagingService
{
    public async Task<LotOpeningPlan> PreviewOpeningAsync(Guid storeProductId, long quantityBase, long wholeQuantityBase, CancellationToken token)
    {
        await InventoryActors.RequireManagerAsync(user, permissions, "INVENTORY.OPEN_PACKAGES", token);
        var store = await ActiveStore.GetIdAsync(context, token);
        await using var read = await context.BeginSnapshotReadAsync(token);
        return await BuildOpeningPlan(store, storeProductId, quantityBase, wholeQuantityBase, false, token);
    }
    public async Task<LotOpeningPlan> ExecuteOpeningAsync(ExecuteLotOpeningPlan request, CancellationToken token)
    {
        var actor = await InventoryActors.RequireManagerAsync(user, permissions, "INVENTORY.OPEN_PACKAGES", token);
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 1000 || request.Lines is null)
            throw new BusinessRuleException("Cần lý do xác nhận mở bao.");
        var store = await ActiveStore.GetIdAsync(context, token);
        await using var tx = await context.BeginTransactionAsync(token);
        await locks.LockStoreAsync(store, token);
        var replay = new InventoryWriteReplay<ExecuteLotOpeningPlan>(context, store, actor, "LOT_OPENING_PLAN", request.OperationKey, request);
        if (await replay.FindAsync(token) is not null)
            return await BuildOpeningPlan(store, request.StoreProductId, request.QuantityBase, request.WholeQuantityBase, false, token);
        var ids = await context.InventoryLots.AsNoTracking().Where(l => l.StoreProductId == request.StoreProductId && l.StoreProduct.StoreId == store)
            .Select(l => l.Id).ToArrayAsync(token);
        await locks.LockLotBalancesAsync(ids, token);
        var plan = await BuildOpeningPlan(store, request.StoreProductId, request.QuantityBase, request.WholeQuantityBase, true, token);
        if (plan.Shortage > 0 || plan.Lines.Count == 0 || !plan.Lines.SequenceEqual(request.Lines))
            throw new ConflictException("Tồn hoặc đề xuất mở bao đã thay đổi. Hãy tải lại đề xuất.");
        foreach (var line in plan.Lines)
        {
            var lot = context.InventoryLots.Local.Single(l => l.Id == line.LotId);
            lot.OpenPackages(line.PackageCount, BusinessCalendar.Today(clock.UtcNow));
            audit.Record("LOT_PACKAGING_OPEN", "INVENTORY_LOT", lot.Id, store,
                newValues: new { line.PackageCount, lot.Balance.WholePackageCount, lot.Balance.LooseBaseQuantity }, reason: request.Reason.Trim());
        }
        replay.Record(request.StoreProductId, clock.UtcNow);
        await context.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return plan;
    }
    private async Task<LotOpeningPlan> BuildOpeningPlan(Guid store, Guid product, long quantity, long wholeDemand, bool tracked, CancellationToken token)
    {
        if (product == Guid.Empty || quantity <= 0 || wholeDemand < 0)
            throw new BusinessRuleException("Số lượng cần bán không hợp lệ.");
        var modes = await LotPackagingPolicy.LoadAsync(context, [product], token);
        if (!modes.TryGetValue(product, out var mode)) throw new BusinessRuleException("Sản phẩm không quản lý bao nguyên và hàng lẻ.");
        var query = context.InventoryLots.Include(l => l.Balance).Where(l => l.StoreProductId == product && l.StoreProduct.StoreId == store
            && l.Status == InventoryLotStatus.Active && (l.ExpiryDate == null || l.ExpiryDate >= BusinessCalendar.Today(clock.UtcNow)));
        var lots = await (tracked ? query : query.AsNoTracking()).ToListAsync(token);
        return PlanOpening(product, mode, lots, BusinessCalendar.Today(clock.UtcNow), quantity, wholeDemand);
    }

    public static LotOpeningPlan PlanOpening(Guid product, LotPackagingMode mode, IEnumerable<InventoryLot> candidates, DateOnly today, long quantity, long wholeDemand)
    {
        var lots = candidates.Where(l => l.StoreProductId == product && l.IsEligibleForSale(today) && LotPackagingPolicy.Confirmed(l, mode))
            .OrderBy(l => l.ExpiryDate ?? DateOnly.MaxValue).ThenBy(l => l.CreatedAt).ThenBy(l => l.Id).ToList();
        var loose = lots.Sum(l => l.Balance.AvailableLooseBaseQuantity);
        var need = quantity;
        var wholeLeft = wholeDemand;
        var lines = new List<LotOpeningLine>();
        var canOpen = new Dictionary<Guid, long>();
        foreach (var lot in lots)
        {
            var available = lot.Balance.AvailableWholeBaseQuantity;
            var keep = Math.Min(wholeLeft, available);
            // Preserve packages needed by whole-package lines in the same cart.
            keep = Math.Min(available, checked((keep / mode.Conversion + (keep % mode.Conversion > 0 ? 1 : 0)) * mode.Conversion));
            wholeLeft -= Math.Min(wholeLeft, keep);
            canOpen[lot.Id] = (available - keep) / mode.Conversion;
        }
        void Open(InventoryLot lot)
        {
            var count = Math.Min(canOpen[lot.Id], need / mode.Conversion + (need % mode.Conversion > 0 ? 1 : 0));
            if (count <= 0) return;
            lines.Add(new(lot.Id, lot.LotNumber, lot.ExpiryDate, count, lot.Balance.Version));
            need = Math.Max(0, need - count * mode.Conversion);
        }
        // Urgent lots must be handled first, even if opening a package is necessary.
        foreach (var lot in lots.Where(l => StockPickingPolicy.IsUrgent(l.ExpiryDate, today)))
        {
            need = Math.Max(0, need - lot.Balance.AvailableLooseBaseQuantity);
            Open(lot);
        }
        var regular = lots.Where(l => !StockPickingPolicy.IsUrgent(l.ExpiryDate, today)).ToList();
        // Use all existing non-urgent loose stock in FEFO order before opening more packages.
        foreach (var lot in regular) need = Math.Max(0, need - lot.Balance.AvailableLooseBaseQuantity);
        foreach (var lot in regular) Open(lot);
        return new(product, quantity, wholeDemand, mode.BaseUnit, mode.UnitCode, mode.Conversion, loose, Math.Max(need, wholeLeft), lines);
    }
}
