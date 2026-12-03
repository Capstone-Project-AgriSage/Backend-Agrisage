using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Inventory;

public sealed class StockAdjustmentService(IAgriSageDbContext context, IRowLockService locks,
    ICurrentUserService currentUser, StockAdjustmentPosting posting, IInventoryService inventory,
    AuditTrail? audit = null, AgriSage.Application.Features.Permissions.IPermissionEvaluator? permissions = null) : IStockAdjustmentService
{
    public async Task<StockMovementResponse> CreateAsync(StockAdjustmentRequest request, CancellationToken token)
    {
        var actor = await InventoryActors.RequireManagerAsync(currentUser, permissions, "STOCK_ADJUSTMENTS.CREATE", token);
        var storeId = await ActiveStore.GetIdAsync(context, token);
        await using var transaction = await context.BeginTransactionAsync(token);
        InventoryWriteReplay<StockAdjustmentRequest>? replay = null;
        if (request.OperationKey is { } key)
        {
            await locks.LockStoreAsync(storeId, token);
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

        var lines = request.Lines.Select(l => new StockAdjustmentPosting.Line(lots[l.InventoryLotId], l.QuantityDeltaBase, l.UnitCost)).ToList();
        var before = new { lots = lots.Values.OrderBy(l => l.Id).Select(l => new
            { l.Id, l.Balance.QuantityOnHand, l.Balance.TotalCostValue }).ToArray() };
        var movements = await posting.PostAsync(storeId, actor, lines, request.ReasonCode.Trim().ToUpperInvariant(), request.Note.Trim(), null, token);
        audit?.Record("INVENTORY_ADJUSTED", "STOCK_MOVEMENT", movements.Single().Id, storeId, before,
            new { movements.Single().MovementNumber, reasonCode = request.ReasonCode.Trim().ToUpperInvariant(),
                lots = lots.Values.OrderBy(l => l.Id).Select(l => new
                    { l.Id, l.Balance.QuantityOnHand, l.Balance.TotalCostValue }).ToArray() }, request.Note.Trim());
        replay?.Record(movements.Single().Id, movements.Single().OccurredAt);
        await context.SaveChangesAsync(token);
        var response = await inventory.GetMovementAsync(movements.Single().Id, token);
        await transaction.CommitAsync(token);
        return response;
    }
}
