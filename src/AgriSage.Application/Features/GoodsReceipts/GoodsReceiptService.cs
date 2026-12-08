using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.GoodsReceipts.Import;
using AgriSage.Application.Features.Inventory;
using AgriSage.Domain.Features.GoodsReceipts.Entities;
using AgriSage.Domain.Features.GoodsReceipts.Enums;
using AgriSage.Domain.Features.Inventory.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.GoodsReceipts;

// Receipt preparation and review. Inventory posting is owned by GoodsReceiptConfirmer.
public sealed class GoodsReceiptService(
    IAgriSageDbContext context,
    IRowLockService locks,
    ICurrentUserService currentUser,
    IDateTimeProvider clock,
    IDatabaseErrorClassifier databaseErrors,
    GoodsReceiptConfirmer confirmer,
    AuditTrail? audit = null) : IGoodsReceiptService
{
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);
    private sealed record ReplacementCreateIdentity(Guid ReturnId);

    public async Task<GoodsReceiptResponse> CreateReplacementAsync(Guid returnId, CreateReplacementReceiptRequest request, CancellationToken token)
    {
        var actor = ActorId();
        var store = await ActiveStore.GetIdAsync(context, token);
        await using var transaction = await context.BeginTransactionAsync(token);
        await locks.LockStoreAsync(store, token);
        var replay = new InventoryWriteReplay<ReplacementCreateIdentity>(context, store, actor, "REPLACEMENT_RECEIPT_CREATED", request.OperationKey, new(returnId));
        if (await replay.FindAsync(token) is { } previous)
        {
            var response = await GetAsync(previous.ResultId, token);
            await transaction.CommitAsync(token);
            return response;
        }
        var original = (await GoodsReceiptReturns.ReadAsync(context, store, token)).SingleOrDefault(row => row.Id == returnId)
            ?? throw new NotFoundException("Supplier return", returnId);
        if (original.Resolution != "REPLACEMENT" || original.Lines.All(line => line.RemainingBaseQuantity == 0))
            throw new BusinessRuleException("Yêu cầu không còn số lượng cần giao bù.");
        var drafts = await context.AuditLogs.AsNoTracking().Where(log => log.StoreId == store && log.Action == "REPLACEMENT_RECEIPT_CREATED")
            .Select(log => new {log.EntityId, log.NewValues}).ToListAsync(token);
        var linkedIds = drafts.Where(log => System.Text.Json.JsonSerializer.Deserialize<ReplacementReceiptOrigin>(log.NewValues!,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!.ReturnId == returnId).Select(log => log.EntityId).ToArray();
        var existing = await context.GoodsReceipts.AsNoTracking().Where(receipt => receipt.StoreId == store && linkedIds.Contains(receipt.Id) &&
            (receipt.Status == GoodsReceiptStatus.Draft || receipt.Status == GoodsReceiptStatus.Rejected || receipt.Status == GoodsReceiptStatus.PendingApproval))
            .Select(receipt => (Guid?)receipt.Id).FirstOrDefaultAsync(token);
        Guid id;
        if (existing is { } draftId) id = draftId;
        else
        {
            var originalPlanId = await context.GoodsReceipts.AsNoTracking().Where(receipt => receipt.Id == original.ReceiptId && receipt.StoreId == store)
                .Select(receipt => receipt.PurchasePlanId).SingleAsync(token);
            var receivingPlanId = originalPlanId is { } planId &&
                await context.PurchasePlans.AsNoTracking().AnyAsync(plan => plan.Id == planId && plan.StoreId == store &&
                    (plan.Status == "ORDERED" || plan.Status == "PARTIALLY_RECEIVED"), token) ? originalPlanId : null;
            var created = await CreateAsync(new CreateGoodsReceiptRequest(original.SupplierId,
                Note: $"Giao bù cho {original.ReturnNumber} · Phiếu nhập gốc {original.ReceiptNumber}", PurchasePlanId: receivingPlanId), GoodsReceiptSourceType.Manual, null, token);
            id = created.Id;
            if (audit is null) throw new BusinessRuleException("Không thể lưu nguồn phiếu giao bù.");
            audit.Record("REPLACEMENT_RECEIPT_CREATED", "GOODS_RECEIPT", id, store,
                newValues: new ReplacementReceiptOrigin(returnId, original.ReceiptId, original.ReceiptNumber));
        }
        replay.Record(id, clock.UtcNow);
        await context.SaveChangesAsync(token);
        var result = await GetAsync(id, token);
        await transaction.CommitAsync(token);
        return result;
    }

    public async Task<GoodsReceiptResponse> CreateAsync(CreateGoodsReceiptRequest request, CancellationToken cancellationToken)
    {
        var actorId = ActorId();
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        await using var transaction = await context.BeginTransactionAsync(cancellationToken);
        await locks.LockStoreAsync(storeId, cancellationToken);
        InventoryWriteReplay<CreateGoodsReceiptRequest>? replay = request.OperationKey is { } key
            ? new(context, storeId, actorId, "GOODS_RECEIPT", key, request) : null;
        if (replay is not null && await replay.FindAsync(cancellationToken) is { } previous)
            return await GetAsync(previous.ResultId, cancellationToken);
        var receiptId = AgriSage.Domain.Common.TimeOrderedId.New();
        replay?.Record(receiptId, clock.UtcNow);
        var response = await CreateAsync(request, GoodsReceiptSourceType.Manual, null, cancellationToken, receiptId);
        await transaction.CommitAsync(cancellationToken);
        return response;
    }

    // Also used by the Excel import (EXCEL_TEMPLATE + the uploaded file name). Store products and packagings of the
    // lines are loaded in two queries, so a 500-line file does not cost 1,000 round trips.
    internal async Task<GoodsReceiptResponse> CreateAsync(
        CreateGoodsReceiptRequest request,
        GoodsReceiptSourceType sourceType,
        string? sourceFileName,
        CancellationToken cancellationToken,
        Guid? receiptId = null)
    {
        var actorId = ActorId();
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        await EnsureSupplierUsableAsync(storeId, request.SupplierId, cancellationToken);

        var now = clock.UtcNow;
        var receivedAt = request.ReceivedAt ?? now;
        EnsureNotFuture(receivedAt, now);
        await EnsureInvoiceAvailableAsync(storeId, request.SupplierId, request.SupplierInvoiceNumber,
            request.SupplierDeliveryReference, null, cancellationToken, allowSharedInvoice: sourceType == GoodsReceiptSourceType.ExcelTemplate);
        if (request.PurchasePlanId is { } purchasePlanId)
            await PurchasePlanService.ForReceivingAsync(context, storeId, request.SupplierId, purchasePlanId, cancellationToken);
        var today = BusinessCalendar.Today(now);

        var number = await DocumentNumbers.NextReceiptNumberAsync(context, storeId, today, cancellationToken);
        var receipt = new GoodsReceipt(
            storeId, request.SupplierId, number, receivedAt, actorId, sourceType,
            sourceFileName: sourceFileName,
            supplierInvoiceNumber: Texts.Clean(request.SupplierInvoiceNumber),
            supplierInvoiceDate: request.SupplierInvoiceDate,
            note: Texts.Clean(request.Note),
            receiptId: receiptId,
            supplierDeliveryReference: Texts.Clean(request.SupplierDeliveryReference),
            purchasePlanId: request.PurchasePlanId);

        var items = request.Items ?? [];
        var storeProductIds = items.Select(i => i.StoreProductId).Distinct().ToList();
        var packagingIds = items.Select(i => i.ProductPackagingId).Distinct().ToList();
        var storeProducts = await context.StoreProducts.Include(sp => sp.Product)
            .Where(sp => sp.StoreId == storeId && storeProductIds.Contains(sp.Id))
            .ToDictionaryAsync(sp => sp.Id, cancellationToken);
        var packagings = await context.ProductPackagings
            .Where(p => packagingIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        foreach (var item in items)
        {
            var storeProduct = storeProducts.GetValueOrDefault(item.StoreProductId)
                ?? throw new NotFoundException("Store product", item.StoreProductId);
            var packaging = packagings.GetValueOrDefault(item.ProductPackagingId)
                ?? throw new NotFoundException("Product packaging", item.ProductPackagingId);
            AddCheckedItem(receipt, storeProduct, packaging, item, today);
        }

        context.GoodsReceipts.Add(receipt);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (databaseErrors.IsUniqueViolation(exception))
        {
            throw new ConflictException("The receipt number was taken by another request; please try again.");
        }

        return await GetAsync(receipt.Id, cancellationToken);
    }

    public async Task<GoodsReceiptResponse> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var snapshot = await context.BeginSnapshotReadAsync(cancellationToken);
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        var receipt = await context.GoodsReceipts.AsNoTracking()
            .Include(r => r.Supplier)
            .Include(r => r.Items).ThenInclude(i => i.StoreProduct).ThenInclude(sp => sp.Product)
            .Include(r => r.Items).ThenInclude(i => i.ProductPackaging).ThenInclude(p => p.Unit)
            .FirstOrDefaultAsync(r => r.Id == id && r.StoreId == storeId, cancellationToken)
            ?? throw new NotFoundException("Goods receipt", id);

        var movementId = await context.StockMovements.AsNoTracking()
            .Where(m => m.GoodsReceiptId == id && m.MovementType == StockMovementType.StockIn)
            .Select(m => (Guid?)m.Id).FirstOrDefaultAsync(cancellationToken);
        var correctionMovements = context.StockMovements.AsNoTracking().Where(m => m.GoodsReceiptId == id &&
            m.Status == StockMovementStatus.Posted && (m.ReasonCode == "SUPPLIER_RETURN" || m.ReasonCode == "SUPPLIER_RETURN_REFUND" ||
                m.ReasonCode == "SUPPLIER_RETURN_REPLACEMENT" || m.ReasonCode == "RECEIPT_REVERSAL"));
        var corrections = await correctionMovements.OrderByDescending(m => m.PostedAt)
            .Select(m => new ReceiptCorrectionView(m.Id, m.MovementNumber, m.ReasonCode!, m.PostedAt)).ToListAsync(cancellationToken);
        var returned = await (from m in correctionMovements
                              where m.ReasonCode == "SUPPLIER_RETURN" || m.ReasonCode == "SUPPLIER_RETURN_REFUND" || m.ReasonCode == "SUPPLIER_RETURN_REPLACEMENT"
                              join item in context.StockMovementItems on m.Id equals item.StockMovementId
                              where item.GoodsReceiptItemId != null
                              group item by item.GoodsReceiptItemId!.Value into g
                              select new { Id = g.Key, Quantity = g.Sum(i => -i.QuantityDeltaBase) })
            .ToDictionaryAsync(r => r.Id, r => r.Quantity, cancellationToken);

        var itemProducts = receipt.Items.Select(i => i.StoreProductId).Distinct().ToArray();
        var baseUnits = await context.StoreProducts.AsNoTracking().Where(p => itemProducts.Contains(p.Id))
            .Select(p => new { p.Id, Unit = p.Product.Packagings.Where(u => u.IsBaseUnit).Select(u => u.Unit.Code).FirstOrDefault() ?? "" })
            .ToDictionaryAsync(p => p.Id, p => p.Unit, cancellationToken);
        var packagingMetadata = await InventoryQuantityReadModel.LoadAsync(context, itemProducts, BusinessCalendar.Today(clock.UtcNow), cancellationToken);
        var allocated = (await GoodsReceiptReturns.LinksAsync(context, storeId, cancellationToken)).SelectMany(link => link.Lines)
            .GroupBy(line => line.ReceiptItemId).ToDictionary(group => group.Key, group => group.Sum(line => line.BaseQuantity));
        var items = receipt.Items.OrderBy(i => i.Id).Select(i => new GoodsReceiptItemResponse(
            i.Id, i.StoreProductId, i.StoreProduct.Product.Sku, i.StoreProduct.Product.Name, i.ProductPackagingId,
            i.ProductPackaging.Unit.Name,
            i.ConversionToBaseSnapshot == i.ProductPackaging.ConversionToBase ? i.ProductPackaging.PackagingName : i.ProductPackaging.Unit.Name + " (quy cách chứng từ)",
            i.ReceivedQuantity, i.ConversionToBaseSnapshot,
            i.BaseQuantity, i.PurchaseUnitCost, i.BaseUnitCost, i.LineTotalAmount, i.SupplierLotNumber, i.ManufacturingDate,
            i.ExpiryDate, i.InventoryLotId, i.Note, returned.GetValueOrDefault(i.Id), baseUnits.GetValueOrDefault(i.StoreProductId) ?? "",
            i.ProductPackaging.Unit.Code, InventoryPackagingSnapshots.ForTransaction(
                packagingMetadata.GetValueOrDefault(i.StoreProductId)?.DisplayPackaging, i.ProductPackaging.Unit.Code, i.ConversionToBaseSnapshot),
            i.RejectedQuantity, i.AcceptedQuantity, i.QualityNote,
            i.ReturnedRejectedQuantity, i.ReplacementRequestedQuantity, i.PendingRejectedQuantity, allocated.GetValueOrDefault(i.Id))).ToList();

        List<PlannedReceiptItem> plannedItems = [];
        if (receipt.PurchasePlanId is { } planId && receipt.Status is (GoodsReceiptStatus.Draft or GoodsReceiptStatus.Rejected))
        {
            var recordedProducts = items.Select(item => item.StoreProductId).ToArray();
            plannedItems = await (from line in context.PurchasePlanLines.AsNoTracking()
                                  join plan in context.PurchasePlans.AsNoTracking() on line.PurchasePlanId equals plan.Id
                                  join product in context.StoreProducts.AsNoTracking() on line.StoreProductId equals product.Id
                                  join packaging in context.ProductPackagings.AsNoTracking() on line.ProductPackagingId equals packaging.Id
                                  where plan.Id == planId && plan.StoreId == storeId
                                      && (plan.Status == "ORDERED" || plan.Status == "PARTIALLY_RECEIVED")
                                      && line.ReceivedBaseQuantity < line.OrderedBaseQuantity
                                      && !recordedProducts.Contains(line.StoreProductId)
                                  orderby product.Product.Name, line.Id
                                  select new PlannedReceiptItem(product.Id, product.ProductId, packaging.Id, product.Product.Name,
                                      product.StoreSku ?? product.Product.Sku, packaging.PackagingName ?? packaging.Unit.Name,
                                      product.Product.Packagings.Where(unit => unit.IsBaseUnit).Select(unit => unit.Unit.Code).FirstOrDefault() ?? "",
                                      line.OrderedBaseQuantity - line.ReceivedBaseQuantity,
                                      (line.OrderedBaseQuantity - line.ReceivedBaseQuantity) / line.ConversionToBase,
                                      line.EstimatedUnitCost)).ToListAsync(cancellationToken);
        }

        var replacementOrigin = await GoodsReceiptReturns.OriginAsync(context, storeId, receipt.Id, cancellationToken);
        if (replacementOrigin is not null && receipt.Status is (GoodsReceiptStatus.Draft or GoodsReceiptStatus.Rejected))
        {
            var demand = (await GoodsReceiptReturns.ReadAsync(context, storeId, cancellationToken)).Single(row => row.Id == replacementOrigin.ReturnId);
            var demandIds = demand.Lines.Where(line => line.RemainingBaseQuantity > 0).Select(line => line.ReceiptItemId).ToArray();
            var originals = await context.GoodsReceiptItems.AsNoTracking().Where(item => demandIds.Contains(item.Id))
                .Include(item => item.StoreProduct).ThenInclude(product => product.Product)
                .Include(item => item.ProductPackaging).ThenInclude(pack => pack.Unit).ToListAsync(cancellationToken);
            plannedItems = originals.GroupBy(item => new {item.StoreProductId, item.ProductPackagingId}).Where(group => !items.Any(item => item.StoreProductId == group.Key.StoreProductId))
                .Select(group => {
                    var first = group.First();
                    var quantity = demand.Lines.Where(line => group.Any(item => item.Id == line.ReceiptItemId)).Sum(line => line.RemainingBaseQuantity);
                    return new PlannedReceiptItem(first.StoreProductId, first.StoreProduct.ProductId, first.ProductPackagingId,
                        first.StoreProduct.Product.Name, first.StoreProduct.Product.Sku, first.ProductPackaging.PackagingName ?? first.ProductPackaging.Unit.Name,
                        "", quantity, quantity / first.ConversionToBaseSnapshot, first.PurchaseUnitCost);
                }).ToList();
        }
        var approvalHistory = await ApprovalEvent.ReadAsync(context, receipt.StoreId, receipt.Id, "GOODS_RECEIPT",
            cancellationToken, "GOODS_RECEIPT_SUBMITTED", "GOODS_RECEIPT_REJECTED",
            "GOODS_RECEIPT_CONFIRMED");
        await snapshot.CommitAsync(cancellationToken);
        return new GoodsReceiptResponse(
            receipt.Id, receipt.ReceiptNumber, receipt.SupplierId, receipt.Supplier.Name, receipt.SupplierInvoiceNumber,
            receipt.SupplierInvoiceDate, receipt.ReceivedAt, receipt.ReceivedBy, EnumText.Format(receipt.SourceType),
            EnumText.Format(receipt.Status), receipt.SubtotalAmount, receipt.TotalAmount, receipt.Note, receipt.ConfirmedAt,
            receipt.ConfirmedBy, receipt.CancelledAt, receipt.CancelledBy, receipt.CancelReason, movementId, items,
            receipt.SupplierDeliveryReference, receipt.PurchasePlanId, corrections, receipt.RejectionReason, approvalHistory, receipt.CreatedBy, plannedItems,
            replacementOrigin?.ReturnId, replacementOrigin?.OriginalReceiptId, replacementOrigin?.OriginalReceiptNumber);
    }

    public async Task<PagedResult<GoodsReceiptListItem>> ListAsync(GoodsReceiptListRequest request, CancellationToken cancellationToken)
    {
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        var query = context.GoodsReceipts.AsNoTracking().Where(r => r.StoreId == storeId);

        if (EnumText.TryParse<GoodsReceiptStatus>(request.Status, out var status))
        {
            query = query.Where(r => r.Status == status);
        }

        if (request.SupplierId is not null)
        {
            query = query.Where(r => r.SupplierId == request.SupplierId);
        }

        if (request.FromDate is { } from)
        {
            var start = BusinessCalendar.StartOfDay(from);
            query = query.Where(r => r.ReceivedAt >= start);
        }

        if (request.ToDate is { } to)
        {
            var end = BusinessCalendar.StartOfDay(to.AddDays(1));
            query = query.Where(r => r.ReceivedAt < end);
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim().ToLower();
            query = query.Where(r => r.ReceiptNumber.ToLower().Contains(term)
                || (r.SupplierInvoiceNumber != null && r.SupplierInvoiceNumber.ToLower().Contains(term)));
        }

        var total = await query.LongCountAsync(cancellationToken);
        var rows = await query.OrderByDescending(r => r.ReceivedAt).ThenByDescending(r => r.Id)
            .Skip(request.Skip).Take(request.PageSize)
            .Select(r => new
            {
                r.Id, r.ReceiptNumber, r.SupplierId, SupplierName = r.Supplier.Name, r.SupplierInvoiceNumber,
                r.ReceivedAt, r.Status, r.TotalAmount, ItemCount = r.Items.Count
            })
            .ToListAsync(cancellationToken);

        var rowIds = rows.Select(row => row.Id).ToArray();
        var pending = await context.GoodsReceiptItems.AsNoTracking().Where(item => rowIds.Contains(item.GoodsReceiptId) && item.RejectedQuantity > item.ReturnedRejectedQuantity)
            .Select(item => new { item.GoodsReceiptId, item.ProductPackaging.Unit.Code, Quantity = item.RejectedQuantity - item.ReturnedRejectedQuantity })
            .ToListAsync(cancellationToken);
        var returns = await GoodsReceiptReturns.ReadAsync(context, storeId, cancellationToken);
        var items = rows.Select(r =>
        {
            var replacements = returns.Where(row => row.ReceiptId == r.Id && row.Resolution == "REPLACEMENT").SelectMany(row => row.Lines).ToArray();
            var remaining = replacements.GroupBy(line => line.UnitCode).Select(group => new ReceiptPendingQuantity(group.Key,
                group.Sum(line => (decimal)line.RemainingBaseQuantity / line.ConversionToBase))).Where(line => line.Quantity > 0).ToArray();
            var replacementStatus = replacements.Length == 0 ? null : remaining.Length == 0 ? "COMPLETED" :
                replacements.Any(line => line.DeliveredBaseQuantity > 0) ? "PARTIAL" : "WAITING";
            return new GoodsReceiptListItem(
            r.Id, r.ReceiptNumber, r.SupplierId, r.SupplierName, r.SupplierInvoiceNumber, r.ReceivedAt,
            EnumText.Format(r.Status), r.TotalAmount, r.ItemCount,
            pending.Where(line => line.GoodsReceiptId == r.Id).GroupBy(line => line.Code)
                .Select(group => new ReceiptPendingQuantity(group.Key, group.Sum(line => line.Quantity))).ToArray(), replacementStatus, remaining);
        }).ToList();

        return new PagedResult<GoodsReceiptListItem>(items, request.Page, request.PageSize, total);
    }

    public Task<GoodsReceiptResponse> UpdateHeaderAsync(Guid id, UpdateGoodsReceiptRequest request, CancellationToken cancellationToken) =>
        MutateAndGetAsync(id, async receipt =>
        {
            var actorId = ActorId();
            await EnsureSupplierUsableAsync(receipt.StoreId, request.SupplierId, cancellationToken);
            if (receipt.PurchasePlanId.HasValue && receipt.SupplierId != request.SupplierId)
                throw new BusinessRuleException("The supplier of a purchase plan receipt cannot be changed.");
            EnsureNotFuture(request.ReceivedAt, clock.UtcNow);
            await EnsureInvoiceAvailableAsync(receipt.StoreId, request.SupplierId, request.SupplierInvoiceNumber,
                request.SupplierDeliveryReference, receipt.Id, cancellationToken, allowSharedInvoice: receipt.SourceType == GoodsReceiptSourceType.ExcelTemplate);
            receipt.UpdateHeader(
                request.SupplierId, Texts.Clean(request.SupplierInvoiceNumber), request.SupplierInvoiceDate,
                request.ReceivedAt, actorId, Texts.Clean(request.Note), Texts.Clean(request.SupplierDeliveryReference));
        }, cancellationToken, lockStore: true);

    public Task<GoodsReceiptResponse> AddItemAsync(Guid id, GoodsReceiptItemRequest request, CancellationToken cancellationToken) =>
        MutateAndGetAsync(id, receipt => AddItemAsync(receipt, receipt.StoreId, request,
            BusinessCalendar.Today(clock.UtcNow), cancellationToken), cancellationToken);

    public Task<GoodsReceiptResponse> UpdateItemAsync(
        Guid id, Guid itemId, UpdateGoodsReceiptItemRequest request, CancellationToken cancellationToken) =>
        MutateAndGetAsync(id, receipt =>
        {
            var item = receipt.Items.FirstOrDefault(i => i.Id == itemId)
                ?? throw new NotFoundException("Goods receipt item", itemId);

            var line = new GoodsReceiptItemRequest(item.StoreProductId, item.ProductPackagingId, request.ReceivedQuantity,
                request.PurchaseUnitCost, request.SupplierLotNumber, request.ManufacturingDate, request.ExpiryDate, request.Note,
                request.RejectedQuantity, request.QualityNote);
            Check(receipt, item.StoreProduct, item.ProductPackaging, line, BusinessCalendar.Today(clock.UtcNow), itemId);
            receipt.UpdateItem(
                itemId, request.ReceivedQuantity, request.PurchaseUnitCost, Texts.Clean(request.SupplierLotNumber),
                request.ManufacturingDate, request.ExpiryDate, Texts.Clean(request.Note), request.RejectedQuantity, Texts.Clean(request.QualityNote));
            return Task.CompletedTask;
        }, cancellationToken);

    public Task<GoodsReceiptResponse> RemoveItemAsync(Guid id, Guid itemId, CancellationToken cancellationToken) =>
        MutateAndGetAsync(id, receipt =>
        {
            if (receipt.Items.All(i => i.Id != itemId))
            {
                throw new NotFoundException("Goods receipt item", itemId);
            }

            receipt.RemoveItem(itemId, currentUser.UserId, clock.UtcNow);
            return Task.CompletedTask;
        }, cancellationToken);

    public Task<GoodsReceiptResponse> CancelAsync(Guid id, CancelGoodsReceiptRequest request, CancellationToken cancellationToken) =>
        MutateAndGetAsync(id, receipt =>
        {
            receipt.Cancel(ActorId(), clock.UtcNow, Texts.Clean(request.Reason));
            return Task.CompletedTask;
        }, cancellationToken);

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken) => MutateAsync(id, receipt =>
    {
        context.GoodsReceipts.Remove(receipt);
        return Task.CompletedTask;
    }, cancellationToken);

    public async Task<GoodsReceiptResponse> ConfirmAsync(Guid id, CancellationToken cancellationToken)
    {
        await confirmer.ConfirmAsync(id, cancellationToken);

        return await GetAsync(id, cancellationToken);
    }

    public async Task<GoodsReceiptResponse> SubmitAsync(Guid id, CancellationToken cancellationToken)
    {
        await confirmer.ConfirmAsync(id, cancellationToken, submit: true);
        return await GetAsync(id, cancellationToken);
    }

    public Task<GoodsReceiptResponse> RejectAsync(Guid id, RejectGoodsReceiptRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.Role != "STORE_OWNER")
            throw new ForbiddenException("Only the store owner may reject a goods receipt.");

        return MutateAndGetAsync(id, receipt =>
        {
            var reason = request.Reason.Trim();
            if (receipt.Status == GoodsReceiptStatus.Rejected && receipt.RejectionReason == reason)
                return Task.CompletedTask;
            receipt.Reject(reason);
            audit?.Record("GOODS_RECEIPT_REJECTED", "GOODS_RECEIPT", id, receipt.StoreId,
                new { status = "PENDING_APPROVAL" }, new { status = "REJECTED" }, receipt.RejectionReason);
            return Task.CompletedTask;
        }, cancellationToken);
    }

    private async Task<GoodsReceiptResponse> MutateAndGetAsync(Guid id, Func<GoodsReceipt, Task> change, CancellationToken cancellationToken, bool lockStore = false)
    {
        await MutateAsync(id, change, cancellationToken, lockStore);
        return await GetAsync(id, cancellationToken);
    }

    private async Task MutateAsync(Guid id, Func<GoodsReceipt, Task> change, CancellationToken cancellationToken, bool lockStore = false)
    {
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        await using var transaction = await context.BeginTransactionAsync(cancellationToken);
        if (lockStore)
            await locks.LockStoreAsync(storeId, cancellationToken);
        // Draft writes and confirmation must serialize before reading the receipt status or its lines.
        await locks.LockGoodsReceiptAsync(id, cancellationToken);
        var receipt = await context.GoodsReceipts
            .Include(r => r.Items).ThenInclude(i => i.StoreProduct).ThenInclude(sp => sp.Product)
            .Include(r => r.Items).ThenInclude(i => i.ProductPackaging)
            .FirstOrDefaultAsync(r => r.Id == id && r.StoreId == storeId, cancellationToken)
            ?? throw new NotFoundException("Goods receipt", id);
        await change(receipt);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task AddItemAsync(
        GoodsReceipt receipt, Guid storeId, GoodsReceiptItemRequest request, DateOnly today, CancellationToken cancellationToken)
    {
        var storeProduct = await context.StoreProducts.Include(sp => sp.Product)
            .FirstOrDefaultAsync(sp => sp.Id == request.StoreProductId && sp.StoreId == storeId, cancellationToken)
            ?? throw new NotFoundException("Store product", request.StoreProductId);
        var packaging = await context.ProductPackagings
            .FirstOrDefaultAsync(p => p.Id == request.ProductPackagingId, cancellationToken)
            ?? throw new NotFoundException("Product packaging", request.ProductPackagingId);

        AddCheckedItem(receipt, storeProduct, packaging, request, today);
    }

    private static void AddCheckedItem(
        GoodsReceipt receipt,
        AgriSage.Domain.Features.Products.Entities.StoreProduct storeProduct,
        AgriSage.Domain.Features.Products.Entities.ProductPackaging packaging,
        GoodsReceiptItemRequest request,
        DateOnly today)
    {
        Check(receipt, storeProduct, packaging, request, today);
        receipt.AddItem(
            storeProduct, packaging, request.ReceivedQuantity, request.PurchaseUnitCost, Texts.Clean(request.SupplierLotNumber),
            request.ManufacturingDate, request.ExpiryDate, Texts.Clean(request.Note), request.RejectedQuantity, Texts.Clean(request.QualityNote));
    }

    private static void Check(
        GoodsReceipt receipt,
        AgriSage.Domain.Features.Products.Entities.StoreProduct product,
        AgriSage.Domain.Features.Products.Entities.ProductPackaging packaging,
        GoodsReceiptItemRequest item, DateOnly today, Guid? exceptItem = null)
    {
        if (!product.IsActive)
            throw new BusinessRuleException("The store product is inactive.");
        var violation = ReceiptItemRules.Check(product.Product, packaging, item.SupplierLotNumber, item.ManufacturingDate,
            item.ExpiryDate, today, BusinessCalendar.Today(receipt.ReceivedAt));
        if (violation is not null)
        {
            throw new BusinessRuleException(violation.Message);
        }
        if (item.ReceivedQuantity <= 0 || item.ReceivedQuantity > long.MaxValue / packaging.ConversionToBase)
            throw new BusinessRuleException("The quantity exceeds the allowed limit for this packaging.");
        if (item.RejectedQuantity < 0 || item.RejectedQuantity > item.ReceivedQuantity)
            throw new BusinessRuleException("Số lượng lỗi phải từ 0 đến số lượng thực nhận.");
        if (item.QualityNote?.Length > 500)
            throw new BusinessRuleException("Ghi chú chất lượng tối đa 500 ký tự.");
        var previousAmount = receipt.Items.FirstOrDefault(existing => existing.Id == exceptItem)?.LineTotalAmount ?? 0m;
        var availableAmount = ReceiptImportChecks.MaxAmount - (receipt.SubtotalAmount - previousAmount);
        if (item.PurchaseUnitCost < 0 || item.PurchaseUnitCost > availableAmount / item.ReceivedQuantity)
            throw new BusinessRuleException("The line or receipt total exceeds the allowed limit.");
        var duplicate = ReceiptImportChecks.DuplicateKey(item);
        if (receipt.Items.Any(existing => existing.Id != exceptItem && ReceiptImportChecks.DuplicateKey(
            new GoodsReceiptItemRequest(existing.StoreProductId, existing.ProductPackagingId, existing.ReceivedQuantity,
                existing.PurchaseUnitCost, existing.SupplierLotNumber, existing.ManufacturingDate, existing.ExpiryDate,
                RejectedQuantity: existing.RejectedQuantity)) == duplicate))
            throw new BusinessRuleException("Duplicate receipt line.");
    }

    private async Task EnsureInvoiceAvailableAsync(Guid storeId, Guid supplierId, string? invoice,
        string? deliveryReference, Guid? exceptId, CancellationToken token, bool allowSharedInvoice = false)
    {
        if (deliveryReference?.Trim().Length > 100)
            throw new BusinessRuleException("The supplier delivery reference must be at most 100 characters.");
        if (!allowSharedInvoice && !string.IsNullOrWhiteSpace(deliveryReference) && string.IsNullOrWhiteSpace(invoice))
            throw new BusinessRuleException("A supplier invoice is required when a delivery reference is supplied.");
        if (await ReceiptImportChecks.FindInvoiceAsync(context, storeId, supplierId, invoice, deliveryReference, exceptId, token, allowSharedInvoice)
            is { } duplicate)
            throw new ConflictException($"Supplier invoice or delivery reference is already used by receipt {duplicate}.");
    }

    internal async Task EnsureSupplierUsableAsync(Guid storeId, Guid supplierId, CancellationToken cancellationToken)
    {
        var supplier = await context.Suppliers.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == supplierId && s.StoreId == storeId, cancellationToken)
            ?? throw new NotFoundException("Supplier", supplierId);

        if (!supplier.IsActive)
        {
            throw new BusinessRuleException("The supplier is not active.");
        }
    }

    internal static void EnsureNotFuture(DateTimeOffset receivedAt, DateTimeOffset now)
    {
        if (receivedAt > now + ClockTolerance)
        {
            throw new BusinessRuleException("The received time cannot be in the future.");
        }
    }

    private Guid ActorId() => currentUser.UserId ?? throw new AuthenticationFailedException("Authentication is required.");
}
