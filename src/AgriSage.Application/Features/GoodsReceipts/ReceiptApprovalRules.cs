using System.Numerics;
using AgriSage.Domain.Features.Inventory.Entities;

namespace AgriSage.Application.Features.GoodsReceipts;

internal sealed record ReceiptApprovalLine(Guid StoreProductId, long BaseQuantity, decimal UnitCost, long Conversion);

internal static class ReceiptApprovalRules
{
    internal static IReadOnlyList<string>[] Classify(PurchasePlan? plan, IReadOnlyList<ReceiptApprovalLine> items, bool ownerCreated)
    {
        var planned = plan?.Lines.ToDictionary(line => line.StoreProductId);
        var quantities = items.GroupBy(item => item.StoreProductId)
            .ToDictionary(group => group.Key, group => group.Sum(item => (decimal)item.BaseQuantity));

        return items.Select(ClassifyLine).ToArray();

        IReadOnlyList<string> ClassifyLine(ReceiptApprovalLine item)
        {
            if (planned is null)
                return ownerCreated ? [] : ["UNPLANNED_RECEIPT"];
            if (!planned.TryGetValue(item.StoreProductId, out var line))
                return ["UNPLANNED_PRODUCT"];

            var reasons = new List<string>();
            if (quantities[item.StoreProductId] > line.OrderedBaseQuantity - line.ReceivedBaseQuantity)
                reasons.Add("QUANTITY_OVER_PLAN");
            if (line.EstimatedUnitCost is not { } limit)
                reasons.Add("MISSING_APPROVED_COST");
            else if ((BigInteger)(item.UnitCost * 100m) * line.ConversionToBase >
                (BigInteger)(limit * 100m) * item.Conversion)
                reasons.Add("COST_OVER_PLAN");
            return reasons;
        }
    }
}
