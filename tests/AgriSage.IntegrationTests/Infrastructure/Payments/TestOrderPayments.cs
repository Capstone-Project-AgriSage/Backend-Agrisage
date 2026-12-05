using AgriSage.Domain.Features.Payments.Entities;
using AgriSage.Domain.Features.Payments.Enums;
using AgriSage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.IntegrationTests.Infrastructure.Payments;

// D1 (FLOW_2 §7): a FULL_PAYMENT order is dispatched only when paid. Tests about deliveries pay what is left in cash at the
// counter first: a PAID cash payment with its ORDER allocation, as F1.3 records it.
public static class TestOrderPayments
{
    public static Task PayInFullAsync(AgriSageDbContext context, Guid orderId, CancellationToken token) =>
        PayAsync(context, orderId, null, token);

    // `amount` null = everything still to pay.
    public static async Task PayAsync(AgriSageDbContext context, Guid orderId, decimal? amount, CancellationToken token)
    {
        var order = await context.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, token);
        var paid = await new AgriSage.Application.Features.Payments.OrderPrepaymentLedger(context).GetPaidAmountAsync(orderId, token);
        var left = order.TotalAmount - paid;
        var value = amount ?? left;
        if (value <= 0)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var payment = new Payment(order.StoreId, $"PM-TEST-{Guid.NewGuid():N}"[..20], PaymentContext.OrderPayment, PaymentMethod.Cash,
            value, now, order.FarmerProfileId, order.CreatedBy, orderId: order.Id);
        payment.MarkPaid(PaymentConfirmationSource.Staff, now, order.CreatedBy);
        payment.AllocateToOrder(order.Id, value, now, order.CreatedBy);
        context.Payments.Add(payment);
        await context.SaveChangesAsync(token);
    }
}
