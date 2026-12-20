using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.GoodsReceipts.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.GoodsReceipts.Import;

internal static class ReceiptImportChecks
{
    internal const decimal MaxAmount = AgriSage.Domain.Common.CostRounding.MaxMoney;

    internal static GoodsReceiptItemRequest DuplicateKey(GoodsReceiptItemRequest item) =>
        item with { SupplierLotNumber = item.SupplierLotNumber?.Trim().ToUpperInvariant(), Note = null, QualityNote = null };

    internal static async Task<string?> FindInvoiceAsync(
        IAgriSageDbContext context, Guid storeId, Guid supplierId, string? invoice, string? deliveryReference, Guid? exceptId,
        CancellationToken cancellationToken, bool allowSharedInvoice = false)
    {
        var hasDelivery = !string.IsNullOrWhiteSpace(deliveryReference);
        if (!hasDelivery && (allowSharedInvoice || string.IsNullOrWhiteSpace(invoice)))
        {
            return null;
        }

        var normalized = invoice?.Trim().ToLowerInvariant() ?? "";
        var delivery = deliveryReference?.Trim().ToLowerInvariant() ?? "";
        return await context.GoodsReceipts.AsNoTracking()
            .Where(r => r.StoreId == storeId && r.SupplierId == supplierId && r.Id != exceptId
                && r.Status != GoodsReceiptStatus.Cancelled && r.Status != GoodsReceiptStatus.Reversed
                && (r.SupplierDeliveryReference ?? "").Trim().ToLower() == delivery
                && (hasDelivery || (r.SupplierInvoiceNumber != null && r.SupplierInvoiceNumber.Trim().ToLower() == normalized)))
            .OrderBy(r => r.ReceiptNumber)
            .Select(r => r.ReceiptNumber)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
