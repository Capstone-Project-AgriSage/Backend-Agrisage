using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Deliveries;
using AgriSage.Application.Features.Orders;
using AgriSage.Application.Features.Returns;
using AgriSage.Domain.Features.Deliveries.Enums;
using AgriSage.Domain.Features.Exchanges.Entities;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Payments.Enums;
using AgriSage.Domain.Features.Returns.Entities;
using AgriSage.Domain.Features.Returns.Enums;
using AgriSage.Domain.Features.Stores.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Exchanges;

// One-trip exchange at home (EXCHANGES.md, 2026-12-07). The driver brings the new goods, video-calls a store owner or
// sales staff member who checks the old goods (outside the system), then records the result on the delivery attempt:
//  - delivered: the old goods are received and accepted at their snapshot value, the money is settled, exchange COMPLETED;
//  - EXCHANGE_REFUSED: nothing is exchanged; the delivery note, the replacement order and the exchange are cancelled.
// Steps of the delivery-attempt transaction (or of the exchange/expiry transaction for VoidReplacementAsync): never save.
// Locks: replacement order (held by the caller) → original order → return.
public sealed class ExchangeOneTrip(IAgriSageDbContext db, IRowLockService locks, IDateTimeProvider clock, AuditTrail audit,
    SalesReturnQueries returnQueries, SalesReturnService returns, OrderCanceller canceller, DeliveryProofUrls proofUrls)
{
    public const string RefusedReasonCode = "EXCHANGE_REFUSED";
    public const int PaymentDays = 3;
    public const int ReminderAfterDays = 1;

    // The approved one-trip exchange whose replacement is this order, tracked; null for any other order.
    public Task<SalesExchange?> ForReplacementAsync(Guid orderId, CancellationToken token) =>
        db.SalesExchanges.Include(e => e.Items)
            .SingleOrDefaultAsync(e => e.ReplacementOrderId == orderId && e.OneTrip && e.Status == ExchangeStatus.Approved, token);

    // What the driver needs on the delivery of a one-trip exchange's replacement; null for any other order.
    public static async Task<DeliveryExchangeResponse?> ForDeliveryAsync(IAgriSageDbContext db, Guid orderId, CancellationToken token)
    {
        var e = await db.SalesExchanges.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ReplacementOrderId == orderId && x.OneTrip, token);
        if (e is null) return null;
        var returnNumber = await db.SalesReturns.AsNoTracking().Where(r => r.Id == e.SalesReturnId).Select(r => r.ReturnNumber).SingleAsync(token);
        var items = await (from i in db.SalesReturnItems.AsNoTracking()
                           join o in db.OrderItems.IgnoreQueryFilters().AsNoTracking() on i.OrderItemId equals o.Id
                           where i.SalesReturnId == e.SalesReturnId
                           orderby o.ProductNameSnapshot
                           select new DeliveryExchangeItemResponse(o.ProductNameSnapshot, o.PackagingNameSnapshot,
                               i.ReturnedBaseQuantity / i.ConversionToBaseSnapshot)).ToListAsync(token);
        var deciders = await db.StoreMembers.AsNoTracking()
            .Where(m => m.StoreId == e.StoreId && m.Status == StoreMemberStatus.Active && m.User.Status == UserStatus.Active
                && (m.User.Role.Code == RoleCode.StoreOwner || m.User.Role.Code == RoleCode.SalesStaff))
            .OrderBy(m => m.User.FullName)
            .Select(m => new DeliveryExchangeDeciderResponse(m.UserId, m.User.FullName, m.User.Role.Code == RoleCode.StoreOwner ? "STORE_OWNER" : "SALES_STAFF"))
            .ToListAsync(token);
        return new(e.Id, returnNumber, items, CashDue(e), deciders);
    }

    // Cash the driver hands over at the door: a cash-paid original, refund by cash, new goods cheaper.
    public static decimal CashDue(SalesExchange e) =>
        e.OneTrip && e.OriginalSettlement == ExchangeOriginalSettlement.Cash && e.RefundMethod == ExchangeRefundMethod.CashOnDelivery
            && e.Difference < 0 ? -e.Difference!.Value : 0m;

    // The store owner or sales staff member named by the driver: an active member of this store.
    public async Task<Guid> DeciderAsync(Guid? userId, Guid storeId, CancellationToken token)
    {
        var ok = userId is { } id && await db.StoreMembers.AsNoTracking().AnyAsync(m => m.StoreId == storeId && m.UserId == id
            && m.Status == StoreMemberStatus.Active && m.User.Status == UserStatus.Active
            && (m.User.Role.Code == RoleCode.StoreOwner || m.User.Role.Code == RoleCode.SalesStaff), token);
        if (!ok)
            throw new BusinessRuleException("Choose the store owner or sales staff member who checked the old goods on the video call.",
                new Dictionary<string, string[]> { ["exchangeDecidedBy"] = ["Choose who checked the old goods."] });
        return userId!.Value;
    }

    // Before anything changes: a cash refund at the door needs the handover and the recipient's signature.
    public string? RequireCashHandover(SalesExchange e, bool? handedOver, string? signatureImageUrl)
    {
        if (CashDue(e) == 0) return null;
        var signature = proofUrls.Accept(signatureImageUrl, "signatureImageUrl");
        if (handedOver != true || signature is null)
            throw new BusinessRuleException("Hand the cash refund to the customer and take the recipient's signature.",
                new Dictionary<string, string[]>
                {
                    [handedOver != true ? "cashHandedOver" : "signatureImageUrl"] =
                        [handedOver != true ? "Confirm that the cash was handed over." : "The recipient signs for the cash."],
                });
        return signature;
    }

    // After the SALE of the replacement was posted in this transaction.
    public async Task SettleAtDoorAsync(SalesExchange e, Guid driverMemberId, string proofUrl, Guid decidedBy,
        string? signatureUrl, string deliveryNumber, Guid actor, CancellationToken token)
    {
        var now = clock.UtcNow;
        await locks.LockOrderAsync(e.OrderId, token);
        await locks.LockSalesReturnAsync(e.SalesReturnId, token);
        var r = await db.SalesReturns.Include(x => x.Items).Include(x => x.Refunds).Include(x => x.Pickups)
            .SingleAsync(x => x.Id == e.SalesReturnId, token);
        var original = await returnQueries.OrderAsync(e.OrderId, e.StoreId, null, false, token);
        var decider = await db.Users.AsNoTracking().Where(u => u.Id == decidedBy).Select(u => u.FullName).SingleAsync(token);

        // The driver collected the old goods (the attempt's proof photo); the staff member on the call accepted them all.
        var (pickup, _) = r.AssignPickup(driverMemberId, actor, now, null, "Đổi hàng tại nhà: nhận hàng cũ khi giao hàng mới.");
        r.CompletePickup(pickup.Id, now, proofUrl);
        r.MarkReceived(actor, now);
        foreach (var item in r.Items.Where(i => !i.IsDeleted).ToList())
            r.InspectItem(item.Id, ReturnConditionStatus.Resellable, $"Nhận tại nhà khách; {decider} kiểm tra qua gọi video.");

        // The exchange credit pays the replacement first; only what is left reduces the original debt (CREDIT original),
        // and what the debt does not take is refunded.
        await returns.AllocateAcceptedValuesAsync(r, token);
        var value = r.TotalReturnAmount;
        var credit = Math.Min(value, e.ReplacementAmount);
        await returns.CompleteInspectionCoreAsync(r, original, actor, token, debtCap: value - credit);
        if (credit > 0) await AddRefundAsync(r, credit, RefundMethod.ExchangeCredit, e, actor, deliveryNumber, now, token, complete: true);
        var rest = r.TotalRefundAmount - credit;
        if (rest > 0)
        {
            if (CashDue(e) == rest)
                await AddRefundAsync(r, rest, RefundMethod.Cash, e, actor, deliveryNumber, now, token, complete: true, proof: signatureUrl);
            else
                // Staff transfer it and record the screenshot on the exchange (POST /api/exchanges/{id}/complete-refund).
                await AddRefundAsync(r, rest, RefundMethod.BankTransfer, e, actor, null, now, token, complete: false);
        }

        if (r.Status != SalesReturnStatus.Completed
            && r.Refunds.Where(f => !f.IsDeleted && f.Status == RefundStatus.Completed).Sum(f => f.Amount) == r.TotalRefundAmount)
            r.Complete(now);
        e.CompleteAtDoor(decidedBy, deliveryNumber, now);
        audit.Record("EXCHANGE_COMPLETE_AT_DOOR", "EXCHANGE", e.Id, e.StoreId,
            newValues: new { e.Status, e.Difference, e.ReplacementOrderId, decidedBy, debtAdjustment = r.TotalDebtAdjustment, refundPending = rest > 0 && CashDue(e) != rest ? rest : 0m });
    }

    // Nothing is exchanged. Issued goods stay with the driver until staff receive them; only then is the replacement voided.
    public async Task RefuseAtDoorAsync(SalesExchange e, Guid decidedBy, string reason, string proofUrl, Guid actor,
        CancellationToken token, bool awaitingStockReturn = false)
    {
        var now = clock.UtcNow;
        await locks.LockOrderAsync(e.OrderId, token);
        await locks.LockSalesReturnAsync(e.SalesReturnId, token);
        var r = await db.SalesReturns.Include(x => x.Items).Include(x => x.Refunds).Include(x => x.Pickups)
            .SingleAsync(x => x.Id == e.SalesReturnId, token);
        var text = "Không đổi hàng: hàng cũ không đạt khi kiểm tra tại nhà. " + reason;
        if (!awaitingStockReturn)
            await VoidReplacementAsync(e, actor, now, text, false, token, deliveryCancelled: true);
        e.RefuseAtDoor(decidedBy, reason, proofUrl);
        r.Cancel(actor, now, text);
        audit.Record("EXCHANGE_REFUSED_AT_DOOR", "EXCHANGE", e.Id, e.StoreId,
            newValues: new { e.Status, e.ReplacementOrderId, decidedBy }, reason: reason);
    }

    // Cancels the replacement order of a one-trip exchange (the caller holds the original order and return locks, or the
    // replacement order lock): stock and credit reservations are released, the exchange credit goes back (noncash) and a
    // payOS payment becomes a PENDING bank-transfer refund that staff complete (cancelled-order refunds).
    public async Task VoidReplacementAsync(SalesExchange e, Guid actor, DateTimeOffset now, string reason, bool automatic,
        CancellationToken token, bool deliveryCancelled = false)
    {
        if (e.ReplacementOrderId is not { } orderId) return;
        await locks.LockOrderAsync(orderId, token);
        var order = await db.Orders.Include(o => o.Items).SingleAsync(o => o.Id == orderId, token);
        if (order.Status == OrderStatus.Cancelled) return;
        if (!deliveryCancelled && await db.Deliveries.AnyAsync(d => d.OrderId == orderId && d.Status != DeliveryStatus.Cancelled, token))
            throw new BusinessRuleException("Cancel the delivery note of the replacement order first.");
        var before = order.Status;
        await canceller.CancelAsync(order, actor, now, reason, token, exchangeVoid: true);
        audit.Record("ORDER_CANCELLED", "ORDER", order.Id, order.StoreId,
            new { status = EnumText.Format(before) },
            new { status = EnumText.Format(order.Status), order.OrderNumber, exchangeId = e.Id, automatic }, reason);
    }

    private async Task AddRefundAsync(SalesReturn r, decimal amount, RefundMethod method, SalesExchange e, Guid actor,
        string? reference, DateTimeOffset now, CancellationToken token, bool complete, string? proof = null)
    {
        var refund = r.RequestRefund(await RefundNumberAsync(e.StoreId, now, token), method, amount, actor, now, note: "Exchange " + e.Id);
        if (complete) r.CompleteRefund(refund.Id, actor, now, reference, proof);
        db.Refunds.Add(refund);
        audit.Record(complete ? "REFUND_COMPLETED" : "REFUND_PENDING", "REFUND", refund.Id, e.StoreId,
            newValues: new { refund.Amount, refund.RefundMethod, exchangeId = e.Id });
    }

    private async Task<string> RefundNumberAsync(Guid store, DateTimeOffset now, CancellationToken token)
    {
        var day = BusinessCalendar.Today(now);
        var next = await DocumentNumbers.NextAsync(db.Refunds.IgnoreQueryFilters().AsNoTracking().Where(r => r.StoreId == store)
            .Select(r => r.RefundNumber), DocumentNumbers.Refund, day, token);
        var local = db.Refunds.Local.Where(r => r.StoreId == store).Select(r => DocumentNumbers.SequenceOf(r.RefundNumber, DocumentNumbers.Refund, day) + 1);
        return DocumentNumbers.Format(DocumentNumbers.Refund, day,
            Math.Max(DocumentNumbers.SequenceOf(next, DocumentNumbers.Refund, day), local.DefaultIfEmpty(1).Max()));
    }
}
