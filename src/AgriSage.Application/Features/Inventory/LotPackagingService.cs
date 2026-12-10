using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Permissions;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Inventory;

public sealed record ConfirmLotPackagingRequest(Guid PackagingId, long WholePackageCount, long LooseBaseQuantity,
    long ExpectedVersion, Guid OperationKey, string Reason);
public sealed record OpenLotPackagesRequest(long PackageCount, long ExpectedVersion, Guid OperationKey, string Reason);

public sealed partial class LotPackagingService(IAgriSageDbContext context, IRowLockService locks,
    ICurrentUserService user, IDateTimeProvider clock, AuditTrail audit, IInventoryService inventory, IPermissionEvaluator permissions)
{
    public Task<InventoryLotResponse> ConfirmAsync(Guid id, ConfirmLotPackagingRequest request, CancellationToken token) =>
        ChangeAsync(id, request, request.OperationKey, request.ExpectedVersion, request.Reason, "LOT_PACKAGING_CONFIRM",
            "INVENTORY.CONFIRM_PACKAGING", (lot, mode) => {
                if (request.PackagingId != mode.PackagingId || request.WholePackageCount < 0 || request.LooseBaseQuantity < 0)
                    throw new BusinessRuleException("Quy cách hoặc số bao nguyên, hàng lẻ không hợp lệ.");
                lot.ConfirmPackaging(mode.PackagingId, mode.Conversion, request.WholePackageCount, request.LooseBaseQuantity);
            }, token);

    public Task<InventoryLotResponse> OpenAsync(Guid id, OpenLotPackagesRequest request, CancellationToken token) =>
        ChangeAsync(id, request, request.OperationKey, request.ExpectedVersion, request.Reason, "LOT_PACKAGING_OPEN",
            "INVENTORY.OPEN_PACKAGES", (lot, mode) => {
                if (!LotPackagingPolicy.Confirmed(lot, mode) || request.PackageCount <= 0)
                    throw new BusinessRuleException("Lô chưa được đối chiếu hoặc số bao cần mở không hợp lệ.");
                lot.OpenPackages(request.PackageCount, BusinessCalendar.Today(clock.UtcNow));
            }, token);

    private async Task<InventoryLotResponse> ChangeAsync<T>(Guid id, T request, Guid key, long version, string reason,
        string operation, string permission, Action<AgriSage.Domain.Features.Inventory.Entities.InventoryLot, LotPackagingMode> change,
        CancellationToken token)
    {
        var actor = await InventoryActors.RequireManagerAsync(user, permissions, permission, token);
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1000 || version < 0)
            throw new BusinessRuleException("Cần lý do và phiên bản tồn kho hợp lệ.");
        var store = await ActiveStore.GetIdAsync(context, token);
        await using var tx = await context.BeginTransactionAsync(token);
        await locks.LockStoreAsync(store, token);
        var replay = new InventoryWriteReplay<object>(context, store, actor, operation, key, new { lotId = id, request });
        if (await replay.FindAsync(token) is not null) return await inventory.GetLotAsync(id, token);
        await locks.LockLotBalancesAsync([id], token);
        var lot = await context.InventoryLots.Include(l => l.Balance)
            .SingleOrDefaultAsync(l => l.Id == id && l.StoreProduct.StoreId == store, token)
            ?? throw new NotFoundException("Inventory lot", id);
        // A long-lived caller might have loaded a preview before acquiring the lock.
        var currentVersion = await context.InventoryLotBalances.AsNoTracking()
            .Where(b => b.InventoryLotId == id).Select(b => b.Version).SingleAsync(token);
        if (currentVersion != version || lot.Balance.Version != currentVersion)
            throw new ConflictException("Tồn hoặc đóng gói vừa thay đổi. Hãy tải lại trước khi xác nhận.");
        var modes = await LotPackagingPolicy.LoadAsync(context, [lot.StoreProductId], token);
        if (!modes.TryGetValue(lot.StoreProductId, out var mode))
            throw new BusinessRuleException("Sản phẩm không có quy cách bao quản lý trên đơn vị cơ sở đo lường.");
        var before = new { lot.Balance.QuantityOnHand, lot.Balance.QuantityReserved, lot.Balance.TotalCostValue,
            lot.Balance.WholePackageCount, lot.Balance.LooseBaseQuantity, lot.Balance.Version };
        change(lot, mode);
        audit.Record(operation, "INVENTORY_LOT", id, store, before,
            new { lot.Balance.WholePackageCount, lot.Balance.LooseBaseQuantity, mode.PackagingId, mode.Conversion }, reason.Trim());
        replay.Record(id, clock.UtcNow);
        await context.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return await inventory.GetLotAsync(id, token);
    }
}
