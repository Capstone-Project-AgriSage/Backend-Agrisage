using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Exchanges.Entities;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Orders.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Exchanges;

internal static class CounterExchangePayments
{
    public static Task<bool> CanCollectAsync(IAgriSageDbContext db, Order order, CancellationToken token) =>
        order.Status == OrderStatus.Completed && order.Source == OrderSource.Counter
        && order.FulfillmentType == FulfillmentType.Pickup && order.SettlementType == SettlementType.FullPayment
        ? db.SalesExchanges.AsNoTracking().AnyAsync(e => e.ReplacementOrderId == order.Id && e.StoreId == order.StoreId
            && e.Method == ExchangeMethod.InStore && e.Status == ExchangeStatus.Completed && e.Difference > 0, token)
        : Task.FromResult(false);
}
