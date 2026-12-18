using System.Text.Json;
using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Payments.Entities;
using AgriSage.Domain.Features.Payments.Enums;
using AgriSage.Domain.Features.Returns.Entities;
using AgriSage.Domain.Features.Returns.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Returns;

// Transaction owner for refund records only. Staff execute the money transfer outside the system.
// Lock order → return (when applicable) → payment; both refund sources share the payment's remaining capacity.
public sealed class RefundService(IAgriSageDbContext context, IRowLockService locks, ICurrentUserService user,
    IDateTimeProvider clock, AuditTrail audit, AgriSage.Application.Features.Permissions.IPermissionEvaluator? permissions = null) : IRefundService
{
    public async Task<IReadOnlyList<ReturnRefundPayment>> ListReturnPaymentsAsync(Guid id, CancellationToken token)
    {
        await ActorAsync("REFUNDS.CREATE_RETURN", token);
        var store = await ActiveStore.GetIdAsync(context, token);
        var orderId = await context.SalesReturns.AsNoTracking().Where(r => r.Id == id && r.StoreId == store)
            .Select(r => (Guid?)r.OrderId).SingleOrDefaultAsync(token) ?? throw new NotFoundException("Sales return", id);
        return await ReturnRefundPayments.LoadAsync(context, orderId, token);
    }

    public Task<RefundResponse> CreateReturnAsync(Guid id, RefundRequest request, CancellationToken token) =>
        ReturnAsync(id, null, request.OriginalPaymentId, async (r, _, actor) =>
        {
            EnumText.TryParse<RefundMethod>(request.RefundMethod, out var method);
            var options = await ReturnRefundPayments.LoadAsync(context, r.OrderId, token);
            var candidates = options.Where(p => (request.OriginalPaymentId == null || p.PaymentId == request.OriginalPaymentId)
                && p.AvailableAmount >= request.Amount).ToList();
            if (candidates.Count != 1)
                throw new BusinessRuleException("Chọn giao dịch thanh toán gốc còn đủ số tiền được hoàn.");
            var source = candidates[0];
            if (EnumText.Format(method) != source.RefundMethod)
                throw new BusinessRuleException("Hình thức hoàn phải theo giao dịch gốc: tiền mặt hoàn tiền mặt, payOS/chuyển khoản hoàn chuyển khoản.");
            await locks.LockPaymentAsync(source.PaymentId, token);
            var remaining = (await ReturnRefundPayments.LoadAsync(context, r.OrderId, token)).SingleOrDefault(p => p.PaymentId == source.PaymentId);
            if (remaining is null || remaining.AvailableAmount < request.Amount)
                throw new BusinessRuleException("Giao dịch gốc không còn đủ số tiền được hoàn. Vui lòng tải lại.");
            var refund = r.RequestRefund(await NumberAsync(r.StoreId, token), method, request.Amount, actor, clock.UtcNow,
                source.PaymentId, Texts.Clean(request.Note), Texts.Clean(request.ExternalReference));
            return refund;
        }, token, request.Amount);

    public Task<RefundResponse> CompleteReturnAsync(Guid id, Guid refundId, CompleteRefundRequest request, CancellationToken token) =>
        ReturnAsync(id, refundId, null, async (r, refund, actor) =>
        {
            if (refund!.OriginalPaymentId is null)
                throw new BusinessRuleException("Khoản hoàn cũ chưa gắn giao dịch gốc. Hãy hủy và tạo lại khoản hoàn theo giao dịch gốc.");
            var payment = context.Payments.Local.Single(p => p.Id == refund.OriginalPaymentId);
            var expected = payment.PaymentMethod == PaymentMethod.Cash ? RefundMethod.Cash : RefundMethod.BankTransfer;
            if (refund.RefundMethod != expected)
                throw new BusinessRuleException("Khoản hoàn chưa đúng hình thức thanh toán gốc. Hãy hủy và tạo lại khoản hoàn.");
            RequireTransferProof(expected, request.ProofFileUrl);
            r.CompleteRefund(refundId, actor, clock.UtcNow, Texts.Clean(request.ExternalReference), Texts.Clean(request.ProofFileUrl), Texts.Clean(request.Note));
            await UpdatePaymentAsync(refund!, token);
            if (r.Refunds.Where(f => !f.IsDeleted && f.Status == RefundStatus.Completed).Sum(f => f.Amount) == r.TotalRefundAmount)
                r.Complete(clock.UtcNow);
            return refund!;
        }, token);
    public Task<RefundResponse> FailReturnAsync(Guid id, Guid refundId, FailRefundRequest request, CancellationToken token) =>
        ReturnAsync(id, refundId, null, (r, refund, _) =>
        {
            r.FailRefund(refundId, Texts.Clean(request.Note)); return Task.FromResult(refund!);
        }, token);
    public Task<RefundResponse> CancelReturnAsync(Guid id, Guid refundId, CancelRefundRequest request, CancellationToken token) =>
        ReturnAsync(id, refundId, null, (r, refund, actor) =>
        {
            r.CancelRefund(refundId, actor, clock.UtcNow, request.Reason.Trim()); return Task.FromResult(refund!);
        }, token);

    public async Task<IReadOnlyList<RefundResponse>> ListOrderAsync(Guid id, CancellationToken token)
    {
        await ActorAsync("REFUNDS.READ", token); var storeId = await ActiveStore.GetIdAsync(context, token);
        var order = await context.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == id && o.StoreId == storeId, token)
            ?? throw new NotFoundException("Order", id);
        EnsureCancelled(order);
        var rows = await context.Refunds.AsNoTracking().Where(r => r.OrderId == id && r.StoreId == storeId)
            .OrderBy(r => r.RequestedAt).ThenBy(r => r.Id).ToListAsync(token);
        return rows.Select(RefundResponse.From).ToList();
    }
    public Task<RefundResponse> CreateOrderAsync(Guid id, OrderRefundRequest request, CancellationToken token) =>
        OrderAsync(id, null, request.OriginalPaymentId, async (o, _, actor) =>
        {
            EnumText.TryParse<RefundMethod>(request.RefundMethod, out var method);
            return o.RequestCancellationRefund(await NumberAsync(o.StoreId, token), request.OriginalPaymentId,
                method, request.Amount, actor, clock.UtcNow, Texts.Clean(request.Note));
        }, token, request.Amount);
    public Task<RefundResponse> CompleteOrderAsync(Guid id, Guid refundId, CompleteRefundRequest request, CancellationToken token) =>
        OrderAsync(id, refundId, null, async (o, refund, actor) =>
        {
            RequireTransferProof(refund!.RefundMethod, request.ProofFileUrl);
            o.CompleteCancellationRefund(refundId, actor, clock.UtcNow, Texts.Clean(request.ExternalReference), Texts.Clean(request.ProofFileUrl), Texts.Clean(request.Note));
            await UpdatePaymentAsync(refund!, token); return refund!;
        }, token);
    public Task<RefundResponse> FailOrderAsync(Guid id, Guid refundId, FailRefundRequest request, CancellationToken token) =>
        OrderAsync(id, refundId, null, (o, refund, _) =>
        {
            o.FailCancellationRefund(refundId, Texts.Clean(request.Note)); return Task.FromResult(refund!);
        }, token);
    public Task<RefundResponse> CancelOrderAsync(Guid id, Guid refundId, CancelRefundRequest request, CancellationToken token) =>
        OrderAsync(id, refundId, null, (o, refund, actor) =>
        {
            o.CancelCancellationRefund(refundId, actor, clock.UtcNow, request.Reason.Trim()); return Task.FromResult(refund!);
        }, token);

    private async Task<RefundResponse> ReturnAsync(Guid id, Guid? refundId, Guid? requestedPaymentId,
        Func<SalesReturn, Refund?, Guid, Task<Refund>> change, CancellationToken token, decimal? requestedAmount = null,
        [System.Runtime.CompilerServices.CallerMemberName] string operation = "")
    {
        var actor = await ActorAsync(PermissionFor(operation), token); var storeId = await ActiveStore.GetIdAsync(context, token);
        await using var transaction = await context.BeginTransactionAsync(token);
        var orderId = await context.SalesReturns.AsNoTracking().Where(r => r.Id == id && r.StoreId == storeId)
            .Select(r => (Guid?)r.OrderId).SingleOrDefaultAsync(token) ?? throw new NotFoundException("Sales return", id);
        await locks.LockOrderAsync(orderId, token); await locks.LockSalesReturnAsync(id, token);
        var r = await context.SalesReturns.Include(r => r.Items).Include(r => r.Refunds)
            .SingleOrDefaultAsync(r => r.Id == id && r.StoreId == storeId, token) ?? throw new NotFoundException("Sales return", id);
        if (await context.SalesExchanges.AnyAsync(e => e.SalesReturnId == id
            && !(e.Method == AgriSage.Domain.Features.Exchanges.Entities.ExchangeMethod.InStore
                && e.Status == AgriSage.Domain.Features.Exchanges.Entities.ExchangeStatus.Completed && e.Difference < 0), token))
            throw new BusinessRuleException("Use the exchange workflow to settle this return.");
        var existing = refundId is { } rid ? r.Refunds.SingleOrDefault(f => !f.IsDeleted && f.Id == rid)
            ?? throw new NotFoundException("Refund", rid) : null;
        var paymentId = existing?.OriginalPaymentId ?? requestedPaymentId;
        if (paymentId is { } pid)
        {
            var payment = await PaymentAsync(pid, orderId, storeId, token, allowDebtRepayment: true);
            if (requestedAmount is { } amount) await CheckPaymentCapacityAsync(payment, amount, token);
        }
        var result = await change(r, existing, actor);
        return await SaveAsync(result, transaction, token);
    }

    private async Task<RefundResponse> OrderAsync(Guid id, Guid? refundId, Guid? requestedPaymentId,
        Func<Order, Refund?, Guid, Task<Refund>> change, CancellationToken token, decimal? requestedAmount = null,
        [System.Runtime.CompilerServices.CallerMemberName] string operation = "")
    {
        var actor = await ActorAsync(PermissionFor(operation), token); var storeId = await ActiveStore.GetIdAsync(context, token);
        await using var transaction = await context.BeginTransactionAsync(token); await locks.LockOrderAsync(id, token);
        var order = await context.Orders.Include(o => o.CancellationRefunds).SingleOrDefaultAsync(o => o.Id == id && o.StoreId == storeId, token)
            ?? throw new NotFoundException("Order", id);
        EnsureCancelled(order);
        var existing = refundId is { } rid ? order.CancellationRefunds.SingleOrDefault(f => !f.IsDeleted && f.Id == rid)
            ?? throw new NotFoundException("Refund", rid) : null;
        var paymentId = existing?.OriginalPaymentId ?? requestedPaymentId ?? throw new BusinessRuleException("An original payment is required.");
        var payment = await PaymentAsync(paymentId, id, storeId, token);
        if (requestedAmount is { } amount)
        {
            var cap = await CancellationCapAsync(payment, id, token);
            var committed = await context.Refunds.AsNoTracking().Where(f => f.OrderId == id && f.OriginalPaymentId == paymentId
                && (f.Status == RefundStatus.Pending || f.Status == RefundStatus.Completed)).SumAsync(f => f.Amount, token);
            if (amount > cap - committed) throw new BusinessRuleException("The refund exceeds this payment's amount released by order cancellation.");
            await CheckPaymentCapacityAsync(payment, amount, token);
        }
        var result = await change(order, existing, actor);
        return await SaveAsync(result, transaction, token);
    }

    private async Task<Payment> PaymentAsync(Guid id, Guid orderId, Guid storeId, CancellationToken token, bool allowDebtRepayment = false)
    {
        await locks.LockPaymentAsync(id, token);
        var debtLinked = allowDebtRepayment && await (from a in context.PaymentAllocations
            join d in context.DebtEntries on a.DebtEntryId equals d.Id
            where a.PaymentId == id && d.OrderId == orderId && a.Status == PaymentAllocationStatus.Active select a.Id).AnyAsync(token);
        var payment = await context.Payments.SingleOrDefaultAsync(p => p.Id == id && p.StoreId == storeId && (p.OrderId == orderId || debtLinked), token)
            ?? throw new NotFoundException("Original order payment", id);
        if (payment.Status is not (PaymentStatus.Paid or PaymentStatus.PartiallyRefunded or PaymentStatus.Refunded))
            throw new BusinessRuleException("Only a paid payment can be refunded.");
        return payment;
    }
    private async Task CheckPaymentCapacityAsync(Payment payment, decimal amount, CancellationToken token)
    {
        var committed = await context.Refunds.AsNoTracking().Where(f => f.OriginalPaymentId == payment.Id
            && (f.Status == RefundStatus.Pending || f.Status == RefundStatus.Completed)).SumAsync(f => f.Amount, token);
        if (amount > payment.Amount - committed) throw new BusinessRuleException("The refund exceeds the original payment's remaining refundable amount.");
    }
    private async Task UpdatePaymentAsync(Refund refund, CancellationToken token)
    {
        if (refund.OriginalPaymentId is not { } id) return;
        // The current refund is still PENDING in the database until our single SaveChanges.
        var completed = await context.Refunds.AsNoTracking().Where(f => f.OriginalPaymentId == id && f.Status == RefundStatus.Completed)
            .SumAsync(f => f.Amount, token);
        var payment = context.Payments.Local.Single(p => p.Id == id);
        payment.RecordCompletedRefundTotal(completed + refund.Amount);
    }
    private async Task<decimal> CancellationCapAsync(Payment payment, Guid orderId, CancellationToken token)
    {
        // Partial cancellation shrinks an active allocation (§35.21). Its immutable release audit is the source
        // of that amount; failed/cancelled retry refunds must never increase the cap by being summed again.
        var logs = await context.AuditLogs.AsNoTracking().Where(a => a.StoreId == payment.StoreId && a.EntityId == payment.Id
            && a.EntityType == "PAYMENT" && a.Action == "ORDER_PREPAYMENT_RELEASED" && a.NewValues != null)
            .Select(a => a.NewValues!).ToListAsync(token);
        decimal released = 0; var found = false;
        foreach (var json in logs)
        {
            using var document = JsonDocument.Parse(json); var value = document.RootElement;
            if (value.TryGetProperty("orderId", out var order) && order.TryGetGuid(out var loggedOrder) && loggedOrder == orderId
                && value.TryGetProperty("released", out var amount) && amount.TryGetDecimal(out var releasedAmount))
            { released += releasedAmount; found = true; }
        }
        if (found) return released;
        // Older full reversals are still traceable directly to their allocation rows.
        return await context.PaymentAllocations.AsNoTracking().Where(a => a.PaymentId == payment.Id && a.OrderId == orderId
            && a.Status == PaymentAllocationStatus.Reversed && a.PrepaymentConsumedAmount == 0).SumAsync(a => a.AllocatedAmount, token);
    }
    private Task<string> NumberAsync(Guid storeId, CancellationToken token) => DocumentNumbers.NextAsync(
        context.Refunds.IgnoreQueryFilters().AsNoTracking().Where(r => r.StoreId == storeId).Select(r => r.RefundNumber),
        DocumentNumbers.Refund, BusinessCalendar.Today(clock.UtcNow), token);
    private async Task<RefundResponse> SaveAsync(Refund refund, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, CancellationToken token)
    {
        audit.Record($"REFUND_{EnumText.Format(refund.Status)}", "REFUND", refund.Id, refund.StoreId,
            newValues: new { refund.OrderId, refund.SalesReturnId, refund.OriginalPaymentId, refund.Amount, refund.Note }, reason: refund.CancelReason);
        await context.SaveChangesAsync(token); await transaction.CommitAsync(token); return RefundResponse.From(refund);
    }
    private static string PermissionFor(string operation) => operation switch
    {
        nameof(CreateReturnAsync) => "REFUNDS.CREATE_RETURN",
        nameof(CompleteReturnAsync) => "REFUNDS.COMPLETE_RETURN",
        nameof(FailReturnAsync) => "REFUNDS.FAIL_RETURN",
        nameof(CancelReturnAsync) => "REFUNDS.CANCEL_RETURN",
        nameof(CreateOrderAsync) => "REFUNDS.CREATE_ORDER",
        nameof(CompleteOrderAsync) => "REFUNDS.COMPLETE_ORDER",
        nameof(FailOrderAsync) => "REFUNDS.FAIL_ORDER",
        nameof(CancelOrderAsync) => "REFUNDS.CANCEL_ORDER",
        _ => throw new InvalidOperationException("Unclassified refund operation.")
    };
    private async Task<Guid> ActorAsync(string permission, CancellationToken token)
    {
        var actor = user.UserId ?? throw new AuthenticationFailedException("Authentication is required.");
        if (user.Role is not ("ADMIN" or "STORE_OWNER") && (user.Role != "SALES_STAFF" || permissions is null || !await permissions.HasAsync(permission, token))) throw new ForbiddenException(); return actor;
    }
    private static void RequireTransferProof(RefundMethod method, string? proofUrl)
    {
        if (method == RefundMethod.BankTransfer && (string.IsNullOrWhiteSpace(proofUrl) || !Texts.IsHttpsUrl(proofUrl)))
            throw new BusinessRuleException("Hoàn chuyển khoản cần ảnh chứng từ chuyển khoản đã tải lên.");
    }
    private static void EnsureCancelled(Order order)
    {
        if (order.Status is not (OrderStatus.Cancelled or OrderStatus.PartiallyCancelled))
            throw new BusinessRuleException("Refunds of unused prepayment require a CANCELLED or PARTIALLY_CANCELLED order.");
    }
}
