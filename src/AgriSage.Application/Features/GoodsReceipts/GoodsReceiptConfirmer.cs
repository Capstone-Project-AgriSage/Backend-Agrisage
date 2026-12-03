using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.GoodsReceipts.Import;
using AgriSage.Application.Features.Inventory;
using AgriSage.Domain.Features.GoodsReceipts.Enums;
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
    AuditTrail? audit = null)
{
    // Logical lot identity (database design §24): store product + normalized lot number + expiry date. A product
    // without lot tracking has one no-lot bucket (no lot number, no expiry).
    internal sealed record LotKey(Guid StoreProductId, string? LotNumber, DateOnly? ExpiryDate);

    public async Task ConfirmAsync(Guid receiptId, CancellationToken cancellationToken)
    {
        var actorId = currentUser.UserId ?? throw new AuthenticationFailedException("Authentication is required.");
        if (currentUser.Role != "STORE_OWNER")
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

        if (receipt.Status != GoodsReceiptStatus.PendingApproval)
        {
            throw new BusinessRuleException(
                $"Goods receipt '{receipt.ReceiptNumber}' is {EnumText.Format(receipt.Status)}; only receipts pending approval can be confirmed.");
        }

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
                receipt.Id, cancellationToken) is { } duplicate)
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
                item.SupplierLotNumber, item.ManufacturingDate, item.ExpiryDate));
            if (!importLines.Add(key))
                throw new BusinessRuleException($"Line {index + 1}: Duplicate receipt line.");
        }

        if (receipt.PurchasePlanId is { } planId)
        {
            var plan = await PurchasePlanService.ForReceivingAsync(
                context, storeId, receipt.SupplierId, planId, cancellationToken, tracking: true);
            var amounts = items.GroupBy(item => item.StoreProductId)
                .ToDictionary(group => group.Key, group => group.Sum(item => item.BaseQuantity));
            plan.Receive(amounts, now);
            audit?.Record("PURCHASE_PLAN_RECEIVED", "PURCHASE_PLAN", plan.Id, storeId,
                newValues: new { receiptId, plan.Status, amounts });
        }

        var lots = await ResolveLotsAsync(items, cancellationToken);

        var movement = new StockMovement(
            storeId,
            await DocumentNumbers.NextMovementNumberAsync(context, today, cancellationToken),
            StockMovementType.StockIn,
            receipt.ReceivedAt,
            actorId,
            goodsReceiptId: receipt.Id);

        var lotIdsByItem = new Dictionary<Guid, Guid>();
        foreach (var item in items)
        {
            var lot = lots[KeyOf(item)];
            var change = lot.ReceiveStock(item.BaseQuantity, item.BaseUnitCost);

            movement.AddItem(lot.Id, change, item.Note, item.Id);
            lotIdsByItem[item.Id] = lot.Id;
        }

        receipt.Confirm(actorId, now, lotIdsByItem);
        movement.Post(actorId, now);
        context.StockMovements.Add(movement);
        audit?.Record("GOODS_RECEIPT_CONFIRMED", "GOODS_RECEIPT", receipt.Id, storeId,
            new { receipt.ReceiptNumber, status = "PENDING_APPROVAL" },
            new { receipt.ReceiptNumber, status = "CONFIRMED", receipt.TotalAmount, movementId = movement.Id,
                items = items.Select(i => new { i.Id, i.StoreProductId, i.BaseQuantity, i.BaseUnitCost,
                    inventoryLotId = lotIdsByItem[i.Id] }).ToArray() }, receipt.Note);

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
