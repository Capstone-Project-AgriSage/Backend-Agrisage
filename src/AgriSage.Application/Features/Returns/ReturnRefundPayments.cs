using AgriSage.Application.Common;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Payments.Enums;
using AgriSage.Domain.Features.Returns.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Returns;

public sealed record ReturnRefundPayment(Guid PaymentId, string PaymentNumber, string PaymentMethod,
    decimal AvailableAmount, string RefundMethod);

// A paid order may include both its prepayments and later debt repayments. Never refund another order's allocation.
internal static class ReturnRefundPayments
{
    public static async Task<IReadOnlyList<ReturnRefundPayment>> LoadAsync(IAgriSageDbContext db, Guid orderId, CancellationToken token)
    {
        var debt = await (from a in db.PaymentAllocations.AsNoTracking()
                          join d in db.DebtEntries.AsNoTracking() on a.DebtEntryId equals d.Id
                          where d.OrderId == orderId && a.Status == PaymentAllocationStatus.Active
                          group a by a.PaymentId into g
                          select new { PaymentId = g.Key, Amount = g.Sum(a => a.AllocatedAmount) }).ToListAsync(token);
        var debtIds = debt.Select(d => d.PaymentId).ToArray();
        var payments = await db.Payments.AsNoTracking()
            .Where(p => (p.OrderId == orderId || debtIds.Contains(p.Id)) && p.PaymentMethod != PaymentMethod.ExchangeCredit
                && (p.Status == PaymentStatus.Paid || p.Status == PaymentStatus.PartiallyRefunded || p.Status == PaymentStatus.Refunded))
            .OrderBy(p => p.InitiatedAt).ThenBy(p => p.Id)
            .Select(p => new { p.Id, p.OrderId, p.PaymentNumber, p.PaymentMethod, p.Amount }).ToListAsync(token);
        var ids = payments.Select(p => p.Id).ToArray();
        var committed = await db.Refunds.AsNoTracking().Where(f => f.OriginalPaymentId != null && ids.Contains(f.OriginalPaymentId.Value)
                && (f.Status == RefundStatus.Pending || f.Status == RefundStatus.Completed))
            .Select(f => new { PaymentId = f.OriginalPaymentId!.Value, f.Amount,
                OrderId = f.SalesReturnId != null ? db.SalesReturns.Where(r => r.Id == f.SalesReturnId).Select(r => (Guid?)r.OrderId).FirstOrDefault() : f.OrderId })
            .ToListAsync(token);
        return payments.Select(p => {
            var attributable = p.OrderId == orderId ? p.Amount : debt.Single(d => d.PaymentId == p.Id).Amount;
            var available = Math.Min(p.Amount - committed.Where(f => f.PaymentId == p.Id).Sum(f => f.Amount),
                attributable - committed.Where(f => f.PaymentId == p.Id && f.OrderId == orderId).Sum(f => f.Amount));
            return new ReturnRefundPayment(p.Id, p.PaymentNumber, EnumText.Format(p.PaymentMethod), Math.Max(available, 0),
                p.PaymentMethod == PaymentMethod.Cash ? "CASH" : "BANK_TRANSFER");
        }).Where(p => p.AvailableAmount > 0).ToList();
    }
}
