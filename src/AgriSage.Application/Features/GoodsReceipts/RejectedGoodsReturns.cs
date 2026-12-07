using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Inventory;
using AgriSage.Domain.Features.GoodsReceipts.Enums;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;

namespace AgriSage.Application.Features.GoodsReceipts;

public sealed record RejectedGoodsReturnLine(Guid ReceiptItemId, long Quantity);
public sealed record RejectedGoodsReturnRequest(string Reason, Guid OperationKey, string Resolution,
    IReadOnlyList<RejectedGoodsReturnLine> Lines,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateOnly? ExpectedOn = null);

public sealed class RejectedGoodsReturns(IAgriSageDbContext context, IRowLockService locks,
    ICurrentUserService user, IDateTimeProvider clock, IGoodsReceiptService receipts, AuditTrail audit)
{
    private sealed record Identity(Guid ReceiptId, RejectedGoodsReturnRequest Request);

    public async Task<GoodsReceiptResponse> PostAsync(Guid receiptId, RejectedGoodsReturnRequest request, CancellationToken token)
    {
        var reason = Texts.Clean(request.Reason);
        if (reason is null || reason.Length > 1000)
            throw new BusinessRuleException("Nhập lý do xử lý hàng lỗi, tối đa 1.000 ký tự.");
        if (request.Resolution is not ("RETURN" or "REPLACEMENT"))
            throw new BusinessRuleException("Chọn Trả NCC hoặc Yêu cầu giao bù.");
        if (request.ExpectedOn.HasValue && (request.Resolution != "REPLACEMENT" || request.ExpectedOn.Value < BusinessCalendar.Today(clock.UtcNow)))
            throw new BusinessRuleException("Ngày dự kiến chỉ áp dụng cho giao bù và không được trước hôm nay.");
        if (request.Lines is not { Count: > 0 and <= 500 } || request.Lines.Any(line => line.Quantity <= 0) ||
            request.Lines.Select(line => line.ReceiptItemId).Distinct().Count() != request.Lines.Count)
            throw new BusinessRuleException("Chọn từng lô một lần với số lượng xử lý nguyên dương.");
        var actor = InventoryActors.Require(user, manage: true);
        var store = await ActiveStore.GetIdAsync(context, token);
        await using var transaction = await context.BeginTransactionAsync(token);
        await locks.LockStoreAsync(store, token);
        await locks.LockGoodsReceiptAsync(receiptId, token);
        var replay = new InventoryWriteReplay<Identity>(context, store, actor, "REJECTED_GOODS_RETURN",
            request.OperationKey, new(receiptId, request));
        if (await replay.FindAsync(token) is not null)
        {
            var previous = await receipts.GetAsync(receiptId, token);
            await transaction.CommitAsync(token);
            return previous;
        }
        var receipt = await context.GoodsReceipts.Include(doc => doc.Items)
            .SingleOrDefaultAsync(doc => doc.Id == receiptId && doc.StoreId == store, token)
            ?? throw new NotFoundException("Goods receipt", receiptId);
        if (receipt.Status != GoodsReceiptStatus.Confirmed)
            throw new BusinessRuleException("Chỉ xử lý hàng lỗi trên phiếu đã xác nhận.");
        var items = receipt.Items.ToDictionary(item => item.Id);
        if (request.Lines.Any(line => !items.TryGetValue(line.ReceiptItemId, out var item) || line.Quantity > item.PendingRejectedQuantity))
            throw new BusinessRuleException("Số lượng xử lý vượt số hàng lỗi còn chờ xử lý của lô.");
        foreach (var line in request.Lines)
            receipt.ReturnRejected(line.ReceiptItemId, line.Quantity, request.Resolution == "REPLACEMENT");
        var now = clock.UtcNow;
        replay.Record(receiptId, now);
        audit.Record("REJECTED_GOODS_RETURN", "GOODS_RECEIPT", receiptId, store,
            newValues: new { request.Resolution, request.Lines, request.ExpectedOn }, reason: reason);
        await context.SaveChangesAsync(token);
        var response = await receipts.GetAsync(receiptId, token);
        await transaction.CommitAsync(token);
        return response;
    }
}
