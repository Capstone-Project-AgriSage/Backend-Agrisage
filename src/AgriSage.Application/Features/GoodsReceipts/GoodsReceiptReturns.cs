using System.Text.Json;
using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Common.Validators;
using AgriSage.Application.Features.Inventory;
using AgriSage.Domain.Features.GoodsReceipts.Enums;
using AgriSage.Domain.Features.Inventory.Enums;
using Microsoft.EntityFrameworkCore;
using FluentValidation;

namespace AgriSage.Application.Features.GoodsReceipts;

public sealed record ReceiptReturnLineView(Guid ReceiptItemId, Guid StoreProductId, string ProductName,
    string? LotNumber, string UnitCode, long ConversionToBase, long ReturnedBaseQuantity,
    long RequestedBaseQuantity, long DeliveredBaseQuantity, long RemainingBaseQuantity);
public sealed record ReceiptReplacementDelivery(Guid ReceiptId, string ReceiptNumber);
public sealed record ReceiptReturnView(Guid Id, string ReturnNumber, Guid ReceiptId, string ReceiptNumber,
    Guid SupplierId, string SupplierName, string Source, string Resolution, string Status, DateTimeOffset ReturnedAt,
    DateOnly? ExpectedOn, string? Reason, IReadOnlyList<ReceiptReturnLineView> Lines,
    IReadOnlyList<ReceiptReplacementDelivery> Deliveries);
public sealed record ReceiptReturnSummary(int Waiting, int Partial, int Completed);
public sealed record ReceiptReturnPage(PagedResult<ReceiptReturnView> Data, ReceiptReturnSummary Summary);
public sealed record ReceiptReplacementLine(Guid ReturnReceiptItemId, Guid ReceiptItemId, long BaseQuantity);
public sealed record ReceiptReplacementRequest(Guid ReceiptId, Guid OperationKey, IReadOnlyList<ReceiptReplacementLine> Lines);
public sealed record ReceiptReplacementLink(Guid ReturnId, Guid ReceiptId, IReadOnlyList<ReceiptReplacementLine> Lines);
public sealed record CreateReplacementReceiptRequest(Guid OperationKey);
public sealed record ReplacementReceiptOrigin(Guid ReturnId, Guid OriginalReceiptId, string OriginalReceiptNumber);
public sealed record ReceiptPendingQuantity(string UnitCode, decimal Quantity);
public sealed record ReceiptReturnListRequest : PaginationRequest
{
    public string? Status { get; init; }
    public string? Search { get; init; }
    public Guid? SupplierId { get; init; }
}
public sealed class ReceiptReturnListRequestValidator : AbstractValidator<ReceiptReturnListRequest>
{
    public ReceiptReturnListRequestValidator()
    {
        Include(new PaginationRequestValidator());
        RuleFor(request => request.Status).Must(status => status is "WAITING" or "PARTIAL" or "COMPLETED" or "RETURNED")
            .When(request => !string.IsNullOrWhiteSpace(request.Status));
        RuleFor(request => request.Search).MaximumLength(100);
    }
}

// Immutable return events are the source; accepted, posted receipts explicitly fulfil demand.
// Linking is allocation only: receipt confirmation remains the sole owner of STOCK_IN.
public sealed class GoodsReceiptReturns(IAgriSageDbContext context, IRowLockService locks,
    ICurrentUserService user, IDateTimeProvider clock, AuditTrail audit)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed record ReturnPayload(string? Resolution, IReadOnlyList<ReturnLine>? Lines, DateOnly? ExpectedOn);
    private sealed record ReturnLine(Guid ReceiptItemId, long Quantity = 0, long BaseQuantity = 0);
    private sealed record LinkIdentity(Guid ReturnId, ReceiptReplacementRequest Request);

    internal static async Task<ReplacementReceiptOrigin?> OriginAsync(IAgriSageDbContext db, Guid store, Guid receiptId, CancellationToken token)
    {
        var payload = await db.AuditLogs.AsNoTracking().Where(log => log.StoreId == store && log.EntityId == receiptId && log.Action == "REPLACEMENT_RECEIPT_CREATED")
            .Select(log => log.NewValues).SingleOrDefaultAsync(token);
        return payload is null ? null : JsonSerializer.Deserialize<ReplacementReceiptOrigin>(payload, Json);
    }

    internal static async Task AutoLinkAsync(IAgriSageDbContext db, Guid store,
        AgriSage.Domain.Features.GoodsReceipts.Entities.GoodsReceipt receipt, AuditTrail? audit, CancellationToken token)
    {
        var origin = await OriginAsync(db, store, receipt.Id, token);
        if (origin is null) return;
        var request = (await ReadAsync(db, store, token)).SingleOrDefault(row => row.Id == origin.ReturnId)
            ?? throw new BusinessRuleException("Không tìm thấy yêu cầu giao bù gốc.");
        if (request.SupplierId != receipt.SupplierId || request.Resolution != "REPLACEMENT")
            throw new BusinessRuleException("Phiếu giao bù phải giữ đúng nhà cung cấp và yêu cầu gốc.");
        var remaining = request.Lines.ToDictionary(line => line.ReceiptItemId, line => line.RemainingBaseQuantity);
        var allocations = new List<ReceiptReplacementLine>();
        foreach (var supplied in receipt.Items.OrderBy(item => item.Id))
        {
            var quantity = supplied.BaseQuantity;
            foreach (var demand in request.Lines.Where(line => line.StoreProductId == supplied.StoreProductId).OrderBy(line => line.ReceiptItemId))
            {
                var take = Math.Min(quantity, remaining[demand.ReceiptItemId]);
                if (take > 0) allocations.Add(new(demand.ReceiptItemId, supplied.Id, take));
                remaining[demand.ReceiptItemId] -= take;
                quantity -= take;
            }
            if (quantity > 0) throw new BusinessRuleException("Hàng đạt vượt số lượng còn cần giao bù hoặc không thuộc yêu cầu gốc.");
        }
        if (allocations.Count > 0)
        {
            if (audit is null) throw new BusinessRuleException("Không thể ghi nhận liên kết giao bù.");
            audit.Record("REPLACEMENT_RECEIPT_LINKED", "GOODS_RECEIPT", receipt.Id, store,
                newValues: new ReceiptReplacementLink(origin.ReturnId, receipt.Id, allocations));
        }
    }

    internal static async Task<List<ReceiptReplacementLink>> LinksAsync(IAgriSageDbContext db, Guid store, CancellationToken token)
    {
        var rows = await db.AuditLogs.AsNoTracking().Where(log => log.StoreId == store && log.Action == "REPLACEMENT_RECEIPT_LINKED")
            .Select(log => log.NewValues).ToListAsync(token);
        return rows.Select(value => JsonSerializer.Deserialize<ReceiptReplacementLink>(value!, Json)!).ToList();
    }

    internal static async Task<List<ReceiptReturnView>> ReadAsync(IAgriSageDbContext db, Guid store, CancellationToken token)
    {
        var events = await db.AuditLogs.AsNoTracking().Where(log => log.StoreId == store && log.EntityId != null &&
            (log.Action == "REJECTED_GOODS_RETURN" || log.Action == "SUPPLIER_RETURN"))
            .OrderByDescending(log => log.OccurredAt).ThenByDescending(log => log.Id).ToListAsync(token);
        var links = await LinksAsync(db, store, token);
        var ids = events.Select(log => log.EntityId!.Value).Concat(links.Select(link => link.ReceiptId)).Distinct().ToArray();
        var receipts = await db.GoodsReceipts.AsNoTracking().Where(receipt => receipt.StoreId == store && ids.Contains(receipt.Id))
            .Include(receipt => receipt.Supplier).Include(receipt => receipt.Items).ThenInclude(item => item.StoreProduct).ThenInclude(product => product.Product)
            .Include(receipt => receipt.Items).ThenInclude(item => item.ProductPackaging).ThenInclude(pack => pack.Unit)
            .ToDictionaryAsync(receipt => receipt.Id, token);
        var result = new List<ReceiptReturnView>();
        foreach (var entry in events)
        {
            if (!receipts.TryGetValue(entry.EntityId!.Value, out var receipt)) continue;
            var payload = JsonSerializer.Deserialize<ReturnPayload>(entry.NewValues!, Json);
            if (payload?.Lines is not { Count: > 0 }) continue;
            var allocations = links.Where(link => link.ReturnId == entry.Id).ToArray();
            var items = receipt.Items.ToDictionary(item => item.Id);
            var lines = payload.Lines.Where(line => items.ContainsKey(line.ReceiptItemId)).Select(line =>
            {
                var item = items[line.ReceiptItemId];
                var returned = entry.Action == "REJECTED_GOODS_RETURN" ? checked(line.Quantity * item.ConversionToBaseSnapshot) : line.BaseQuantity;
                var requested = payload.Resolution == "REPLACEMENT" ? returned : 0;
                var delivered = allocations.SelectMany(link => link.Lines).Where(allocation => allocation.ReturnReceiptItemId == item.Id).Sum(allocation => allocation.BaseQuantity);
                return new ReceiptReturnLineView(item.Id, item.StoreProductId, item.StoreProduct.Product.Name,
                    item.SupplierLotNumber, item.ProductPackaging.Unit.Code, item.ConversionToBaseSnapshot,
                    returned, requested, delivered, Math.Max(0, requested - delivered));
            }).ToArray();
            var status = payload.Resolution != "REPLACEMENT" ? "RETURNED" : lines.All(line => line.RemainingBaseQuantity == 0)
                ? "COMPLETED" : lines.Any(line => line.DeliveredBaseQuantity > 0) ? "PARTIAL" : "WAITING";
            result.Add(new(entry.Id, $"RTN-{entry.OccurredAt:yyyyMMdd}-{entry.Id.ToString("N")[^8..].ToUpperInvariant()}",
                receipt.Id, receipt.ReceiptNumber, receipt.SupplierId, receipt.Supplier.Name,
                entry.Action == "REJECTED_GOODS_RETURN" ? "REJECTED_GOODS" : "STOCK", payload.Resolution ?? "REFUND", status,
                entry.OccurredAt, payload.ExpectedOn, entry.Reason, lines,
                allocations.Select(link => link.ReceiptId).Distinct().Where(receipts.ContainsKey)
                    .Select(id => new ReceiptReplacementDelivery(id, receipts[id].ReceiptNumber)).ToArray()));
        }
        return result;
    }

    public async Task<ReceiptReturnPage> ListAsync(ReceiptReturnListRequest request, CancellationToken token)
    {
        var store = await ActiveStore.GetIdAsync(context, token);
        await using var snapshot = await context.BeginSnapshotReadAsync(token);
        IEnumerable<ReceiptReturnView> rows = await ReadAsync(context, store, token);
        if (request.SupplierId is { } supplier) rows = rows.Where(row => row.SupplierId == supplier);
        if (Texts.Clean(request.Search) is { } term) rows = rows.Where(row =>
            row.ReturnNumber.Contains(term, StringComparison.OrdinalIgnoreCase) || row.ReceiptNumber.Contains(term, StringComparison.OrdinalIgnoreCase)
            || row.SupplierName.Contains(term, StringComparison.OrdinalIgnoreCase));
        var scoped = rows.ToArray();
        var summary = new ReceiptReturnSummary(scoped.Count(row => row.Status == "WAITING"),
            scoped.Count(row => row.Status == "PARTIAL"), scoped.Count(row => row.Status == "COMPLETED"));
        if (Texts.Clean(request.Status) is { } status) rows = rows.Where(row => row.Status == status);
        var filtered = rows.ToArray();
        await snapshot.CommitAsync(token);
        return new(new(filtered.Skip(request.Skip).Take(request.PageSize).ToArray(), request.Page, request.PageSize, filtered.LongLength), summary);
    }

    public async Task<ReceiptReturnView> LinkAsync(Guid returnId, ReceiptReplacementRequest request, CancellationToken token)
    {
        var actor = InventoryActors.Require(user, manage: true);
        if (request.Lines is not { Count: > 0 and <= 500 } || request.Lines.Any(line => line.BaseQuantity <= 0) ||
            request.Lines.Select(line => (line.ReturnReceiptItemId, line.ReceiptItemId)).Distinct().Count() != request.Lines.Count)
            throw new BusinessRuleException("Chọn các lô giao bù một lần với số lượng nguyên dương.");
        var store = await ActiveStore.GetIdAsync(context, token);
        await using var transaction = await context.BeginTransactionAsync(token);
        await locks.LockStoreAsync(store, token);
        var replay = new InventoryWriteReplay<LinkIdentity>(context, store, actor, "REPLACEMENT_RECEIPT_LINKED", request.OperationKey, new(returnId, request));
        var all = await ReadAsync(context, store, token);
        var original = all.SingleOrDefault(row => row.Id == returnId) ?? throw new NotFoundException("Supplier return", returnId);
        if (await replay.FindAsync(token) is not null) { await transaction.CommitAsync(token); return original; }
        await locks.LockGoodsReceiptAsync(original.ReceiptId, token);
        if (original.ReceiptId == request.ReceiptId || original.Resolution != "REPLACEMENT")
            throw new BusinessRuleException("Chọn phiếu nhập mới để giao bù cho yêu cầu còn thiếu.");
        await locks.LockGoodsReceiptAsync(request.ReceiptId, token);
        var source = await context.GoodsReceipts.AsNoTracking().Include(receipt => receipt.Items)
            .SingleOrDefaultAsync(receipt => receipt.Id == request.ReceiptId && receipt.StoreId == store, token)
            ?? throw new NotFoundException("Goods receipt", request.ReceiptId);
        if (source.Status != GoodsReceiptStatus.Confirmed || source.SupplierId != original.SupplierId || source.ConfirmedAt < original.ReturnedAt || source.ConfirmedAt == null)
            throw new BusinessRuleException("Phiếu giao bù phải đã nhập kho, cùng nhà cung cấp và xác nhận sau lần trả hàng.");
        var links = await LinksAsync(context, store, token);
        var used = links.SelectMany(link => link.Lines).GroupBy(line => line.ReceiptItemId).ToDictionary(group => group.Key, group => group.Sum(line => line.BaseQuantity));
        var returned = await (from movement in context.StockMovements.AsNoTracking()
                              join item in context.StockMovementItems on movement.Id equals item.StockMovementId
                              where movement.GoodsReceiptId == source.Id && movement.Status == StockMovementStatus.Posted &&
                                  (movement.ReasonCode == "SUPPLIER_RETURN" || movement.ReasonCode == "SUPPLIER_RETURN_REFUND" || movement.ReasonCode == "SUPPLIER_RETURN_REPLACEMENT") && item.GoodsReceiptItemId != null
                              group item by item.GoodsReceiptItemId!.Value into grouped
                              select new { Id = grouped.Key, Quantity = grouped.Sum(item => -item.QuantityDeltaBase) }).ToDictionaryAsync(row => row.Id, row => row.Quantity, token);
        var sourceItems = source.Items.ToDictionary(item => item.Id);
        var demand = original.Lines.ToDictionary(line => line.ReceiptItemId);
        foreach (var line in request.Lines)
            if (!demand.TryGetValue(line.ReturnReceiptItemId, out var required) || !sourceItems.TryGetValue(line.ReceiptItemId, out var supplied) ||
                required.StoreProductId != supplied.StoreProductId || supplied.InventoryLotId == null)
                throw new BusinessRuleException("Lô giao bù phải là hàng đạt đúng sản phẩm trên phiếu nhập mới.");
        if (request.Lines.GroupBy(line => line.ReturnReceiptItemId).Any(group => group.Sum(line => (decimal)line.BaseQuantity) > demand[group.Key].RemainingBaseQuantity) ||
            request.Lines.GroupBy(line => line.ReceiptItemId).Any(group => group.Sum(line => (decimal)line.BaseQuantity) > sourceItems[group.Key].BaseQuantity - used.GetValueOrDefault(group.Key) - returned.GetValueOrDefault(group.Key)))
            throw new BusinessRuleException("Số lượng vượt yêu cầu còn thiếu hoặc hàng đạt chưa liên kết của phiếu nhập.");
        var link = new ReceiptReplacementLink(returnId, source.Id, request.Lines);
        audit.Record("REPLACEMENT_RECEIPT_LINKED", "GOODS_RECEIPT", source.Id, store, newValues: link);
        replay.Record(source.Id, clock.UtcNow);
        await context.SaveChangesAsync(token);
        var response = (await ReadAsync(context, store, token)).Single(row => row.Id == returnId);
        await transaction.CommitAsync(token);
        return response;
    }
}
