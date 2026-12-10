using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using Microsoft.EntityFrameworkCore;
using FluentValidation;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;

namespace AgriSage.Application.Features.Inventory;

public sealed partial class StockAdjustmentService(IAgriSageDbContext context, IRowLockService locks,
    ICurrentUserService currentUser, StockAdjustmentPosting posting, IInventoryService inventory,
    AuditTrail? audit = null, AgriSage.Application.Features.Permissions.IPermissionEvaluator? permissions = null,
    IFileStorageService? storage = null) : IStockAdjustmentService, IStockAdjustmentReviewService
{
    public async Task<StockMovementResponse> CreateAsync(StockAdjustmentRequest request, CancellationToken token)
    {
        var actor = await InventoryActors.RequireManagerAsync(currentUser, permissions, "STOCK_ADJUSTMENTS.CREATE", token);
        await new StockAdjustmentRequestValidator().ValidateAndThrowAsync(request, token);
        if (!string.IsNullOrWhiteSpace(request.EvidenceImageUrl)
            && (audit is null || storage?.KeyFromPublicUrl(request.EvidenceImageUrl, StorageArea.DeliveryProofs) is null))
            throw new BusinessRuleException("Minh chứng phải là hình ảnh đã tải lên hệ thống.");
        var storeId = await ActiveStore.GetIdAsync(context, token);
        await using var transaction = await context.BeginTransactionAsync(token);
        await locks.LockStoreAsync(storeId, token);
        InventoryWriteReplay<StockAdjustmentRequest>? replay = null;
        if (request.OperationKey is { } key)
        {
            replay = new(context, storeId, actor, "STOCK_ADJUSTMENT", key, request);
            if (await replay.FindAsync(token) is { } previous)
                return await inventory.GetMovementAsync(previous.ResultId, token);
        }
        var ids = request.Lines.Select(l => l.InventoryLotId).ToArray();
        await locks.LockLotBalancesAsync(ids, token);
        var lots = await context.InventoryLots.Include(l => l.Balance)
            .Where(l => ids.Contains(l.Id) && l.StoreProduct.StoreId == storeId).ToDictionaryAsync(l => l.Id, token);
        foreach (var id in ids)
        {
            if (!lots.ContainsKey(id))
            {
                throw new NotFoundException("Inventory lot", id);
            }
        }

        if (await (from m in Documents(storeId) join i in context.StockMovementItems on m.Id equals i.StockMovementId
            where m.Status == StockMovementStatus.Draft && ids.Contains(i.InventoryLotId) select m.Id).AnyAsync(token))
            throw new ConflictException("Lô đã có yêu cầu điều chỉnh chờ duyệt.");
        var now = posting.Now;
        var movement = new StockMovement(storeId, await DocumentNumbers.NextMovementNumberAsync(context, BusinessCalendar.Today(now), token),
            request.Lines[0].QuantityDeltaBase > 0 ? StockMovementType.AdjustmentIn : StockMovementType.AdjustmentOut,
            now, actor, reasonCode: Prefix + request.ReasonCode.Trim().ToUpperInvariant(), reason: request.Note.Trim());
        foreach (var line in request.Lines)
        {
            var lot = lots[line.InventoryLotId];
            var b = lot.Balance;
            if ((line.ExpectedQuantity is { } expected && expected != b.QuantityOnHand)
                || (line.ExpectedVersion is { } version && version != b.Version))
                throw new ConflictException("Tồn kho đã thay đổi. Hãy tải lại lô trước khi lập yêu cầu.");
            ValidateCount(lot, line.QuantityDeltaBase, line.WholePackageCount, line.LooseBaseQuantity);
            var cost = line.QuantityDeltaBase > 0 ? line.UnitCost ?? b.AverageUnitCost : b.AverageUnitCost;
            if (cost is null) throw new BusinessRuleException("Cần giá vốn cho số lượng tăng thêm của lô trống.");
            var value = line.QuantityDeltaBase == -b.QuantityOnHand ? b.TotalCostValue : Math.Abs(line.QuantityDeltaBase) * cost.Value;
            movement.AddPendingAdjustment(lot.Id, line.QuantityDeltaBase, cost.Value, value,
                Encode(new(b.QuantityOnHand, b.Version, b.WholePackageCount, b.LooseBaseQuantity, line.WholePackageCount, line.LooseBaseQuantity)));
        }
        context.StockMovements.Add(movement);
        audit?.Record("STOCK_ADJUSTMENT_SUBMITTED", "STOCK_MOVEMENT", movement.Id, storeId,
            newValues: new { movement.MovementNumber, request.EvidenceImageUrl }, reason: request.Note.Trim());
        replay?.Record(movement.Id, now);
        await context.SaveChangesAsync(token);
        var response = await inventory.GetMovementAsync(movement.Id, token);
        await transaction.CommitAsync(token);
        return response;
    }
}
