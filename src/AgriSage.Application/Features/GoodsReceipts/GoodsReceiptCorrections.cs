using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Inventory;
using AgriSage.Domain.Features.GoodsReceipts.Enums;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;

namespace AgriSage.Application.Features.GoodsReceipts;

public sealed record SupplierReturnLine(Guid ReceiptItemId, long BaseQuantity);
public sealed record GoodsReceiptCorrectionRequest(string Reason, Guid OperationKey, IReadOnlyList<SupplierReturnLine>? Lines = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Resolution = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateOnly? ExpectedOn = null);
public sealed record ReceiptCorrectionView(Guid Id, string MovementNumber, string ReasonCode, DateTimeOffset? PostedAt);

public sealed class GoodsReceiptCorrections(IAgriSageDbContext context, IRowLockService locks,
    ICurrentUserService user, IDateTimeProvider clock, IInventoryService inventory, AuditTrail audit)
{
    private sealed record CorrectionIdentity(Guid ReceiptId, GoodsReceiptCorrectionRequest Request);
    public async Task<StockMovementResponse> PostAsync(Guid receiptId, GoodsReceiptCorrectionRequest request,
        bool reverse, CancellationToken token)
    {
        var reason = Texts.Clean(request.Reason);
        if (reason is null || reason.Length > 1000)
            throw new BusinessRuleException("Enter a correction reason of at most 1,000 characters.");
        if (reverse ? request.Lines is { Count: > 0 } : request.Lines is not { Count: > 0 and <= 500 })
            throw new BusinessRuleException("Select return lines, or reverse the entire receipt.");
        var actor = InventoryActors.Require(user, manage: true);
        var store = await ActiveStore.GetIdAsync(context, token);
        if (request.ExpectedOn.HasValue && (reverse || request.Resolution != "REPLACEMENT" || request.ExpectedOn < BusinessCalendar.Today(clock.UtcNow)))
            throw new BusinessRuleException("Ngày dự kiến chỉ áp dụng cho giao bù và không được trước hôm nay.");
        await using var transaction = await context.BeginTransactionAsync(token);
        await locks.LockStoreAsync(store, token);
        await locks.LockGoodsReceiptAsync(receiptId, token);
        var kind = reverse ? "RECEIPT_REVERSAL" : "SUPPLIER_RETURN";
        var replay = new InventoryWriteReplay<CorrectionIdentity>(
            context, store, actor, kind, request.OperationKey, new(receiptId, request));
        if (await replay.FindAsync(token) is { } previous)
            return await inventory.GetMovementAsync(previous.ResultId, token);

        if (reverse ? request.Resolution is not null : request.Resolution is not ("REFUND" or "REPLACEMENT"))
            throw new BusinessRuleException("Choose REFUND or REPLACEMENT for a supplier return; a receipt reversal has no return resolution.");

        var receipt = await context.GoodsReceipts.Include(doc => doc.Items)
            .SingleOrDefaultAsync(doc => doc.Id == receiptId && doc.StoreId == store, token)
            ?? throw new NotFoundException("Goods receipt", receiptId);
        if (receipt.Status != GoodsReceiptStatus.Confirmed)
            throw new BusinessRuleException("Only confirmed receipts can be returned or reversed.");
        if (reverse && receipt.Items.Any(item => item.ReturnedRejectedQuantity > 0))
            throw new BusinessRuleException("Phiếu đã xử lý hàng lỗi, không thể đảo phiếu nhập.");
        var replacementLinks = await GoodsReceiptReturns.LinksAsync(context, store, token);
        var allocated = replacementLinks.SelectMany(link => link.Lines).GroupBy(line => line.ReceiptItemId)
            .ToDictionary(group => group.Key, group => group.Sum(line => line.BaseQuantity));
        if (reverse && receipt.Items.Any(item => allocated.ContainsKey(item.Id)))
            throw new BusinessRuleException("Phiếu đã liên kết giao bù, không thể đảo phiếu nhập.");
        var source = await context.StockMovements.Include(m => m.Items).SingleOrDefaultAsync(m =>
            m.GoodsReceiptId == receiptId && m.MovementType == StockMovementType.StockIn && m.Status == StockMovementStatus.Posted, token)
            ?? throw new BusinessRuleException("The receipt has no posted stock entry.");

        var lines = reverse ? receipt.Items.Where(i => i.BaseQuantity > 0).Select(i => new SupplierReturnLine(i.Id, i.BaseQuantity)).ToArray()
            : request.Lines!.ToArray();
        if (lines.Any(line => line.BaseQuantity <= 0) || lines.Select(line => line.ReceiptItemId).Distinct().Count() != lines.Length)
            throw new BusinessRuleException("Each receipt line must appear once, with a positive quantity.");
        var receiptItems = receipt.Items.ToDictionary(i => i.Id);
        if (lines.Any(line => !receiptItems.TryGetValue(line.ReceiptItemId, out var i) || i.InventoryLotId is null))
            throw new BusinessRuleException("A selected item does not belong to the receipt or has no inventory lot.");
        var ids = lines.Select(line => receiptItems[line.ReceiptItemId].InventoryLotId!.Value).Distinct().ToArray();
        await locks.LockLotBalancesAsync(ids, token);
        var previousReturns = await (from item in context.StockMovementItems
                                     join m in context.StockMovements on item.StockMovementId equals m.Id
                                     where m.GoodsReceiptId == receiptId && m.Status == StockMovementStatus.Posted &&
                                         (m.ReasonCode == "SUPPLIER_RETURN" || m.ReasonCode == "SUPPLIER_RETURN_REFUND" ||
                                          m.ReasonCode == "SUPPLIER_RETURN_REPLACEMENT") && item.GoodsReceiptItemId != null
                                     group item by item.GoodsReceiptItemId!.Value into g
                                     select new { Id = g.Key, Quantity = g.Sum(item => -item.QuantityDeltaBase) })
            .ToDictionaryAsync(row => row.Id, row => row.Quantity, token);
        if (reverse && (previousReturns.Count > 0 || await (
            from item in context.StockMovementItems
            join m in context.StockMovements on item.StockMovementId equals m.Id
            where ids.Contains(item.InventoryLotId) && (m.Status == StockMovementStatus.Posted || m.Status == StockMovementStatus.Reversed)
                && m.Id != source.Id && m.PostedAt >= source.PostedAt
            select item.Id).AnyAsync(token)))
            throw new BusinessRuleException("This receipt cannot be reversed after a subsequent lot movement. Review the ledger and use a supplier return where appropriate.");
        if (lines.Any(line => line.BaseQuantity > receiptItems[line.ReceiptItemId].BaseQuantity -
            previousReturns.GetValueOrDefault(line.ReceiptItemId) - allocated.GetValueOrDefault(line.ReceiptItemId)))
            throw new BusinessRuleException("A return exceeds the remaining quantity of its receipt line.");

        var lots = await context.InventoryLots.Include(lot => lot.Balance).Where(lot => ids.Contains(lot.Id))
            .ToDictionaryAsync(lot => lot.Id, token);
        if (lots.Count != ids.Length)
            throw new BusinessRuleException("A receipt lot is no longer available.");
        var now = clock.UtcNow;
        var movement = new StockMovement(store, await DocumentNumbers.NextMovementNumberAsync(context,
            BusinessCalendar.Today(now), token), reverse ? StockMovementType.Reversal : StockMovementType.AdjustmentOut,
            now, actor, goodsReceiptId: receiptId, reversalOfMovementId: reverse ? source.Id : null,
            reasonCode: reverse ? kind : $"SUPPLIER_RETURN_{request.Resolution}", reason: reason);
        foreach (var line in lines.OrderByDescending(item => item.ReceiptItemId))
        {
            var item = receiptItems[line.ReceiptItemId];
            var lot = lots[item.InventoryLotId!.Value];
            var sourceCosts = source.Items.Where(i => !i.IsDeleted && i.GoodsReceiptItemId == item.Id).ToList();
            var change = reverse ? lot.RemoveStockAtCost(line.BaseQuantity, item.BaseUnitCost,
                    sourceCosts.Count > 0 ? sourceCosts.Sum(i => i.TotalCostSnapshot) : null)
                : lot.IssueUnreserved(line.BaseQuantity);
            movement.AddItem(lot.Id, change, goodsReceiptItemId: item.Id);
        }
        if (receipt.PurchasePlanId is { } planId && (reverse || request.Resolution == "REPLACEMENT"))
        {
            var plan = await context.PurchasePlans.Include(p => p.Lines).SingleAsync(p => p.Id == planId && p.StoreId == store, token);
            plan.UndoReceipt(lines.GroupBy(line => receiptItems[line.ReceiptItemId].StoreProductId)
                .ToDictionary(g => g.Key, g => g.Sum(line => line.BaseQuantity)));
        }
        if (reverse)
        {
            source.MarkReversed();
            receipt.MarkReversed();
        }
        movement.Post(actor, now);
        context.StockMovements.Add(movement);
        replay.Record(movement.Id, now);
        audit.Record(kind, "GOODS_RECEIPT", receiptId, store, newValues: new { movement.Id, receipt.PurchasePlanId, lines, request.Resolution, request.ExpectedOn }, reason: reason);
        await context.SaveChangesAsync(token);
        var response = await inventory.GetMovementAsync(movement.Id, token);
        await transaction.CommitAsync(token);
        return response;
    }
}
