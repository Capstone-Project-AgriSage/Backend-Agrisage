using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using AgriSage.Domain.Features.GoodsReceipts.Entities;
using AgriSage.Domain.Features.GoodsReceipts.Enums;
using AgriSage.Domain.Features.Inventory.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.GoodsReceipts;

// Draft handling of goods receipts. Only DRAFT receipts change; confirmation is GoodsReceiptConfirmer.
public sealed class GoodsReceiptService(
    IAgriSageDbContext context,
    IRowLockService locks,
    ICurrentUserService currentUser,
    IDateTimeProvider clock,
    IDatabaseErrorClassifier databaseErrors,
    GoodsReceiptConfirmer confirmer) : IGoodsReceiptService
{
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);

    public Task<GoodsReceiptResponse> CreateAsync(CreateGoodsReceiptRequest request, CancellationToken cancellationToken) =>
        CreateAsync(request, GoodsReceiptSourceType.Manual, null, cancellationToken);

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
        var today = BusinessCalendar.Today(now);

        var number = await DocumentNumbers.NextReceiptNumberAsync(context, storeId, today, cancellationToken);
        var receipt = new GoodsReceipt(
            storeId, request.SupplierId, number, receivedAt, actorId, sourceType,
            sourceFileName: sourceFileName,
            supplierInvoiceNumber: Texts.Clean(request.SupplierInvoiceNumber),
            supplierInvoiceDate: request.SupplierInvoiceDate,
            note: Texts.Clean(request.Note),
            receiptId: receiptId);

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

        var items = receipt.Items.OrderBy(i => i.Id).Select(i => new GoodsReceiptItemResponse(
            i.Id, i.StoreProductId, i.StoreProduct.Product.Sku, i.StoreProduct.Product.Name, i.ProductPackagingId,
            i.ProductPackaging.Unit.Name, i.ProductPackaging.PackagingName, i.ReceivedQuantity, i.ConversionToBaseSnapshot,
            i.BaseQuantity, i.PurchaseUnitCost, i.BaseUnitCost, i.LineTotalAmount, i.SupplierLotNumber, i.ManufacturingDate,
            i.ExpiryDate, i.InventoryLotId, i.Note)).ToList();

        return new GoodsReceiptResponse(
            receipt.Id, receipt.ReceiptNumber, receipt.SupplierId, receipt.Supplier.Name, receipt.SupplierInvoiceNumber,
            receipt.SupplierInvoiceDate, receipt.ReceivedAt, receipt.ReceivedBy, EnumText.Format(receipt.SourceType),
            EnumText.Format(receipt.Status), receipt.SubtotalAmount, receipt.TotalAmount, receipt.Note, receipt.ConfirmedAt,
            receipt.ConfirmedBy, receipt.CancelledAt, receipt.CancelledBy, receipt.CancelReason, movementId, items);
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

        var items = rows.Select(r => new GoodsReceiptListItem(
            r.Id, r.ReceiptNumber, r.SupplierId, r.SupplierName, r.SupplierInvoiceNumber, r.ReceivedAt,
            EnumText.Format(r.Status), r.TotalAmount, r.ItemCount)).ToList();

        return new PagedResult<GoodsReceiptListItem>(items, request.Page, request.PageSize, total);
    }

    public Task<GoodsReceiptResponse> UpdateHeaderAsync(Guid id, UpdateGoodsReceiptRequest request, CancellationToken cancellationToken) =>
        MutateAndGetAsync(id, async receipt =>
        {
            var actorId = ActorId();
            await EnsureSupplierUsableAsync(receipt.StoreId, request.SupplierId, cancellationToken);
            EnsureNotFuture(request.ReceivedAt, clock.UtcNow);
            receipt.UpdateHeader(
                request.SupplierId, Texts.Clean(request.SupplierInvoiceNumber), request.SupplierInvoiceDate,
                request.ReceivedAt, actorId, Texts.Clean(request.Note));
        }, cancellationToken);

    public Task<GoodsReceiptResponse> AddItemAsync(Guid id, GoodsReceiptItemRequest request, CancellationToken cancellationToken) =>
        MutateAndGetAsync(id, receipt => AddItemAsync(receipt, receipt.StoreId, request,
            BusinessCalendar.Today(clock.UtcNow), cancellationToken), cancellationToken);

    public Task<GoodsReceiptResponse> UpdateItemAsync(
        Guid id, Guid itemId, UpdateGoodsReceiptItemRequest request, CancellationToken cancellationToken) =>
        MutateAndGetAsync(id, receipt =>
        {
            var item = receipt.Items.FirstOrDefault(i => i.Id == itemId)
                ?? throw new NotFoundException("Goods receipt item", itemId);

            Check(item.StoreProduct.Product, item.ProductPackaging, request.SupplierLotNumber, request.ManufacturingDate,
                request.ExpiryDate, BusinessCalendar.Today(clock.UtcNow));
            receipt.UpdateItem(
                itemId, request.ReceivedQuantity, request.PurchaseUnitCost, Texts.Clean(request.SupplierLotNumber),
                request.ManufacturingDate, request.ExpiryDate, Texts.Clean(request.Note));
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

    private async Task<GoodsReceiptResponse> MutateAndGetAsync(Guid id, Func<GoodsReceipt, Task> change, CancellationToken cancellationToken)
    {
        await MutateAsync(id, change, cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    private async Task MutateAsync(Guid id, Func<GoodsReceipt, Task> change, CancellationToken cancellationToken)
    {
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        await using var transaction = await context.BeginTransactionAsync(cancellationToken);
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
        Check(storeProduct.Product, packaging, request.SupplierLotNumber, request.ManufacturingDate, request.ExpiryDate, today);
        receipt.AddItem(
            storeProduct, packaging, request.ReceivedQuantity, request.PurchaseUnitCost, Texts.Clean(request.SupplierLotNumber),
            request.ManufacturingDate, request.ExpiryDate, Texts.Clean(request.Note));
    }

    private static void Check(
        AgriSage.Domain.Features.Products.Entities.Product product,
        AgriSage.Domain.Features.Products.Entities.ProductPackaging packaging,
        string? lotNumber, DateOnly? manufacturingDate, DateOnly? expiryDate, DateOnly today)
    {
        var violation = ReceiptItemRules.GetViolation(product, packaging, lotNumber, manufacturingDate, expiryDate, today);
        if (violation is not null)
        {
            throw new BusinessRuleException(violation);
        }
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
