using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Payments;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Orders.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Orders;

// Runs AFTER the verified payment transaction commits. A stock/credit failure must never roll back money received.
// The POS replay marker identifies new checkout orders; old orders retain their historical confirmation workflow.
public sealed class PaidOrderRecovery(IAgriSageDbContext db, IRowLockService locks, OrderConfirmer confirmer,
    IOrderPrepaymentLedger ledger, AuditTrail audit)
{
    public Task<List<Guid>> CandidatesAsync(int count, CancellationToken token) => db.Orders.AsNoTracking()
        .Where(o => o.Status == OrderStatus.PendingConfirmation && o.SettlementType == SettlementType.FullPayment
            && db.FinancialWriteOperations.Any(w => w.Operation == "POS_CHECKOUT" && w.ResultId == o.Id)
            && db.Payments.Any(p => p.OrderId == o.Id && p.Status == AgriSage.Domain.Features.Payments.Enums.PaymentStatus.Paid))
        .OrderBy(o => o.CreatedAt).Select(o => o.Id).Take(count).ToListAsync(token);

    public async Task TryConfirmAsync(Guid orderId, CancellationToken token)
    {
        if (!await db.FinancialWriteOperations.AsNoTracking().AnyAsync(w => w.Operation == "POS_CHECKOUT" && w.ResultId == orderId, token)) return;
        try
        {
            await using var tx = await db.BeginTransactionAsync(token);
            await locks.LockOrderAsync(orderId, token);
            var order = await db.Orders.Include(o => o.Items).SingleAsync(o => o.Id == orderId, token);
            if (order.Status != OrderStatus.PendingConfirmation || order.SettlementType != SettlementType.FullPayment
                || await ledger.GetPaidAmountAsync(orderId, token) < order.TotalAmount) return;
            await confirmer.ConfirmCoreAsync(order, null, token, order.CreatedBy);
            if (order.FulfillmentType == FulfillmentType.Delivery) order.StartPreparing();
            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
        }
        catch (Exception ex) when (ex is BusinessRuleException or DomainException or DbUpdateException)
        {
            db.DiscardChanges();
            // A durable review marker survives a sold-out confirmation. The worker retries without another payment.
            await using var tx = await db.BeginTransactionAsync(token);
            await locks.LockOrderAsync(orderId, token);
            var order = await db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId, token);
            if (!await db.AuditLogs.AnyAsync(a => a.EntityId == orderId && a.Action == "ORDER_CONFIRMATION_RETRY_REQUIRED", token))
            {
                audit.Record("ORDER_CONFIRMATION_RETRY_REQUIRED", "ORDER", orderId, order.StoreId,
                    newValues: new { order.OrderNumber, paymentReceived = true }, reason: "Verified payment retained; confirmation requires stock review.");
                await db.SaveChangesAsync(token);
            }
            await tx.CommitAsync(token);
        }
    }
}
