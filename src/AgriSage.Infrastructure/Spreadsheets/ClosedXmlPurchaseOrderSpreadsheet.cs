using AgriSage.Application.Features.Inventory;
using AgriSage.Application.Features.GoodsReceipts.Import;

namespace AgriSage.Infrastructure.Spreadsheets;

public sealed class ClosedXmlPurchaseOrderSpreadsheet : IPurchaseOrderSpreadsheet
{
    public byte[] Create(PurchasePlanView plan, string? storeName = null) =>
        VietnameseReceiptTemplateWriter.Create([], new ReceiptTemplateHeader(plan.SupplierName, plan.PlanNumber,
            plan.Lines.Select(line => new ReceiptTemplatePlanLine(line.Sku, line.PurchaseUnit, line.PurchaseQuantity,
                (decimal)line.ReceivedBaseQuantity / line.ConversionToBase,
                (decimal)line.RemainingBaseQuantity / line.ConversionToBase, line.ProductName, line.EstimatedUnitCost)).ToList(),
            Fields: new(Note: plan.Note), StoreName: storeName,
            OrderedOn: plan.OrderedAt is { } ordered ? DateOnly.FromDateTime(ordered.ToOffset(TimeSpan.FromHours(7)).DateTime) : null,
            ExpectedOn: plan.ExpectedOn));
}
