using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Reports;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Inventory;

internal static class StockMovementReferences
{
    internal static (string Type, Guid Id)? Key(Guid? receipt, Guid? order, Guid? delivery, Guid? stocktake,
        Guid? salesReturn, Guid? reversal) =>
        reversal is { } v ? ("STOCK_MOVEMENT", v) : salesReturn is { } r ? ("SALES_RETURN", r) :
        stocktake is { } s ? ("STOCKTAKE", s) : receipt is { } g ? ("GOODS_RECEIPT", g) :
        delivery is { } d ? ("DELIVERY", d) : order is { } o ? ("ORDER", o) : null;

    internal static StockCardReference? Resolve((string Type, Guid Id)? key,
        IReadOnlyDictionary<(string Type, Guid Id), string> numbers) =>
        key is { } value ? new(value.Type, value.Id, numbers.GetValueOrDefault(value)) : null;

    internal static async Task<Dictionary<(string Type, Guid Id), string>> LoadAsync(IAgriSageDbContext context,
        IEnumerable<(string Type, Guid Id)?> references, CancellationToken token)
    {
        var result = new Dictionary<(string Type, Guid Id), string>();
        foreach (var group in references.OfType<(string Type, Guid Id)>().Distinct().GroupBy(k => k.Type))
        {
            var ids = group.Select(k => k.Id).ToArray();
            var query = group.Key switch
            {
                "SALES_RETURN" => context.SalesReturns.IgnoreQueryFilters().Where(x => ids.Contains(x.Id)).Select(x => new { x.Id, Number = x.ReturnNumber }),
                "STOCKTAKE" => context.Stocktakes.IgnoreQueryFilters().Where(x => ids.Contains(x.Id)).Select(x => new { x.Id, Number = x.StocktakeNumber }),
                "GOODS_RECEIPT" => context.GoodsReceipts.IgnoreQueryFilters().Where(x => ids.Contains(x.Id)).Select(x => new { x.Id, Number = x.ReceiptNumber }),
                "DELIVERY" => context.Deliveries.IgnoreQueryFilters().Where(x => ids.Contains(x.Id)).Select(x => new { x.Id, Number = x.DeliveryNumber }),
                "STOCK_MOVEMENT" => context.StockMovements.IgnoreQueryFilters().Where(x => ids.Contains(x.Id)).Select(x => new { x.Id, Number = x.MovementNumber }),
                _ => context.Orders.IgnoreQueryFilters().Where(x => ids.Contains(x.Id)).Select(x => new { x.Id, Number = x.OrderNumber })
            };
            foreach (var row in await query.AsNoTracking().ToListAsync(token))
                result.Add((group.Key, row.Id), row.Number);
        }
        return result;
    }
}
