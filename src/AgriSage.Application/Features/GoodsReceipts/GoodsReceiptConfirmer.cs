using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.GoodsReceipts.Import;
using AgriSage.Application.Features.Inventory;
using AgriSage.Application.Features.Permissions;
using AgriSage.Domain.Features.GoodsReceipts.Enums;
using AgriSage.Domain.Features.GoodsReceipts.Entities;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.GoodsReceipts;

// Use case "Confirm Goods Receipt" (database design §7.1). The GoodsReceipt use case owns the transaction:
//   lock the receipt → validate → find or create the logical Lots → add stock at cost (weighted average)
//   → STOCK_IN movement POSTED → receipt CONFIRMED → one SaveChanges → commit.
// Nothing is saved midway; any failure rolls everything back.
public sealed class GoodsReceiptConfirmer(
    IAgriSageDbContext context,
    IRowLockService locks,
    ICurrentUserService currentUser,
    IDateTimeProvider clock,
    IDatabaseErrorClassifier databaseErrors,
    AuditTrail? audit = null,
    IPermissionEvaluator? permissions = null)
{
    // Logical lot identity (database design §24): store product + normalized lot number + expiry date. A product
    // without lot tracking has one no-lot bucket (no lot number, no expiry).
    internal sealed record LotKey(Guid StoreProductId, string? LotNumber, DateOnly? ExpiryDate);

    public async Task ConfirmAsync(Guid receiptId, CancellationToken cancellationToken, bool submit = false)
    {
        var actorId = currentUser.UserId ?? throw new AuthenticationFailedException("Authentication is required.");
        var owner = currentUser.Role == "STORE_OWNER";
        if (!submit && !owner)
            throw new ForbiddenException("Only the store owner may approve a goods receipt.");

        var now = clock.UtcNow;
        var today = BusinessCalendar.Today(now);
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);

        await using var transaction = await context.BeginTransactionAsync(cancellationToken);
        await locks.LockStoreAsync(storeId, cancellationToken);
        await locks.LockGoodsReceiptAsync(receiptId, cancellationToken);

        var receipt = await context.GoodsReceipts
            .Include(r => r.Supplier)
            .Include(r => r.Items).ThenInclude(i => i.StoreProduct).ThenInclude(sp => sp.Product)
            .Include(r => r.Items).ThenInclude(i => i.ProductPackaging)
            .FirstOrDefaultAsync(r => r.Id == receiptId && r.StoreId == storeId, cancellationToken)
            ?? throw new NotFoundException("Goods receipt", receiptId);

        if (receipt.Status == GoodsReceiptStatus.Confirmed ||
            (submit && receipt.Status == GoodsReceiptStatus.PendingApproval))
        {
            await transaction.CommitAsync(cancellationToken);
            return;
        }

        if (submit ? receipt.Status is not (GoodsReceiptStatus.Draft or GoodsReceiptStatus.Rejected)
            : receipt.Status != GoodsReceiptStatus.PendingApproval)
            throw new BusinessRuleException("This receipt is not available for the requested approval action.");

        var previousStatus = EnumText.Format(receipt.Status);
        if (!receipt.Supplier.IsActive)
        {
            throw new BusinessRuleException("The supplier is not active.");
        }

        var items = receipt.Items.OrderBy(i => i.Id).ToList();
        if (items.Count == 0)
        {
            throw new BusinessRuleException($"Goods receipt '{receipt.ReceiptNumber}' has no items to confirm.");
        }

        var receivedOn = BusinessCalendar.Today(receipt.ReceivedAt);
        var importLines = new HashSet<GoodsReceiptItemRequest>();
        if (await ReceiptImportChecks.FindInvoiceAsync(
                context, storeId, receipt.SupplierId, receipt.SupplierInvoiceNumber, receipt.SupplierDeliveryReference,
                receipt.Id, cancellationToken, allowSharedInvoice: receipt.SourceType == GoodsReceiptSourceType.ExcelTemplate) is { } duplicate)
        {
            throw new ConflictException($"Supplier invoice is already used by receipt {duplicate}.");
        }

        foreach (var (item, index) in items.Select((item, index) => (item, index)))
        {
            var violation = ReceiptItemRules.Check(
                item.StoreProduct.Product, item.ProductPackaging, item.SupplierLotNumber,
                item.ManufacturingDate, item.ExpiryDate, today, receivedOn);

            if (violation is not null)
            {
                throw new BusinessRuleException($"Line {index + 1}: {violation.Message}");
            }

            if (!item.StoreProduct.IsActive)
                throw new BusinessRuleException($"Line {index + 1}: The store product is inactive.");

            var key = ReceiptImportChecks.DuplicateKey(new GoodsReceiptItemRequest(
                item.StoreProductId, item.ProductPackagingId, item.ReceivedQuantity, item.PurchaseUnitCost,
                item.SupplierLotNumber, item.ManufacturingDate, item.ExpiryDate, RejectedQuantity: item.RejectedQuantity));
            if (!importLines.Add(key))
                throw new BusinessRuleException($"Line {index + 1}: Duplicate receipt line.");
        }

        var quantities = items.GroupBy(item => item.StoreProductId)
            .ToDictionary(group => group.Key, group => group.Sum(item => (decimal)item.BaseQuantity));
        if (quantities.Values.Any(quantity => quantity > long.MaxValue))
            throw new BusinessRuleException("The combined receipt quantity exceeds the supported limit.");
        var amounts = quantities.Where(pair => pair.Value > 0).ToDictionary(pair => pair.Key, pair => (long)pair.Value);
        PurchasePlan? plan = receipt.PurchasePlanId is { } planId
            ? await PurchasePlanService.ForReceivingAsync(context, storeId, receipt.SupplierId, planId,
                cancellationToken, existingReceipt: true)
            : null;

        if (submit)
        {
            receipt.SubmitForApproval();
            var reasons = ReceiptApprovalRules.Classify(plan, items.Select(item => new ReceiptApprovalLine(
                item.StoreProductId, item.BaseQuantity, item.PurchaseUnitCost, item.ConversionToBaseSnapshot)).ToList(),
                owner && receipt.CreatedBy == actorId).SelectMany(reasons => reasons).Distinct().ToList();
            if (reasons.Count == 0 && (currentUser.Role is not ("STORE_OWNER" or "SALES_STAFF") ||
                (permissions is not null && !await permissions.HasAsync("GOODS_RECEIPTS.CONFIRM", cancellationToken))))
                reasons.Add("DIRECT_CONFIRM_NOT_PERMITTED");
            if (reasons.Count != 0)
            {
                audit?.Record("GOODS_RECEIPT_SUBMITTED", "GOODS_RECEIPT", receiptId, storeId,
                    new { status = previousStatus }, new { status = "PENDING_APPROVAL" }, string.Join(',', reasons));
                await context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return;
            }
        }

        if (plan is not null && amounts.Count > 0)
        {
            plan.Receive(amounts, now);
            audit?.Record("PURCHASE_PLAN_RECEIVED", "PURCHASE_PLAN", plan.Id, storeId,
                newValues: new { receiptId, plan.Status, amounts });
        }

        var productIds = items.Select(i => i.StoreProductId).Distinct().ToArray();
        var existingLotIds = await context.InventoryLots.AsNoTracking()
            .Where(l => productIds.Contains(l.StoreProductId)).Select(l => l.Id).ToListAsync(cancellationToken);
        await locks.LockLotBalancesAsync(existingLotIds, cancellationToken);
        var acceptedItems = items.Where(item => item.AcceptedQuantity > 0).ToList();
        var lots = await ResolveLotsAsync(acceptedItems, cancellationToken);
        var packagingModes = await LotPackagingPolicy.LoadAsync(context, productIds, cancellationToken);

        var movement = new StockMovement(
            storeId,
            await DocumentNumbers.NextMovementNumberAsync(context, today, cancellationToken),
            StockMovementType.StockIn,
            receipt.ReceivedAt,
            actorId,
            goodsReceiptId: receipt.Id);

        var lotIdsByItem = new Dictionary<Guid, Guid>();
        foreach (var item in acceptedItems)
        {
            var lot = lots[KeyOf(item)];
            var wholeReceipt = packagingModes.TryGetValue(item.StoreProductId, out var mode)
                && item.ProductPackagingId == mode.PackagingId && item.ConversionToBaseSnapshot == mode.Conversion;
            var change = wholeReceipt
                ? lot.ReceiveWholePackages(item.BaseQuantity, item.BaseUnitCost, mode!.PackagingId, mode.Conversion, item.LineTotalAmount)
                : lot.ReceiveStock(item.BaseQuantity, item.BaseUnitCost, item.LineTotalAmount);

            movement.AddItem(lot.Id, change, item.Note, item.Id);
            lotIdsByItem[item.Id] = lot.Id;
        }

        receipt.Confirm(actorId, now, lotIdsByItem);
        await GoodsReceiptReturns.AutoLinkAsync(context, storeId, receipt, audit, cancellationToken);
        if (acceptedItems.Count > 0)
        {
            movement.Post(actorId, now);
            context.StockMovements.Add(movement);
        }
        audit?.Record("GOODS_RECEIPT_CONFIRMED", "GOODS_RECEIPT", receipt.Id, storeId,
            new { receipt.ReceiptNumber, status = previousStatus },
            new { receipt.ReceiptNumber, status = "CONFIRMED", receipt.TotalAmount, movementId = acceptedItems.Count > 0 ? (Guid?)movement.Id : null,
                items = items.Select(i => new { i.Id, i.StoreProductId, i.ProductPackagingId, i.ReceivedQuantity,
                    i.RejectedQuantity, i.AcceptedQuantity, i.QualityNote,
                    i.ConversionToBaseSnapshot, i.BaseQuantity, i.BaseUnitCost,
                    inventoryLotId = lotIdsByItem.GetValueOrDefault(i.Id) }).ToArray() }, receipt.Note);

        try
        {
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (databaseErrors.IsUniqueViolation(exception))
        {
            // Another receipt created the same logical lot at the same moment.
            throw new ConflictException("The inventory lot was created by another request; please try again.");
        }
    }

    internal static LotKey KeyOf(AgriSage.Domain.Features.GoodsReceipts.Entities.GoodsReceiptItem item) =>
        item.StoreProduct.Product.RequiresLotTracking
            ? new LotKey(item.StoreProductId, item.SupplierLotNumber!.Trim().ToLowerInvariant(), item.ExpiryDate)
            : new LotKey(item.StoreProductId, null, null);

    private async Task<Dictionary<LotKey, InventoryLot>> ResolveLotsAsync(
        IReadOnlyList<AgriSage.Domain.Features.GoodsReceipts.Entities.GoodsReceiptItem> items,
        CancellationToken cancellationToken)
    {
        var lots = new Dictionary<LotKey, InventoryLot>();

        foreach (var group in items.GroupBy(KeyOf))
        {
            var key = group.Key;
            var first = group.First();
            var manufactureDates = group.Select(item => item.ManufacturingDate).OfType<DateOnly>().Distinct().ToArray();
            if (key.LotNumber is not null && manufactureDates.Length > 1)
                throw new BusinessRuleException("Receipt lines for the same lot must use the same manufacturing date.");

            var lot = key.LotNumber is null
                ? await context.InventoryLots.Include(l => l.Balance)
                    .FirstOrDefaultAsync(l => l.StoreProductId == key.StoreProductId && l.LotNumber == null, cancellationToken)
                : await context.InventoryLots.Include(l => l.Balance)
                    .FirstOrDefaultAsync(
                        l => l.StoreProductId == key.StoreProductId
                             && l.LotNumber != null && l.LotNumber.ToLower() == key.LotNumber
                             && l.ExpiryDate == key.ExpiryDate,
                        cancellationToken);

            if (key.LotNumber is not null && lot?.ManufacturingDate is { } storedDate &&
                manufactureDates.Length == 1 && manufactureDates[0] != storedDate)
                throw new BusinessRuleException("The manufacturing date differs from the existing lot.");
            if (lot is null)
            {
                lot = new InventoryLot(
                    key.StoreProductId,
                    key.LotNumber is null ? null : first.SupplierLotNumber!.Trim(),
                    group.Select(i => i.ManufacturingDate).FirstOrDefault(d => d is not null),
                    key.ExpiryDate);
                context.InventoryLots.Add(lot);
            }
            else if (lot.Status == InventoryLotStatus.Depleted)
            {
                // Stock is coming in again. Quarantined, blocked or expired lots keep their status: the goods are
                // received but stay unsellable until staff decide.
                lot.ChangeStatus(InventoryLotStatus.Active);
            }

            lots[key] = lot;
        }

        return lots;
    }
}
