using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Deliveries;
using AgriSage.Domain.Features.Exchanges.Entities;
using AgriSage.Domain.Features.Returns.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Exchanges;

// The cash refund a driver hands over when delivering the replacement of an AT_HOME exchange (EXCHANGES.md, exchange at
// home; FLOW_2 "cash refund handed over at delivery"). A step of the delivery-attempt transaction: it never saves.
public sealed class ExchangeCashHandover(IAgriSageDbContext db, IRowLockService locks, AuditTrail audit, DeliveryProofUrls proofUrls)
{
    public static string RefundNote(Guid exchangeId) => $"Exchange {exchangeId}: cash handed over by the driver at delivery";

    // The cash refund the deliveries of this order carry, or null for any other order.
    public static async Task<DeliveryCashRefundResponse?> FindAsync(IAgriSageDbContext db, Guid orderId, CancellationToken token)
    {
        var returnId = await ReturnIdAsync(db, orderId, token);
        if (returnId is null) return null;
        var row = await db.Refunds.AsNoTracking()
            .Where(f => f.SalesReturnId == returnId && f.RefundMethod == RefundMethod.Cash
                && (f.Status == RefundStatus.Pending || f.Status == RefundStatus.Completed))
            .OrderByDescending(f => f.RequestedAt)
            .Select(f => new { f.Id, f.RefundNumber, f.Amount, f.Status })
            .FirstOrDefaultAsync(token);
        return row is null ? null : new DeliveryCashRefundResponse(row.Id, row.RefundNumber, row.Amount, EnumText.Format(row.Status));
    }

    // Runs with the replacement order locked, before the attempt is recorded. Goods delivered while the cash refund is
    // PENDING: the driver confirms the handover and gives the recipient's signature; the refund (and, when its refunds are
    // complete, the exchange's return) completes in the same transaction. Locks: replacement order → return.
    public async Task HandOverIfDueAsync(Guid orderId, string deliveryNumber, bool delivered, bool? handedOver,
        string? signatureImageUrl, Guid actor, DateTimeOffset now, CancellationToken token)
    {
        if (!delivered) return;
        var returnId = await ReturnIdAsync(db, orderId, token);
        if (returnId is null) return;
        var pending = await db.Refunds.AsNoTracking().AnyAsync(f => f.SalesReturnId == returnId
            && f.RefundMethod == RefundMethod.Cash && f.Status == RefundStatus.Pending, token);
        if (!pending) return;

        var signature = proofUrls.Accept(signatureImageUrl, "signatureImageUrl");
        if (handedOver != true || signature is null)
        {
            throw new BusinessRuleException("Hand the cash refund to the customer and take the recipient's signature.",
                new Dictionary<string, string[]>
                {
                    [handedOver != true ? "cashHandedOver" : "signatureImageUrl"] =
                        [handedOver != true ? "Confirm that the cash was handed over." : "The recipient signs for the cash."],
                });
        }

        await locks.LockSalesReturnAsync(returnId.Value, token);
        var salesReturn = await db.SalesReturns.Include(r => r.Items).Include(r => r.Refunds)
            .SingleAsync(r => r.Id == returnId, token);
        var refund = salesReturn.Refunds.Single(f => !f.IsDeleted && f.RefundMethod == RefundMethod.Cash && f.Status == RefundStatus.Pending);
        salesReturn.CompleteRefund(refund.Id, actor, now, deliveryNumber, signature);
        if (salesReturn.Refunds.Where(f => !f.IsDeleted && f.Status == RefundStatus.Completed).Sum(f => f.Amount) == salesReturn.TotalRefundAmount)
        {
            salesReturn.Complete(now);
        }

        audit.Record("REFUND_COMPLETED", "REFUND", refund.Id, salesReturn.StoreId,
            newValues: new { refund.Amount, refund.RefundMethod, deliveryNumber });
    }

    // The return of the AT_HOME exchange (cash refund) whose replacement is this order.
    private static Task<Guid?> ReturnIdAsync(IAgriSageDbContext db, Guid orderId, CancellationToken token) =>
        db.SalesExchanges.AsNoTracking()
            .Where(e => e.ReplacementOrderId == orderId && e.Method == ExchangeMethod.AtHome
                && e.RefundMethod == ExchangeRefundMethod.CashOnDelivery)
            .Select(e => (Guid?)e.SalesReturnId).SingleOrDefaultAsync(token);
}
