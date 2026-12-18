using System.Globalization;
using System.Text.Json;
using AgriSage.Application.Common;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.GoodsReceipts.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.GoodsReceipts.Import;

// Delivery identity is independent of the invoice, receiving time and transport retry identity.
internal static class ReceiptImportDeliveryChecks
{
    internal static async Task<ReceiptImportPreviousReceipt?> FindDeliveryAsync(IAgriSageDbContext context,
        Guid storeId, Guid supplierId, string? reference, CancellationToken token)
    {
        if (Texts.Clean(reference) is not { } value) return null;
        var normalized = value.ToLowerInvariant();
        var id = await context.GoodsReceipts.AsNoTracking().Where(r => r.StoreId == storeId && r.SupplierId == supplierId &&
                r.Status != GoodsReceiptStatus.Cancelled && r.Status != GoodsReceiptStatus.Reversed &&
                r.SupplierDeliveryReference != null && r.SupplierDeliveryReference.Trim().ToLower() == normalized)
            .OrderBy(r => r.ReceiptNumber).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(token);
        return id is { } receiptId ? await ReadAsync(context, receiptId, token) : null;
    }

    internal static async Task<ReceiptImportPreviousReceipt?> FindSimilarAsync(IAgriSageDbContext context,
        Guid storeId, ReceiptImportRequest request, IReadOnlyList<GoodsReceiptItemRequest> items, CancellationToken token)
    {
        if (items.Count == 0) return null;
        var products = items.Select(i => i.StoreProductId).Distinct().ToArray();
        var amount = items.Sum(i => (i.ReceivedQuantity - i.RejectedQuantity) * i.PurchaseUnitCost);
        var candidates = await context.GoodsReceipts.AsNoTracking()
            .Where(r => r.StoreId == storeId && r.SupplierId == request.SupplierId && r.PurchasePlanId == request.PurchasePlanId &&
                r.SourceType == GoodsReceiptSourceType.ExcelTemplate && r.Status != GoodsReceiptStatus.Cancelled &&
                r.Status != GoodsReceiptStatus.Reversed && r.TotalAmount == amount && r.Items.Count == items.Count &&
                r.Items.All(i => products.Contains(i.StoreProductId)))
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id)
            .Select(r => new { r.Id, Items = r.Items.Select(i => new GoodsReceiptItemRequest(i.StoreProductId,
                i.ProductPackagingId, i.ReceivedQuantity, i.PurchaseUnitCost, i.SupplierLotNumber, i.ManufacturingDate,
                i.ExpiryDate, null, i.RejectedQuantity, null)).ToList() }).ToListAsync(token);
        var expected = Content(items);
        var match = candidates.FirstOrDefault(r => Content(r.Items).SequenceEqual(expected));
        return match is null ? null : await ReadAsync(context, match.Id, token);
    }

    private static string[] Content(IEnumerable<GoodsReceiptItemRequest> items) => items.Select(i => JsonSerializer.Serialize(new {
        i.StoreProductId, i.ProductPackagingId, i.ReceivedQuantity, i.RejectedQuantity,
        Cost = i.PurchaseUnitCost.ToString("G29", CultureInfo.InvariantCulture),
        Lot = Texts.Clean(i.SupplierLotNumber)?.ToUpperInvariant(), i.ManufacturingDate, i.ExpiryDate
    })).Order(StringComparer.Ordinal).ToArray();

    private static async Task<ReceiptImportPreviousReceipt> ReadAsync(IAgriSageDbContext context, Guid id, CancellationToken token)
    {
        var receipt = await context.GoodsReceipts.AsNoTracking().Where(r => r.Id == id)
            .Select(r => new { r.Id, r.ReceiptNumber, r.Status, r.ReceivedAt,
                Lines = r.Items.OrderBy(i => i.Id).Select(i => new ReceiptImportPreviousLine(i.StoreProduct.Product.Name,
                    i.ReceivedQuantity, i.ReceivedQuantity - i.RejectedQuantity,
                    i.ProductPackaging.PackagingName ?? i.ProductPackaging.Unit.Name)).ToList() }).SingleAsync(token);
        return new(receipt.Id, receipt.ReceiptNumber, EnumText.Format(receipt.Status), receipt.ReceivedAt, receipt.Lines);
    }
}
